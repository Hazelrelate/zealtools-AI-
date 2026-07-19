using Microsoft.Win32;
using System.IO;

namespace SelectionAssistant.App.Shell;

internal interface IStartupRegistry
{
    string? Read(string valueName);

    void Write(string valueName, string value);

    void Delete(string valueName);
}

internal sealed class CurrentUserStartupRegistry : IStartupRegistry
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public string? Read(string valueName)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    public void Write(string valueName, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        key.SetValue(valueName, value, RegistryValueKind.String);
    }

    public void Delete(string valueName)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        key?.DeleteValue(valueName, throwOnMissingValue: false);
    }
}

public sealed class StartupRegistrationService
{
    private const string ValueName = "SelectionAssistant";

    private readonly string _quotedExecutablePath;
    private readonly IStartupRegistry _registry;

    public StartupRegistrationService(string executablePath)
        : this(executablePath, new CurrentUserStartupRegistry())
    {
    }

    internal StartupRegistrationService(string executablePath, IStartupRegistry registry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(registry);
        if (!Path.IsPathFullyQualified(executablePath))
        {
            throw new ArgumentException("启动程序路径必须是绝对路径。", nameof(executablePath));
        }

        _quotedExecutablePath = $"\"{Path.GetFullPath(executablePath)}\"";
        _registry = registry;
    }

    public bool IsEnabled => string.Equals(
        _registry.Read(ValueName),
        _quotedExecutablePath,
        StringComparison.OrdinalIgnoreCase);

    public void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            _registry.Write(ValueName, _quotedExecutablePath);
        }
        else
        {
            _registry.Delete(ValueName);
        }
    }
}
