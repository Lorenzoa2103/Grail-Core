using System.Runtime.InteropServices;
using GeminiForWindows.Core.Settings;
using Microsoft.Win32;

namespace GeminiForWindows.Tools.Settings;

/// <summary>
/// Real HKCU-only DWORD backend for reversible settings. Uses Registry.CurrentUser exclusively
/// (no HKLM, no elevation, no shell) and broadcasts WM_SETTINGCHANGE so the shell picks up changes.
/// </summary>
public sealed class HkcuDwordRegistryBackend : IHkcuDwordBackend
{
    private const nint HwndBroadcast = 0xFFFF;
    private const uint WmSettingChange = 0x001A;
    private const uint SmtoAbortIfHung = 0x0002;

    public HkcuDwordValue Read(string subKey, string valueName)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
        if (key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } raw)
        {
            return HkcuDwordValue.Missing;
        }

        return key.GetValueKind(valueName) == RegistryValueKind.DWord && raw is int dword
            ? HkcuDwordValue.Of(dword)
            : HkcuDwordValue.Unsupported;
    }

    public void Write(string subKey, string valueName, int value)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(subKey, writable: true)
            ?? throw new InvalidOperationException("Impossibile aprire la chiave utente corrente.");
        key.SetValue(valueName, value, RegistryValueKind.DWord);
    }

    public void Delete(string subKey, string valueName)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
        key?.DeleteValue(valueName, throwOnMissingValue: false);
    }

    public void NotifySettingChanged(string? area)
    {
        try
        {
            _ = SendMessageTimeoutW(HwndBroadcast, WmSettingChange, 0, area, SmtoAbortIfHung, 1000, out _);
        }
        catch
        {
            // Best effort only: the registry value is already persisted.
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SendMessageTimeoutW(
        nint hWnd,
        uint msg,
        nuint wParam,
        string? lParam,
        uint flags,
        uint timeoutMs,
        out nuint result);
}
