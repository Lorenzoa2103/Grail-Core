using System.Runtime.InteropServices;

namespace Grail.Tools.System;

public interface IGlobalHotkeyApi
{
    bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);
    bool UnregisterHotKey(nint hWnd, int id);
}

public sealed record HotkeyRegistrationSummary(
    bool ToggleWindowRegistered,
    bool KillSwitchRegistered,
    bool ToggleVoiceRegistered = false);

/// <summary>
/// Registers OS-wide Windows hotkeys (Ctrl+Alt+G toggle window, Ctrl+Alt+K kill switch, Ctrl+Alt+V toggle voice) via Win32 RegisterHotKey.
/// </summary>
public sealed class GlobalHotkeyManager(IGlobalHotkeyApi? api = null) : IDisposable
{
    public const int WmHotkey = 0x0312;
    public const int ToggleWindowHotkeyId = 9001;
    public const int KillSwitchHotkeyId = 9002;
    public const int ToggleVoiceHotkeyId = 9003;

    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModNoRepeat = 0x4000;
    public const uint VkG = 0x47;
    public const uint VkK = 0x4B;
    public const uint VkV = 0x56;

    private readonly IGlobalHotkeyApi _api = api ?? new Win32GlobalHotkeyApi();
    private nint _windowHandle;
    private bool _toggleRegistered;
    private bool _killSwitchRegistered;
    private bool _voiceRegistered;
    private bool _disposed;

    public event EventHandler? ToggleWindowRequested;
    public event EventHandler? KillSwitchRequested;
    public event EventHandler? ToggleVoiceRequested;

    public HotkeyRegistrationSummary Register(nint windowHandle)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (windowHandle == 0)
        {
            throw new ArgumentException("Handle finestra non valido.", nameof(windowHandle));
        }

        UnregisterAll();
        _windowHandle = windowHandle;

        uint modifiers = ModControl | ModAlt | ModNoRepeat;
        _toggleRegistered = _api.RegisterHotKey(_windowHandle, ToggleWindowHotkeyId, modifiers, VkG);
        _killSwitchRegistered = _api.RegisterHotKey(_windowHandle, KillSwitchHotkeyId, modifiers, VkK);
        _voiceRegistered = _api.RegisterHotKey(_windowHandle, ToggleVoiceHotkeyId, modifiers, VkV);

        return new HotkeyRegistrationSummary(_toggleRegistered, _killSwitchRegistered, _voiceRegistered);
    }

    public bool TryHandleMessage(int msg, nint wParam)
    {
        if (msg != WmHotkey)
        {
            return false;
        }

        int id = (int)wParam;
        if (id == ToggleWindowHotkeyId)
        {
            ToggleWindowRequested?.Invoke(this, EventArgs.Empty);
            return true;
        }

        if (id == KillSwitchHotkeyId)
        {
            KillSwitchRequested?.Invoke(this, EventArgs.Empty);
            return true;
        }

        if (id == ToggleVoiceHotkeyId)
        {
            ToggleVoiceRequested?.Invoke(this, EventArgs.Empty);
            return true;
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UnregisterAll();
    }

    private void UnregisterAll()
    {
        if (_windowHandle == 0)
        {
            return;
        }

        if (_toggleRegistered)
        {
            _api.UnregisterHotKey(_windowHandle, ToggleWindowHotkeyId);
            _toggleRegistered = false;
        }

        if (_killSwitchRegistered)
        {
            _api.UnregisterHotKey(_windowHandle, KillSwitchHotkeyId);
            _killSwitchRegistered = false;
        }

        if (_voiceRegistered)
        {
            _api.UnregisterHotKey(_windowHandle, ToggleVoiceHotkeyId);
            _voiceRegistered = false;
        }

        _windowHandle = 0;
    }

    private sealed class Win32GlobalHotkeyApi : IGlobalHotkeyApi
    {
        [DllImport("user32.dll", EntryPoint = "RegisterHotKey", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKeyCore(nint hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", EntryPoint = "UnregisterHotKey", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKeyCore(nint hWnd, int id);

        public bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk) =>
            RegisterHotKeyCore(hWnd, id, fsModifiers, vk);

        public bool UnregisterHotKey(nint hWnd, int id) =>
            UnregisterHotKeyCore(hWnd, id);
    }
}
