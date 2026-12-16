using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools.System;

namespace GeminiForWindows.Tests;

public sealed class TrayHotkeyStartupTests
{
    [Fact]
    public void WindowsStartupManager_OptInEnableAndDisable_IsReversibleAndAudited()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-startup-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempDir, "startup.db");
        try
        {
            var fakeRegistry = new FakeStartupRegistryBackend();
            var chatStore = new SqliteChatStore(dbPath);
            var manager = new WindowsStartupManager(
                fakeRegistry,
                (decision, reason) => chatStore.AppendPolicyAuditEntry(null, "windows_startup", ToolRiskLevel.ReversibleWrite, decision, reason));

            Assert.False(manager.IsEnabled());

            // Explicit opt-in
            Assert.True(manager.SetEnabled(true, @"C:\Apps\GeminiForWindows.App.exe"));
            Assert.True(manager.IsEnabled());
            Assert.Equal("\"C:\\Apps\\GeminiForWindows.App.exe\"", fakeRegistry.GetValue(WindowsStartupManager.RegistryValueName));

            // Idempotent repeat does not duplicate audit
            Assert.False(manager.SetEnabled(true, @"C:\Apps\GeminiForWindows.App.exe"));

            // Explicit opt-out (reversible)
            Assert.True(manager.SetEnabled(false));
            Assert.False(manager.IsEnabled());
            Assert.Null(fakeRegistry.GetValue(WindowsStartupManager.RegistryValueName));

            IReadOnlyList<PolicyAuditEntry> audits = chatStore.GetRecentPolicyAuditEntries();
            Assert.Equal(2, audits.Count);
            Assert.Equal("StartupDisabled", audits[0].Decision);
            Assert.Equal("UserOptOut", audits[0].ReasonCode);
            Assert.Equal("StartupEnabled", audits[1].Decision);
            Assert.Equal("UserOptIn", audits[1].ReasonCode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void GlobalHotkeyManager_RegistersDispatchesWmHotkeyAndUnregistersOnDispose()
    {
        var fakeApi = new FakeGlobalHotkeyApi();
        int toggleHits = 0;
        int killSwitchHits = 0;

        using (var manager = new GlobalHotkeyManager(fakeApi))
        {
            manager.ToggleWindowRequested += (_, _) => toggleHits++;
            manager.KillSwitchRequested += (_, _) => killSwitchHits++;

            HotkeyRegistrationSummary summary = manager.Register(0x1234);
            Assert.True(summary.ToggleWindowRegistered);
            Assert.True(summary.KillSwitchRegistered);
            Assert.Equal(2, fakeApi.RegisteredIds.Count);

            Assert.True(manager.TryHandleMessage(GlobalHotkeyManager.WmHotkey, GlobalHotkeyManager.ToggleWindowHotkeyId));
            Assert.True(manager.TryHandleMessage(GlobalHotkeyManager.WmHotkey, GlobalHotkeyManager.KillSwitchHotkeyId));
            Assert.False(manager.TryHandleMessage(0x0001, GlobalHotkeyManager.ToggleWindowHotkeyId));
            Assert.False(manager.TryHandleMessage(GlobalHotkeyManager.WmHotkey, 9999));

            Assert.Equal(1, toggleHits);
            Assert.Equal(1, killSwitchHits);
        }

        Assert.Contains(GlobalHotkeyManager.ToggleWindowHotkeyId, fakeApi.UnregisteredIds);
        Assert.Contains(GlobalHotkeyManager.KillSwitchHotkeyId, fakeApi.UnregisteredIds);
    }

    [Fact]
    public void GlobalHotkeyManager_WhenHotkeyConflictOccurs_UnregistersOnlySucceeded()
    {
        var fakeApi = new FakeGlobalHotkeyApi(id => id == GlobalHotkeyManager.KillSwitchHotkeyId);
        using (var manager = new GlobalHotkeyManager(fakeApi))
        {
            HotkeyRegistrationSummary summary = manager.Register(0x5678);
            Assert.False(summary.ToggleWindowRegistered);
            Assert.True(summary.KillSwitchRegistered);
        }

        int unregistered = Assert.Single(fakeApi.UnregisteredIds);
        Assert.Equal(GlobalHotkeyManager.KillSwitchHotkeyId, unregistered);
    }

    private sealed class FakeStartupRegistryBackend : IStartupRegistryBackend
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

        public string? GetValue(string name) => _values.TryGetValue(name, out string? value) ? value : null;
        public void SetValue(string name, string command) => _values[name] = command;
        public void DeleteValue(string name) => _values.Remove(name);
    }

    private sealed class FakeGlobalHotkeyApi(Func<int, bool>? allowRegister = null) : IGlobalHotkeyApi
    {
        private readonly Func<int, bool> _allowRegister = allowRegister ?? (_ => true);
        public List<int> RegisteredIds { get; } = [];
        public List<int> UnregisteredIds { get; } = [];

        public bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk)
        {
            if (!_allowRegister(id))
            {
                return false;
            }

            RegisteredIds.Add(id);
            return true;
        }

        public bool UnregisterHotKey(nint hWnd, int id)
        {
            UnregisteredIds.Add(id);
            return true;
        }
    }
}

