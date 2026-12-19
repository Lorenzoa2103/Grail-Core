using Grail.Core.Antigravity;
using Grail.Core.Policy;

namespace Grail.Tests;

/// <summary>
/// Guard allowlist e runner processi del ponte Antigravity (Task 70).
/// I test del ponte/sessioni sono in Task70AntigravityBridgeTests.
/// </summary>
public sealed class AntigravityCliTests
{
    [Fact]
    public void Guard_RejectsShells_RelativePaths_AndWorkspaceEscapes()
    {
        using var sandbox = new TestSandbox();
        var guard = new AntigravityWorkspaceGuard();
        string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string cmdExe = Path.Combine(system32, "cmd.exe");

        // Reject bare PATH executable name
        Assert.False(guard.TryValidateExecutable("agy.exe", out _, out _));
        // Reject shells even with absolute path
        Assert.False(guard.TryValidateExecutable(cmdExe, out _, out _));
        // Reject arbitrary non-agy executable
        string fakeOther = Path.Combine(sandbox.RootDir, "other.exe");
        File.WriteAllText(fakeOther, "stub");
        Assert.False(guard.TryValidateExecutable(fakeOther, out _, out _));
        // Accept explicit absolute agy.exe
        Assert.True(guard.TryValidateExecutable(sandbox.FakeAgyExe, out string canonicalExe, out _));
        Assert.Equal(Path.GetFullPath(sandbox.FakeAgyExe), canonicalExe);

        var settings = new AntigravityCliSettings(
            Enabled: true,
            ExecutablePath: sandbox.FakeAgyExe,
            AllowedWorkspaces: [sandbox.ProjectDir]);

        // Sibling directory sharing prefix (project vs project2) must be rejected
        string siblingTrap = sandbox.ProjectDir + "2";
        Directory.CreateDirectory(siblingTrap);
        AntigravityValidationResult siblingResult = guard.Validate(
            settings,
            new AntigravityCliRequest("Fix bug", siblingTrap));
        Assert.False(siblingResult.IsValid);
        Assert.Equal(AntigravityCliOutcome.BlockedWorkspaceNotAllowed, siblingResult.FailureOutcome);

        // Traversal in subdirectory must be rejected
        AntigravityValidationResult traversalResult = guard.Validate(
            settings,
            new AntigravityCliRequest("Fix bug", sandbox.ProjectDir, WorkingSubdirectory: "..\\outside"));
        Assert.False(traversalResult.IsValid);
        Assert.Equal(AntigravityCliOutcome.BlockedWorkspaceNotAllowed, traversalResult.FailureOutcome);

        // Rooted subdirectory must be rejected
        AntigravityValidationResult rootedSubdir = guard.Validate(
            settings,
            new AntigravityCliRequest("Fix bug", sandbox.ProjectDir, WorkingSubdirectory: sandbox.RootDir));
        Assert.False(rootedSubdir.IsValid);
        Assert.Equal(AntigravityCliOutcome.BlockedWorkspaceNotAllowed, rootedSubdir.FailureOutcome);

        // Valid workspace + nested subdirectory succeeds with typed ArgumentList (no shell string)
        AntigravityValidationResult ok = guard.Validate(
            settings,
            new AntigravityCliRequest("Refactor parser; & calc.exe", sandbox.ProjectDir, WorkingSubdirectory: "src", Mode: AntigravityTaskMode.Ask));
        Assert.True(ok.IsValid);
        Assert.Equal(Path.GetFullPath(sandbox.ProjectSrcDir), ok.CanonicalWorkingDirectory);
        Assert.Equal(
            ["--print", "Refactor parser; & calc.exe", "--add-dir", Path.GetFullPath(sandbox.ProjectSrcDir), "--mode", "plan"],
            ok.Arguments);
    }

    [Fact]
    public async Task ProcessTreeRunner_EnforcesTimeout_AndKillsRealProcess()
    {
        using var sandbox = new TestSandbox();
        string pingExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe");
        var runner = new ProcessTreeAntigravityRunner();

        var spec = new AntigravityProcessSpec(
            ExecutablePath: pingExe,
            WorkingDirectory: sandbox.ProjectDir,
            Arguments: ["-n", "15", "127.0.0.1"],
            Timeout: TimeSpan.FromMilliseconds(350));

        AntigravityProcessRunResult runResult = await runner.RunAsync(spec);

        Assert.True(runResult.TimedOut);
        Assert.False(runResult.Cancelled);
        Assert.Null(runResult.ExitCode);
        Assert.True(runResult.DurationMs < 6000, $"Expected fast timeout termination, got {runResult.DurationMs} ms.");
    }

    [Fact]
    public async Task GlobalKillSwitch_CancelsRunningProcessImmediately()
    {
        using var sandbox = new TestSandbox();
        string pingExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe");
        var sharedKill = new SharedKillSwitchState(sandbox.SharedKillPath);

        using (var ksLive = new KillSwitch())
        {
            var runner = new ProcessTreeAntigravityRunner(sharedKill);
            var spec = new AntigravityProcessSpec(
                ExecutablePath: pingExe,
                WorkingDirectory: sandbox.ProjectDir,
                Arguments: ["-n", "20", "127.0.0.1"],
                Timeout: TimeSpan.FromSeconds(30));

            Task<AntigravityProcessRunResult> runTask = runner.RunAsync(spec, ksLive.Token);
            await Task.Delay(250);
            ksLive.Engage();

            AntigravityProcessRunResult result = await runTask;
            Assert.True(result.Cancelled);
            Assert.False(result.TimedOut);
            Assert.True(result.DurationMs < 6000, $"Expected fast kill-switch termination, got {result.DurationMs} ms.");
        }

        {
            var runner = new ProcessTreeAntigravityRunner(sharedKill);
            var spec = new AntigravityProcessSpec(
                ExecutablePath: pingExe,
                WorkingDirectory: sandbox.ProjectDir,
                Arguments: ["-n", "20", "127.0.0.1"],
                Timeout: TimeSpan.FromSeconds(30));

            Task<AntigravityProcessRunResult> runTask = runner.RunAsync(spec);
            await Task.Delay(250);
            sharedKill.SetEngaged(true);

            AntigravityProcessRunResult result = await runTask;
            Assert.True(result.Cancelled);
            Assert.False(result.TimedOut);
            Assert.True(result.DurationMs < 6000, $"Expected fast shared kill-switch termination, got {result.DurationMs} ms.");
        }
    }

    private sealed class TestSandbox : IDisposable
    {
        public string RootDir { get; }
        public string ProjectDir { get; }
        public string ProjectSrcDir { get; }
        public string FakeAgyExe { get; }
        public string ConfigPath { get; }
        public string DbPath { get; }
        public string SharedKillPath { get; }

        public TestSandbox()
        {
            RootDir = Path.Combine(Path.GetTempPath(), "grail-agy-tests-" + Guid.NewGuid().ToString("N"));
            ProjectDir = Path.Combine(RootDir, "project");
            ProjectSrcDir = Path.Combine(ProjectDir, "src");
            FakeAgyExe = Path.Combine(RootDir, "bin", "agy.exe");
            ConfigPath = Path.Combine(RootDir, "config", "antigravity_cli_config.json");
            DbPath = Path.Combine(RootDir, "db", "test.db");
            SharedKillPath = Path.Combine(RootDir, "kill_switch.engaged");

            Directory.CreateDirectory(ProjectSrcDir);
            Directory.CreateDirectory(Path.GetDirectoryName(FakeAgyExe)!);
            File.WriteAllText(FakeAgyExe, "stub-binary");
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(RootDir))
                {
                    Directory.Delete(RootDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }
}
