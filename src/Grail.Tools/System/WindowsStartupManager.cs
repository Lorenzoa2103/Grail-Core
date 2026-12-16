using Microsoft.Win32;

namespace Grail.Tools.System;

public interface IStartupRegistryBackend
{
    string? GetValue(string name);
    void SetValue(string name, string command);
    void DeleteValue(string name);
}

/// <summary>
/// Manages explicit opt-in, reversible Windows startup registration under HKCU\...\Run with audit callbacks.
/// </summary>
public sealed class WindowsStartupManager(
    IStartupRegistryBackend? backend = null,
    Action<string, string>? onAudit = null)
{
    public const string RegistryValueName = "Grail";
    public const string BackgroundStartupArg = "--background";

    private readonly IStartupRegistryBackend _backend = backend ?? new HkcuRunRegistryBackend();
    private readonly Action<string, string>? _onAudit = onAudit;

    public bool IsEnabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        string? value = _backend.GetValue(RegistryValueName);
        return !string.IsNullOrWhiteSpace(value);
    }

    public bool SetEnabled(bool enable, string? executablePath = null, bool startMinimized = false)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Avvio automatico supportato solo su Windows.");
        }

        if (enable)
        {
            string? path = string.IsNullOrWhiteSpace(executablePath)
                ? Environment.ProcessPath
                : executablePath.Trim();

            if (string.IsNullOrWhiteSpace(path))
            {
                throw new InvalidOperationException("Percorso eseguibile non disponibile per l'avvio automatico.");
            }

            string quoted = path.StartsWith('"') ? path : $"\"{path}\"";
            string desiredCommand = startMinimized ? $"{quoted} {BackgroundStartupArg}" : quoted;

            string? existing = _backend.GetValue(RegistryValueName);
            if (string.Equals(existing, desiredCommand, StringComparison.Ordinal))
            {
                return false;
            }

            _backend.SetValue(RegistryValueName, desiredCommand);
            _onAudit?.Invoke("StartupEnabled", startMinimized ? "UserOptInBackground" : "UserOptIn");
            return true;
        }

        if (!IsEnabled())
        {
            return false;
        }

        _backend.DeleteValue(RegistryValueName);
        _onAudit?.Invoke("StartupDisabled", "UserOptOut");
        return true;
    }

    private sealed class HkcuRunRegistryBackend : IStartupRegistryBackend
    {
        private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public string? GetValue(string name)
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunSubKey, writable: false);
            return key?.GetValue(name) as string;
        }

        public void SetValue(string name, string command)
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunSubKey, writable: true)
                ?? throw new InvalidOperationException("Impossibile aprire la chiave Registry Run per l'utente corrente.");
            key.SetValue(name, command, RegistryValueKind.String);
        }

        public void DeleteValue(string name)
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunSubKey, writable: true);
            if (key?.GetValue(name) is not null)
            {
                key.DeleteValue(name, throwOnMissingValue: false);
            }
        }
    }
}

