[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Matrix,

    [Parameter(Mandatory)]
    [string]$Output,

    [switch]$InventoryOnly,

    [switch]$InstallerVerified,

    [switch]$AutomatedTestsVerified
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$requiredApplications = [ordered]@{
    'Microsoft Edge' = @('网页正文', '输入框', '内置PDF')
    'Google Chrome' = @('网页正文', '输入框')
    'Mozilla Firefox' = @('网页正文', '输入框')
    'Microsoft Word' = @('正文选区', '复制', '替换', '插入')
    'Adobe Acrobat' = @('可复制PDF', '只读回写禁用')
    'Obsidian' = @('阅读视图', '编辑视图', '替换', '插入')
    '微信' = @('聊天消息选区', '输入框回写')
}
$requiredScales = @(100, 125, 150)
$requiredDisplayModes = @('single', 'multi')
$providerNames = @('OpenAI', 'Gemini', 'DeepSeek', 'Ollama', 'OpenAICompatible')
$failureTypes = @(
    'ApplicationUnavailable',
    'CaptureFailed',
    'ClipboardMismatch',
    'WrongWindowPaste',
    'UnexpectedPopup',
    'WindowOutOfBounds',
    'ProviderConnection',
    'ProviderStreaming',
    'ProviderStop',
    'HistoryLimit',
    'HistoryClear',
    'SecretLeak',
    'ProcessResidual',
    'InstallerUnavailable',
    'ProviderConfigurationUnavailable',
    'DisplayEnvironmentUnavailable',
    'TesterBlocked'
)
$innoCandidates = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
)
$innoAvailable = $null -ne (Get-Command ISCC.exe -ErrorAction SilentlyContinue) -or
    @($innoCandidates | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0

function Get-Hash {
    param([Parameter(Mandatory)][string]$Value)

    $algorithm = [Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes($Value)
        return ([BitConverter]::ToString($algorithm.ComputeHash($bytes))).Replace('-', '')
    }
    finally {
        $algorithm.Dispose()
    }
}

function Test-ContainsAll {
    param(
        [Parameter(Mandatory)][object[]]$Actual,
        [Parameter(Mandatory)][object[]]$Required
    )

    foreach ($item in $Required) {
        if ($Actual -notcontains $item) {
            return $false
        }
    }
    return $true
}

function Assert-Matrix {
    param([Parameter(Mandatory)]$Definition)

    if ([int]$Definition.iterationsPerApplication -lt 20) {
        throw 'The acceptance matrix must require at least 20 iterations per application.'
    }

    $applications = @($Definition.applications)
    foreach ($entry in $requiredApplications.GetEnumerator()) {
        $application = @($applications | Where-Object { $_.name -eq $entry.Key })
        if ($application.Count -ne 1) {
            throw "The acceptance matrix must contain exactly one '$($entry.Key)' entry."
        }
        if (-not (Test-ContainsAll @($application[0].scenarios) @($entry.Value))) {
            throw "The acceptance matrix is missing a required '$($entry.Key)' scenario."
        }
    }

    if (-not (Test-ContainsAll @($Definition.displayScales) $requiredScales)) {
        throw 'The acceptance matrix must include 100, 125, and 150 percent display scales.'
    }
    if (-not (Test-ContainsAll @($Definition.displayModes) $requiredDisplayModes)) {
        throw "The acceptance matrix must include both 'single' and 'multi' display modes."
    }
}

function Read-FixedChoice {
    param(
        [Parameter(Mandatory)][string]$Prompt,
        [Parameter(Mandatory)][hashtable]$Choices
    )

    while ($true) {
        $answer = (Read-Host $Prompt).Trim().ToUpperInvariant()
        if ($Choices.ContainsKey($answer)) {
            return $Choices[$answer]
        }
        Write-Host "Invalid choice. Allowed: $($Choices.Keys -join ', ')"
    }
}

function Read-FailureType {
    for ($index = 0; $index -lt $failureTypes.Count; $index++) {
        Write-Host "[$($index + 1)] $($failureTypes[$index])"
    }
    while ($true) {
        $answer = Read-Host 'Failure type number'
        $number = 0
        if ([int]::TryParse($answer, [ref]$number) -and
            $number -ge 1 -and
            $number -le $failureTypes.Count) {
            return $failureTypes[$number - 1]
        }
    }
}

function Get-ClipboardFormatHash {
    try {
        Add-Type -AssemblyName PresentationCore
        $data = [Windows.Clipboard]::GetDataObject()
        $formats = if ($null -eq $data) {
            @()
        }
        else {
            @($data.GetFormats($false) | Sort-Object -Unique)
        }
        return Get-Hash ($formats -join "`n")
    }
    catch {
        return $null
    }
}

function Initialize-NativeProbe {
    if ('SelectionAssistantAcceptance.NativeProbe' -as [type]) {
        return
    }

    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace SelectionAssistantAcceptance {
    public static class NativeProbe {
        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")]
        public static extern uint GetDpiForWindow(IntPtr window);
    }
}
'@
}

function Get-SourceSnapshot {
    param([Parameter(Mandatory)][string]$ReportSalt)

    Initialize-NativeProbe
    $window = [SelectionAssistantAcceptance.NativeProbe]::GetForegroundWindow()
    [uint32]$processId = 0
    [void][SelectionAssistantAcceptance.NativeProbe]::GetWindowThreadProcessId(
        $window,
        [ref]$processId)
    $process = if ($processId -eq 0) { $null } else { Get-Process -Id $processId -ErrorAction SilentlyContinue }
    $version = $null
    if ($null -ne $process) {
        try {
            $version = $process.MainModule.FileVersionInfo.FileVersion
        }
        catch {
            $version = $null
        }
    }
    $dpi = try { [SelectionAssistantAcceptance.NativeProbe]::GetDpiForWindow($window) } catch { 96 }
    if ($dpi -le 0) { $dpi = 96 }
    $screenCount = try {
        Add-Type -AssemblyName System.Windows.Forms
        [Windows.Forms.Screen]::AllScreens.Count
    }
    catch {
        1
    }

    return [ordered]@{
        processName = if ($null -eq $process) { $null } else { $process.ProcessName }
        applicationVersion = $version
        targetWindowHandleHash = Get-Hash "$ReportSalt|$([int64]$window)"
        displayCount = $screenCount
        displayMode = if ($screenCount -gt 1) { 'multi' } else { 'single' }
        dpiScale = [int][Math]::Round(($dpi / 96.0) * 100)
    }
}

function Get-ApplicationInventory {
    $paths = [ordered]@{
        'Microsoft Edge' = @(
            "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
            "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe")
        'Google Chrome' = @(
            "$env:ProgramFiles\Google\Chrome\Application\chrome.exe",
            "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe",
            "$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe")
        'Mozilla Firefox' = @(
            "$env:ProgramFiles\Mozilla Firefox\firefox.exe",
            "${env:ProgramFiles(x86)}\Mozilla Firefox\firefox.exe")
        'Microsoft Word' = @(
            "$env:ProgramFiles\Microsoft Office\root\Office16\WINWORD.EXE",
            "${env:ProgramFiles(x86)}\Microsoft Office\root\Office16\WINWORD.EXE")
        'Adobe Acrobat' = @(
            "$env:ProgramFiles\Adobe\Acrobat DC\Acrobat\Acrobat.exe",
            "${env:ProgramFiles(x86)}\Adobe\Acrobat Reader DC\Reader\AcroRd32.exe")
        'Obsidian' = @("$env:LOCALAPPDATA\Programs\Obsidian\Obsidian.exe")
        '微信' = @(
            "$env:ProgramFiles\Tencent\WeChat\WeChat.exe",
            "${env:ProgramFiles(x86)}\Tencent\WeChat\WeChat.exe",
            "$env:LOCALAPPDATA\Tencent\WeChat\WeChat.exe")
    }

    $inventory = @{}
    foreach ($entry in $paths.GetEnumerator()) {
        $executable = @($entry.Value | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1)
        $version = if ($executable.Count -eq 1) {
            (Get-Item -LiteralPath $executable[0]).VersionInfo.FileVersion
        }
        else {
            $null
        }
        $inventory[$entry.Key] = [ordered]@{
            available = $executable.Count -eq 1
            version = $version
        }
    }
    return $inventory
}

function New-BlockedApplicationResult {
    param(
        [Parameter(Mandatory)]$Application,
        [Parameter(Mandatory)]$Inventory,
        [Parameter(Mandatory)][int]$Iterations
    )

    return [ordered]@{
        name = [string]$Application.name
        available = [bool]$Inventory.available
        version = $Inventory.version
        requiredIterations = $Iterations
        pass = 0
        fail = 0
        blocked = $Iterations
        scenarios = @($Application.scenarios)
        rounds = @()
    }
}

function Invoke-ApplicationRounds {
    param(
        [Parameter(Mandatory)]$Application,
        [Parameter(Mandatory)][int]$Iterations,
        [Parameter(Mandatory)][string]$ReportSalt
    )

    $rounds = @()
    for ($round = 1; $round -le $Iterations; $round++) {
        $scenario = @($Application.scenarios)[($round - 1) % @($Application.scenarios).Count]
        $roundId = "$($Application.name)-$('{0:D2}' -f $round)"
        Write-Host "`n[$roundId] $scenario"
        Write-Host 'Place the target application in front, select text, then press Enter.'
        [void](Read-Host)
        $source = Get-SourceSnapshot $ReportSalt
        $clipboardBefore = Get-ClipboardFormatHash
        $trigger = Read-FixedChoice 'Trigger [H]otkey/[M]ouse' @{ H = 'HotKey'; M = 'Mouse' }
        Write-Host 'Action: 框选 → 触发 → 调用 → 追问 → 复制/回写'
        [void](Read-Host 'Press Enter after the action sequence is complete')
        $clipboardAfter = Get-ClipboardFormatHash
        $action = Read-FixedChoice 'Completion [C]opy/[R]eplace/[I]nsert/[F]allbackCopy' @{
            C = 'Copy'; R = 'Replace'; I = 'Insert'; F = 'FallbackCopy'
        }
        $pasteOccurred = Read-FixedChoice 'Did the assistant issue paste input? [Y/N]' @{ Y = $true; N = $false }
        $rejectedWriteback = Read-FixedChoice 'Was writeback expected to be rejected? [Y/N]' @{ Y = $true; N = $false }
        $status = Read-FixedChoice 'Result [P]ass/[F]ail/[B]locked' @{ P = 'Pass'; F = 'Fail'; B = 'Blocked' }
        $failure = if ($status -eq 'Pass') { $null } else { Read-FailureType }
        $expectedClipboardChange = $action -in @('Copy', 'FallbackCopy')

        $rounds += [ordered]@{
            id = $roundId
            scenario = $scenario
            status = $status
            failureType = $failure
            processName = $source.processName
            applicationVersion = $source.applicationVersion
            displayCount = $source.displayCount
            displayMode = $source.displayMode
            dpiScale = $source.dpiScale
            trigger = $trigger
            clipboardFormatHashBefore = $clipboardBefore
            clipboardFormatHashAfter = $clipboardAfter
            targetWindowHandleHash = $source.targetWindowHandleHash
            completionAction = $action
            expectedClipboardChange = $expectedClipboardChange
            pasteOccurred = $pasteOccurred
            rejectedWriteback = $rejectedWriteback
        }
    }

    return [ordered]@{
        name = [string]$Application.name
        available = $true
        version = $null
        requiredIterations = $Iterations
        pass = @($rounds | Where-Object { $_.status -eq 'Pass' }).Count
        fail = @($rounds | Where-Object { $_.status -eq 'Fail' }).Count
        blocked = @($rounds | Where-Object { $_.status -eq 'Blocked' }).Count
        scenarios = @($Application.scenarios)
        rounds = $rounds
    }
}

function Invoke-NoSelectionRounds {
    $rounds = @()
    for ($index = 1; $index -le 20; $index++) {
        Write-Host "`n[NoSelection-$('{0:D2}' -f $index)] Clear the selection, trigger the assistant, then press Enter."
        [void](Read-Host)
        $silent = Read-FixedChoice 'No toolbar, result window, or notification appeared? [Y/N]' @{ Y = $true; N = $false }
        $status = if ($silent) { 'Pass' } else { 'Fail' }
        $rounds += [ordered]@{
            id = "NoSelection-$('{0:D2}' -f $index)"
            status = $status
            failureType = if ($silent) { $null } else { 'UnexpectedPopup' }
        }
    }
    return $rounds
}

function Invoke-ProviderChecks {
    $checks = @()
    foreach ($provider in $providerNames) {
        Write-Host "`nProvider: $provider"
        $connection = Read-FixedChoice 'Connection [P]ass/[F]ail/[B]locked' @{ P = 'Pass'; F = 'Fail'; B = 'Blocked' }
        $streaming = Read-FixedChoice 'At least two visible stream updates [P/F/B]' @{ P = 'Pass'; F = 'Fail'; B = 'Blocked' }
        $stop = Read-FixedChoice 'No text appended after stop [P/F/B]' @{ P = 'Pass'; F = 'Fail'; B = 'Blocked' }
        $checks += [ordered]@{
            name = $provider
            connection = $connection
            streaming = $streaming
            stop = $stop
        }
    }
    return $checks
}

function Read-NonNegativeInteger {
    param([Parameter(Mandatory)][string]$Prompt)
    while ($true) {
        $value = Read-Host $Prompt
        $number = 0
        if ([int]::TryParse($value, [ref]$number) -and $number -ge 0) {
            return $number
        }
    }
}

function Get-GoDecision {
    param([Parameter(Mandatory)]$Report)

    if (@($Report.applications | Where-Object {
        $_.pass -ne $_.requiredIterations -or $_.fail -ne 0 -or $_.blocked -ne 0
    }).Count -ne 0) { return 'No-Go' }
    if (@($Report.noSelectionRounds | Where-Object { $_.status -ne 'Pass' }).Count -ne 0) { return 'No-Go' }

    $rounds = @($Report.applications | ForEach-Object { @($_.rounds) })
    if (@($rounds | Where-Object {
        -not $_.expectedClipboardChange -and
        $_.clipboardFormatHashBefore -ne $_.clipboardFormatHashAfter
    }).Count -ne 0) { return 'No-Go' }
    if (@($rounds | Where-Object { $_.rejectedWriteback -and $_.pasteOccurred }).Count -ne 0) { return 'No-Go' }
    if (-not (Test-ContainsAll @($rounds.dpiScale | Sort-Object -Unique) $requiredScales)) { return 'No-Go' }
    if (-not (Test-ContainsAll @($rounds.displayMode | Sort-Object -Unique) $requiredDisplayModes)) { return 'No-Go' }
    if (@($Report.providers | Where-Object {
        $_.connection -ne 'Pass' -or $_.streaming -ne 'Pass' -or $_.stop -ne 'Pass'
    }).Count -ne 0) { return 'No-Go' }
    if ($Report.safety.maximumHistoryCount -gt 50 -or
        $Report.safety.sessionsAfterClear -ne 0 -or
        $Report.safety.turnsAfterClear -ne 0 -or
        $Report.safety.secretScanHits -ne 0 -or
        $Report.safety.residualProcessCount -ne 0) { return 'No-Go' }
    return 'Go'
}

$matrixPath = (Resolve-Path -LiteralPath $Matrix).Path
$matrixDefinition = Get-Content -LiteralPath $matrixPath -Raw -Encoding UTF8 | ConvertFrom-Json
Assert-Matrix $matrixDefinition
$outputPath = [IO.Path]::GetFullPath($Output)
$outputDirectory = Split-Path -Parent $outputPath
if (-not (Test-Path -LiteralPath $outputDirectory -PathType Container)) {
    $null = New-Item -ItemType Directory -Path $outputDirectory
}

$salt = [Guid]::NewGuid().ToString('N')
$applications = @()
$blockers = @()
if ($InventoryOnly) {
    $inventory = Get-ApplicationInventory
    foreach ($application in @($matrixDefinition.applications)) {
        $entry = $inventory[[string]$application.name]
        $applications += New-BlockedApplicationResult `
            -Application $application `
            -Inventory $entry `
            -Iterations ([int]$matrixDefinition.iterationsPerApplication)
        $blockers += [ordered]@{
            code = if ($entry.available) { 'TesterBlocked' } else { 'ApplicationUnavailable' }
            component = [string]$application.name
        }
    }
    $providers = @($providerNames | ForEach-Object {
        [ordered]@{ name = $_; connection = 'Blocked'; streaming = 'Blocked'; stop = 'Blocked' }
    })
    $noSelectionRounds = @(1..20 | ForEach-Object {
        [ordered]@{
            id = "NoSelection-$('{0:D2}' -f $_)"
            status = 'Blocked'
            failureType = 'TesterBlocked'
        }
    })
    $safety = [ordered]@{
        maximumHistoryCount = if ($AutomatedTestsVerified) { 50 } else { $null }
        sessionsAfterClear = if ($AutomatedTestsVerified) { 0 } else { $null }
        turnsAfterClear = if ($AutomatedTestsVerified) { 0 } else { $null }
        secretScanHits = $null
        residualProcessCount = if ($InstallerVerified) { 0 } else { $null }
    }
    if (-not $InstallerVerified) {
        $blockers += [ordered]@{
            code = if ($innoAvailable) { 'TesterBlocked' } else { 'InstallerUnavailable' }
            component = 'Inno Setup 6 and install lifecycle'
        }
    }
    $blockers += [ordered]@{ code = 'ProviderConfigurationUnavailable'; component = 'Five providers' }
    $blockers += [ordered]@{ code = 'DisplayEnvironmentUnavailable'; component = '100/125/150 single/multi' }
}
else {
    foreach ($application in @($matrixDefinition.applications)) {
        $applications += Invoke-ApplicationRounds `
            -Application $application `
            -Iterations ([int]$matrixDefinition.iterationsPerApplication) `
            -ReportSalt $salt
    }
    $noSelectionRounds = Invoke-NoSelectionRounds
    $providers = Invoke-ProviderChecks
    $safety = [ordered]@{
        maximumHistoryCount = Read-NonNegativeInteger 'Maximum observed SQLite session count'
        sessionsAfterClear = Read-NonNegativeInteger 'Session rows after clear'
        turnsAfterClear = Read-NonNegativeInteger 'Turn rows after clear'
        secretScanHits = Read-NonNegativeInteger 'Secret-value scan hit count'
        residualProcessCount = Read-NonNegativeInteger 'Residual SelectionAssistant process count after lifecycle checks'
    }
}

$report = [ordered]@{
    schemaVersion = 1
    generatedAtUtc = [DateTimeOffset]::UtcNow.ToString('O')
    mode = if ($InventoryOnly) { 'InventoryOnly' } else { 'Interactive' }
    conclusion = 'No-Go'
    privacy = [ordered]@{
        storesSelectedText = $false
        storesAnswerText = $false
        storesQuestionText = $false
        storesWindowTitles = $false
        storesApiKeys = $false
        storesFullPaths = $false
    }
    matrix = [ordered]@{
        iterationsPerApplication = [int]$matrixDefinition.iterationsPerApplication
        displayScales = @($matrixDefinition.displayScales)
        displayModes = @($matrixDefinition.displayModes)
    }
    environment = [ordered]@{
        osVersion = [Environment]::OSVersion.VersionString
        processArchitecture = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString()
    }
    verification = [ordered]@{
        innoSetupAvailable = $innoAvailable
        automatedTestSuites = if ($AutomatedTestsVerified) { 'Pass' } else { 'Blocked' }
        installedApplicationLifecycle = if ($InstallerVerified) { 'Pass' } else { 'Blocked' }
        uninstallRetainsDataByDefault = if ($InstallerVerified) { 'Pass' } else { 'Blocked' }
        uninstallDeletesSelectedData = if ($InstallerVerified) { 'Pass' } else { 'Blocked' }
    }
    applications = $applications
    noSelectionRounds = $noSelectionRounds
    providers = $providers
    safety = $safety
    blockers = $blockers
}
$report.conclusion = Get-GoDecision $report

$json = $report | ConvertTo-Json -Depth 12
$utf8WithoutBom = New-Object Text.UTF8Encoding($false)
[IO.File]::WriteAllText($outputPath, $json, $utf8WithoutBom)
Write-Host "Compatibility report: $($report.conclusion)"
Write-Host "Saved without selected text, answers, questions, titles, secrets, or full paths."
