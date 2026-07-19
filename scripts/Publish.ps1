[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Invoke-Checked {
    param(
        [Parameter(Mandatory)]
        [string]$FilePath,

        [Parameter(Mandatory)]
        [string[]]$ArgumentList
    )

    & $FilePath @ArgumentList
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code $LASTEXITCODE`: $FilePath $($ArgumentList -join ' ')"
    }
}

$scriptDirectory = (Resolve-Path -LiteralPath $PSScriptRoot).Path
$repositoryRoot = (Resolve-Path -LiteralPath (Join-Path $scriptDirectory '..')).Path
$solutionPath = Join-Path $repositoryRoot 'SelectionAssistant.sln'
$applicationProject = Join-Path $repositoryRoot 'src\SelectionAssistant.App\SelectionAssistant.App.csproj'
$workDirectory = Join-Path $repositoryRoot 'work'

Push-Location $repositoryRoot
try {
    Invoke-Checked dotnet @(
        'restore',
        $solutionPath,
        '-p:Configuration=Release'
    )
    Invoke-Checked dotnet @(
        'build',
        $solutionPath,
        '-c', 'Release',
        '--no-restore'
    )
    $testProjects = @(
        (Join-Path $repositoryRoot 'tests\SelectionAssistant.Core.Tests\SelectionAssistant.Core.Tests.csproj'),
        (Join-Path $repositoryRoot 'tests\SelectionAssistant.Infrastructure.Tests\SelectionAssistant.Infrastructure.Tests.csproj'),
        (Join-Path $repositoryRoot 'tests\SelectionAssistant.UiTests\SelectionAssistant.UiTests.csproj')
    )
    foreach ($testProject in $testProjects) {
        Invoke-Checked dotnet @(
            'test',
            $testProject,
            '-c', 'Release',
            '--no-build',
            '--no-restore'
        )
    }

    if (-not (Test-Path -LiteralPath $workDirectory -PathType Container)) {
        $null = New-Item -ItemType Directory -Path $workDirectory
    }

    $resolvedWorkDirectory = (Resolve-Path -LiteralPath $workDirectory).Path
    $publishDirectory = Join-Path $resolvedWorkDirectory 'publish'
    if (Test-Path -LiteralPath $publishDirectory) {
        $publishItem = Get-Item -LiteralPath $publishDirectory -Force
        if (($publishItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Refusing to clean a reparse-point publish directory: $publishDirectory"
        }

        $resolvedPublishDirectory = (Resolve-Path -LiteralPath $publishDirectory).Path
        $resolvedPublishParent = (Resolve-Path -LiteralPath (
            Split-Path -Parent $resolvedPublishDirectory)).Path
        $expectedPublishDirectory = [IO.Path]::GetFullPath(
            (Join-Path $resolvedWorkDirectory 'publish'))
        if (-not [string]::Equals(
                $resolvedPublishParent,
                $resolvedWorkDirectory,
                [StringComparison]::OrdinalIgnoreCase) -or
            -not [string]::Equals(
                $resolvedPublishDirectory,
                $expectedPublishDirectory,
                [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to clean a directory outside the verified work directory: $resolvedPublishDirectory"
        }

        Remove-Item -LiteralPath $resolvedPublishDirectory -Recurse -Force
    }

    Invoke-Checked dotnet @(
        'publish',
        $applicationProject,
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-o', $publishDirectory,
        '--no-build',
        '--no-restore'
    )

    $publishedExecutable = Join-Path $publishDirectory 'SelectionAssistant.exe'
    if (-not (Test-Path -LiteralPath $publishedExecutable -PathType Leaf)) {
        throw "Publish completed without the expected executable: $publishedExecutable"
    }
}
finally {
    Pop-Location
}
