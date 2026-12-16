using Grail.Core.Background;
using Grail.Core.Policy;
using Grail.Core.Storage;
using Grail.Tools.Background;
using Grail.Tools.System;

namespace Grail.Tests;

public sealed class BackgroundServicesSupervisorTests
{
    [Fact]
    public async Task Supervisor_OptInDisabledByDefault_StartsZeroProcessesAndUsesDocumentedDefaultPorts()
    {
        string tempDir = CreateTempDir();
        try
        {
            var configStore = new BackgroundServicesConfigStore(Path.Combine(tempDir, "bg.json"));
            var chatStore = new SqliteChatStore(Path.Combine(tempDir, "grail.db"));
            var launcher = new FakeLauncher();
            var resolver = new FakeSpecResolver();
            var probe = new FakeHealthProbe(alwaysHealthy: true);
            var killSwitch = new KillSwitch();

            await using var supervisor = new BackgroundServicesSupervisor(
                configStore, launcher, resolver, probe, killSwitch, chatStore);

            BackgroundSupervisorSnapshot snapshot = await supervisor.StartIfEnabledAsync();

            Assert.False(snapshot.OptInEnabled);
            Assert.Equal(BackgroundServiceState.Disabled, snapshot.Backend.State);
            Assert.Equal(BackgroundServiceState.Disabled, snapshot.Frontend.State);
            Assert.Equal(BackgroundServicesSettings.DefaultBackendPort, snapshot.Backend.Port);
            Assert.Equal(BackgroundServicesSettings.DefaultFrontendPort, snapshot.Frontend.Port);
            Assert.Empty(launcher.StartedSpecs);
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public void ConfigStore_ValidatesConfigurablePortsAndRejectsInvalidOrCollidingPorts()
    {
        string tempDir = CreateTempDir();
        try
        {
            var configStore = new BackgroundServicesConfigStore(Path.Combine(tempDir, "bg.json"));

            Assert.Throws<ArgumentException>(() => configStore.SaveSettings(new BackgroundServicesSettings
            {
                Enabled = true,
                BackendPort = 80,
                FrontendPort = 4200
            }));

            Assert.Throws<ArgumentException>(() => configStore.SaveSettings(new BackgroundServicesSettings
            {
                Enabled = true,
                BackendPort = 5080,
                FrontendPort = 5080
            }));

            BackgroundServicesSettings saved = configStore.SaveSettings(new BackgroundServicesSettings
            {
                Enabled = true,
                BackendPort = 5180,
                FrontendPort = 4300,
                StartAppMinimized = true
            });

            BackgroundServicesSettings reloaded = configStore.LoadSettings();
            Assert.True(reloaded.Enabled);
            Assert.Equal(5180, reloaded.BackendPort);
            Assert.Equal(4300, reloaded.FrontendPort);
            Assert.Equal("http://127.0.0.1:5180", saved.GetBackendLocalUrl());
            Assert.Equal("http://127.0.0.1:4300", saved.GetFrontendLocalUrl());
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public async Task LaunchSpecGuard_BlocksSecretsInArgumentsOrEnvironmentOverrides_AndAuditsWithoutLeaking()
    {
        string tempDir = CreateTempDir();
        try
        {
            string fakeSecret = "AIzaSyDummyTestKey1234567890abcdef";
            var configStore = new BackgroundServicesConfigStore(Path.Combine(tempDir, "bg.json"));
            configStore.SaveSettings(new BackgroundServicesSettings
            {
                Enabled = true,
                BackendEnabled = true,
                FrontendEnabled = false
            });

            var chatStore = new SqliteChatStore(Path.Combine(tempDir, "grail.db"));
            var launcher = new FakeLauncher();
            var resolver = new FakeSpecResolver(customBackendSpec: new ManagedProcessLaunchSpec(
                FileName: "dotnet",
                Arguments: ["--api-key", fakeSecret],
                WorkingDirectory: tempDir));
            var probe = new FakeHealthProbe(alwaysHealthy: true);
            var killSwitch = new KillSwitch();

            await using var supervisor = new BackgroundServicesSupervisor(
                configStore, launcher, resolver, probe, killSwitch, chatStore);

            BackgroundSupervisorSnapshot snapshot = await supervisor.StartIfEnabledAsync();

            Assert.Empty(launcher.StartedSpecs);
            Assert.Equal(BackgroundServiceState.Crashed, snapshot.Backend.State);

            IReadOnlyList<BackgroundServiceAuditEntry> audits = chatStore.GetRecentBackgroundServiceAuditEntries();
            Assert.Contains(audits, a => a.EventType == "start_blocked_secret");
            Assert.All(audits, a => Assert.DoesNotContain(fakeSecret, a.Summary, StringComparison.Ordinal));

            // Also verify env override guard directly
            var envSecretSpec = new ManagedProcessLaunchSpec(
                FileName: "dotnet",
                Arguments: ["--urls", "http://127.0.0.1:5080"],
                WorkingDirectory: tempDir,
                EnvironmentOverrides: new Dictionary<string, string>
                {
                    ["GRAIL_BACKEND_CLIENT_API_KEY"] = "some-secret-value"
                });
            Assert.Throws<InvalidOperationException>(() => envSecretSpec.ValidateNoSecretsInLaunchSpec());
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public async Task Supervisor_AutoRestartsOnCrash_AndTripsCircuitBreakerAfterMaxConsecutiveCrashes()
    {
        string tempDir = CreateTempDir();
        try
        {
            var configStore = new BackgroundServicesConfigStore(Path.Combine(tempDir, "bg.json"));
            configStore.SaveSettings(new BackgroundServicesSettings
            {
                Enabled = true,
                BackendEnabled = true,
                FrontendEnabled = false
            });

            var chatStore = new SqliteChatStore(Path.Combine(tempDir, "grail.db"));
            var launcher = new FakeLauncher();
            var resolver = new FakeSpecResolver();
            var probe = new FakeHealthProbe(alwaysHealthy: true);
            var killSwitch = new KillSwitch();

            var fastOptions = new BackgroundSupervisorOptions
            {
                HealthPollInterval = TimeSpan.FromMilliseconds(50),
                StartupProbeInterval = TimeSpan.FromMilliseconds(20),
                InitialRestartDelay = TimeSpan.FromMilliseconds(30),
                MaxRestartDelay = TimeSpan.FromMilliseconds(60),
                MaxConsecutiveCrashes = 2,
                CrashWindow = TimeSpan.FromMinutes(1),
                StableRunResetDuration = TimeSpan.FromMinutes(1)
            };

            await using var supervisor = new BackgroundServicesSupervisor(
                configStore, launcher, resolver, probe, killSwitch, chatStore, options: fastOptions);

            BackgroundSupervisorSnapshot initial = await supervisor.StartIfEnabledAsync();
            Assert.Equal(BackgroundServiceState.Running, initial.Backend.State);
            Assert.Single(launcher.Handles);

            // Crash #1 -> auto-restart #1
            launcher.Handles[0].SimulateCrash(exitCode: 137);
            await WaitUntilAsync(() => launcher.Handles.Count >= 2 && supervisor.GetSnapshot().Backend.State == BackgroundServiceState.Running);
            Assert.Equal(1, supervisor.GetSnapshot().Backend.RestartCount);

            // Crash #2 -> auto-restart #2
            launcher.Handles[1].SimulateCrash(exitCode: 1);
            await WaitUntilAsync(() => launcher.Handles.Count >= 3 && supervisor.GetSnapshot().Backend.State == BackgroundServiceState.Running);
            Assert.Equal(2, supervisor.GetSnapshot().Backend.RestartCount);

            // Crash #3 (> MaxConsecutiveCrashes=2) -> circuit breaker opens, no 4th process launched
            launcher.Handles[2].SimulateCrash(exitCode: 1);
            await WaitUntilAsync(() => supervisor.GetSnapshot().Backend.State == BackgroundServiceState.Crashed);
            await Task.Delay(120);
            Assert.Equal(3, launcher.Handles.Count);

            IReadOnlyList<BackgroundServiceAuditEntry> audits = chatStore.GetRecentBackgroundServiceAuditEntries(50);
            Assert.Contains(audits, a => a.EventType == "started" && a.ServiceName == "backend");
            Assert.Contains(audits, a => a.EventType == "crashed" && a.ExitCode == 137);
            Assert.Contains(audits, a => a.EventType == "restarted" && a.RestartCount == 1);
            Assert.Contains(audits, a => a.EventType == "circuit_open");
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public async Task Supervisor_KillSwitchAndDispose_CleanlyTerminateAllChildProcessTrees()
    {
        string tempDir = CreateTempDir();
        try
        {
            var configStore = new BackgroundServicesConfigStore(Path.Combine(tempDir, "bg.json"));
            configStore.SaveSettings(new BackgroundServicesSettings
            {
                Enabled = true,
                BackendEnabled = true,
                FrontendEnabled = true
            });

            var chatStore = new SqliteChatStore(Path.Combine(tempDir, "grail.db"));
            var sharedKs = new SharedKillSwitchState(Path.Combine(tempDir, "kill_switch.engaged"));
            var launcher = new FakeLauncher();
            var resolver = new FakeSpecResolver();
            var probe = new FakeHealthProbe(alwaysHealthy: true);
            var killSwitch = new KillSwitch();

            var supervisor = new BackgroundServicesSupervisor(
                configStore, launcher, resolver, probe, killSwitch, chatStore, sharedKs);

            BackgroundSupervisorSnapshot started = await supervisor.StartIfEnabledAsync();
            Assert.Equal(BackgroundServiceState.Running, started.Backend.State);
            Assert.Equal(BackgroundServiceState.Running, started.Frontend.State);
            Assert.Equal(2, launcher.Handles.Count);

            // Engage Kill Switch -> immediately terminates both child process trees
            killSwitch.Engage();
            await WaitUntilAsync(() =>
                supervisor.GetSnapshot().Backend.State == BackgroundServiceState.StoppedByKillSwitch &&
                supervisor.GetSnapshot().Frontend.State == BackgroundServiceState.StoppedByKillSwitch);

            Assert.All(launcher.Handles, h => Assert.True(h.TerminateTreeCalled));

            // Starting while Kill Switch is engaged launches nothing
            await supervisor.StartAllAsync();
            Assert.Equal(2, launcher.Handles.Count);

            // Reset Kill Switch, start again, then DisposeAsync -> cleanly terminates new children
            killSwitch.Reset();
            await supervisor.StartAllAsync();
            Assert.Equal(4, launcher.Handles.Count);

            await supervisor.DisposeAsync();
            Assert.True(launcher.Handles[2].TerminateTreeCalled);
            Assert.True(launcher.Handles[3].TerminateTreeCalled);
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [Fact]
    public void WindowsStartupManager_WithStartMinimized_WritesBackgroundArgWithoutSecrets()
    {
        var fakeRegistry = new FakeStartupRegistryBackend();
        string? lastReason = null;
        var manager = new WindowsStartupManager(fakeRegistry, (_, reason) => lastReason = reason);

        Assert.True(manager.SetEnabled(true, @"C:\Apps\Grail.App.exe", startMinimized: true));
        string? stored = fakeRegistry.GetValue(WindowsStartupManager.RegistryValueName);
        Assert.Equal("\"C:\\Apps\\Grail.App.exe\" --background", stored);
        Assert.Equal("UserOptInBackground", lastReason);
        Assert.False(ManagedProcessLaunchSpec.ContainsSecretPattern(stored!));

        // Idempotent repeat
        Assert.False(manager.SetEnabled(true, @"C:\Apps\Grail.App.exe", startMinimized: true));

        // Reversible opt-out
        Assert.True(manager.SetEnabled(false));
        Assert.Null(fakeRegistry.GetValue(WindowsStartupManager.RegistryValueName));
    }

    [Fact]
    public async Task ProcessTreeBackgroundLauncher_SmokeRunsAndExitsCleanlyWithoutShell()
    {
        using var launcher = new ProcessTreeBackgroundLauncher();
        var spec = new ManagedProcessLaunchSpec(
            FileName: "dotnet",
            Arguments: ["--version"],
            WorkingDirectory: AppContext.BaseDirectory);

        using IManagedProcessHandle handle = launcher.Start(spec);
        Assert.True(handle.ProcessId > 0);

        await WaitUntilAsync(() => handle.HasExited, timeoutMs: 5000);
        Assert.Equal(0, handle.ExitCode);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Condition was not met within the timeout.");
            }

            await Task.Delay(20);
        }
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"grail-bg-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDir(string path)
    {
        if (Directory.Exists(path))
        {
            try
            {
                Directory.Delete(path, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    private sealed class FakeSpecResolver(ManagedProcessLaunchSpec? customBackendSpec = null) : IBackgroundLaunchSpecResolver
    {
        public ManagedProcessLaunchSpec? Resolve(
            BackgroundServiceKind kind,
            BackgroundServicesSettings settings,
            out string? errorReason)
        {
            errorReason = null;
            if (kind == BackgroundServiceKind.Backend && customBackendSpec is not null)
            {
                return customBackendSpec;
            }

            return new ManagedProcessLaunchSpec(
                FileName: kind == BackgroundServiceKind.Backend ? "dotnet" : "node",
                Arguments: kind == BackgroundServiceKind.Backend
                    ? ["Grail.Backend.dll", "--urls", settings.GetBackendLocalUrl()]
                    : ["ng.js", "serve", "--host", "127.0.0.1", "--port", settings.FrontendPort.ToString()],
                WorkingDirectory: Path.GetTempPath());
        }
    }

    private sealed class FakeHealthProbe(bool alwaysHealthy) : IBackgroundHealthProbe
    {
        public Task<bool> IsHealthyAsync(Uri probeUri, CancellationToken cancellationToken = default) =>
            Task.FromResult(alwaysHealthy);
    }

    private sealed class FakeLauncher : IBackgroundProcessLauncher
    {
        private int _nextPid = 4000;
        public List<ManagedProcessLaunchSpec> StartedSpecs { get; } = [];
        public List<FakeProcessHandle> Handles { get; } = [];

        public IManagedProcessHandle Start(ManagedProcessLaunchSpec spec)
        {
            spec.ValidateNoSecretsInLaunchSpec();
            StartedSpecs.Add(spec);
            var handle = new FakeProcessHandle(Interlocked.Increment(ref _nextPid));
            Handles.Add(handle);
            return handle;
        }
    }

    private sealed class FakeProcessHandle(int pid) : IManagedProcessHandle
    {
        public int ProcessId { get; } = pid;
        public bool HasExited { get; private set; }
        public int? ExitCode { get; private set; }
        public bool TerminateTreeCalled { get; private set; }
        public event EventHandler? Exited;

        public void SimulateCrash(int exitCode)
        {
            if (HasExited)
            {
                return;
            }

            HasExited = true;
            ExitCode = exitCode;
            Exited?.Invoke(this, EventArgs.Empty);
        }

        public Task TerminateTreeAsync(CancellationToken cancellationToken = default)
        {
            TerminateTreeCalled = true;
            HasExited = true;
            ExitCode ??= 0;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeStartupRegistryBackend : IStartupRegistryBackend
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

        public string? GetValue(string name) => _values.TryGetValue(name, out string? value) ? value : null;
        public void SetValue(string name, string command) => _values[name] = command;
        public void DeleteValue(string name) => _values.Remove(name);
    }
}
