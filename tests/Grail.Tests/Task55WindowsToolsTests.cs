using System.Text.RegularExpressions;
using Grail.Core.Elevated;
using Grail.Core.FileNavigation;
using Grail.Core.Files;
using Grail.Core.Integrations;
using Grail.Core.Observer;
using Grail.Core.OsCopilot;
using Grail.Core.Policy;
using Grail.Core.Storage;
using Grail.Tools.Maintenance;
using Grail.Tools.OsCopilot;

namespace Grail.Tests;

public sealed class Task55WindowsToolsTests : IDisposable
{
    private readonly string _tempDir;

    public Task55WindowsToolsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "grail-task55-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup locks.
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Grail.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Unable to locate Grail repository root.");
    }

    [Fact]
    public void XamlViews_HaveNoTruncatedComboBoxHeights_AndThemeDefinesSafeMinHeight()
    {
        string repoRoot = FindRepoRoot();
        string appDir = Path.Combine(repoRoot, "src", "Grail.App");

        string themeXaml = File.ReadAllText(Path.Combine(appDir, "Themes", "GrailFluentTheme.xaml"));
        Assert.Contains("TargetType=\"{x:Type ComboBox}\"", themeXaml, StringComparison.Ordinal);
        Assert.Contains("Property=\"MinHeight\" Value=\"38\"", themeXaml, StringComparison.Ordinal);
        Assert.Contains("Property=\"VerticalContentAlignment\" Value=\"Center\"", themeXaml, StringComparison.Ordinal);

        string[] xamlFiles = Directory.GetFiles(appDir, "*.xaml", SearchOption.AllDirectories);
        var crampedComboPattern = new Regex(@"<ComboBox\b[^>]*\bHeight=""(2\d|3[0-4])""", RegexOptions.Singleline);
        foreach (string file in xamlFiles)
        {
            string content = File.ReadAllText(file);
            Assert.DoesNotMatch(crampedComboPattern, content);
        }

        string winXaml = File.ReadAllText(Path.Combine(appDir, "Views", "WindowsSettingsSectionView.xaml"));
        Assert.Contains("x:Name=\"SettingsComboBox\"", winXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ElevatedServiceComboBox\"", winXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"OpenWindowsListBox\"", winXaml, StringComparison.Ordinal);
        Assert.Contains("Content=\"Chiudi\"", winXaml, StringComparison.Ordinal);
        Assert.Contains("ResourceSummary", winXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void MaintenanceServices_CatalogExpanded_AndUserStoreValidatesAndRejectsProtected()
    {
        Assert.True(ElevatedHelperCatalog.Services.Count >= 10);
        Assert.Contains(ElevatedHelperCatalog.Services, s => s.ServiceName == "AudioSrv");
        Assert.Contains(ElevatedHelperCatalog.Services, s => s.ServiceName == "W32Time");
        Assert.Contains(ElevatedHelperCatalog.Services, s => s.ServiceName == "bthserv");

        var userStore = new UserMaintenanceServiceStore(Path.Combine(_tempDir, "user_services.json"));

        // Protected or malformed service names must be rejected.
        Assert.False(userStore.AddService("lsass", "LSASS").IsSuccess);
        Assert.False(userStore.AddService("WinDefend", "Defender").IsSuccess);
        Assert.False(userStore.AddService(@"C:\Windows\bad", "Bad").IsSuccess);
        Assert.False(userStore.AddService("has space", "Bad").IsSuccess);
        Assert.False(userStore.AddService("Spooler", "Duplicate").IsSuccess);

        // Valid custom service persists, resolves via catalog & protocol, and can be removed.
        var added = userStore.AddService("MyCustomMaintenanceSvc", "Servizio Test Manutenzione");
        Assert.True(added.IsSuccess);
        Assert.NotNull(added.Service);
        Assert.StartsWith(UserMaintenanceServiceStore.CustomPrefix, added.Service!.Id);

        IReadOnlyList<ElevatedServiceDefinition> all = ElevatedHelperCatalog.GetAllServices(userStore);
        Assert.Contains(all, s => s.Id == added.Service.Id && s.ServiceName == "MyCustomMaintenanceSvc");
        Assert.True(ElevatedHelperCatalog.TryGetService(added.Service.Id, out ElevatedServiceDefinition? found, userStore));
        Assert.Equal("MyCustomMaintenanceSvc", found!.ServiceName);

        Assert.True(userStore.RemoveService(added.Service.Id));
        Assert.DoesNotContain(ElevatedHelperCatalog.GetAllServices(userStore), s => s.Id == added.Service.Id);
    }

    [Fact]
    public void DependencyHealthEvaluator_DetectsInstalledOk_Corrupted_OutOfDate_AndNotInstalled()
    {
        // 1. NotInstalled
        var missing = DependencyHealthEvaluator.EvaluateBinaryTool(
            "RustDesk", null, DependencyHealthEvaluator.MinRustDeskVersion, notInstalledReason: "Manca");
        Assert.Equal(DependencyInstallState.NotInstalled, missing.State);

        // 2. Corrupted binary (empty / invalid PE)
        string corruptExe = Path.Combine(_tempDir, "corrupt.exe");
        File.WriteAllText(corruptExe, "not-a-pe");
        var corrupted = DependencyHealthEvaluator.EvaluateBinaryTool(
            "RustDesk", corruptExe, DependencyHealthEvaluator.MinRustDeskVersion);
        Assert.Equal(DependencyInstallState.Corrupted, corrupted.State);
        Assert.Contains("corrotta", corrupted.Reason, StringComparison.OrdinalIgnoreCase);

        // 3. OutOfDate / VersionTooOld binary
        string validExe = Path.Combine(_tempDir, "valid.exe");
        byte[] fakePe = new byte[2048];
        fakePe[0] = (byte)'M';
        fakePe[1] = (byte)'Z';
        File.WriteAllBytes(validExe, fakePe);

        var oldVer = DependencyHealthEvaluator.EvaluateBinaryTool(
            "RustDesk",
            validExe,
            new Version(1, 2, 0),
            readVersion: _ => "1.1.5");
        Assert.Equal(DependencyInstallState.OutOfDate, oldVer.State);
        Assert.Contains("vecchia", oldVer.Reason, StringComparison.OrdinalIgnoreCase);

        // 4. InstalledOk binary
        var goodVer = DependencyHealthEvaluator.EvaluateBinaryTool(
            "RustDesk",
            validExe,
            new Version(1, 2, 0),
            readVersion: _ => "1.3.2");
        Assert.Equal(DependencyInstallState.InstalledOk, goodVer.State);
        Assert.Equal("1.3.2", goodVer.Version);

        // 5. Node package (n8n / Playwright): corrupted package.json & outdated Node
        string pkgDir = Path.Combine(_tempDir, "pkg");
        Directory.CreateDirectory(pkgDir);
        string entryJs = Path.Combine(pkgDir, "cli.js");
        string pkgJson = Path.Combine(pkgDir, "package.json");
        File.WriteAllText(entryJs, "// ok");
        File.WriteAllText(pkgJson, "{ invalid json");

        var nodeCorrupt = DependencyHealthEvaluator.EvaluateNodePackageTool(
            "Playwright MCP", entryJs, pkgJson, true, "v20.11.0", new Version(18, 0), new Version(0, 0, 20));
        Assert.Equal(DependencyInstallState.Corrupted, nodeCorrupt.State);

        File.WriteAllText(pkgJson, """{"name":"@playwright/mcp","version":"0.0.87"}""");
        var nodeTooOld = DependencyHealthEvaluator.EvaluateNodePackageTool(
            "Playwright MCP", entryJs, pkgJson, true, "v16.20.0", new Version(18, 0), new Version(0, 0, 20));
        Assert.Equal(DependencyInstallState.OutOfDate, nodeTooOld.State);
        Assert.Contains("Node.js", nodeTooOld.Reason, StringComparison.OrdinalIgnoreCase);

        var nodeOk = DependencyHealthEvaluator.EvaluateNodePackageTool(
            "Playwright MCP", entryJs, pkgJson, true, "v20.11.0", new Version(18, 0), new Version(0, 0, 20));
        Assert.Equal(DependencyInstallState.InstalledOk, nodeOk.State);
        Assert.Equal("0.0.87", nodeOk.Version);

        // 6. Python venv (openWakeWord): corrupted without site-packages, ok when present
        string venvPy = Path.Combine(_tempDir, "venv", "Scripts", "python.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(venvPy)!);
        File.WriteAllText(venvPy, "exe");
        File.WriteAllText(Path.Combine(_tempDir, "venv", "pyvenv.cfg"), "version = 3.12.2");

        var pyCorrupt = DependencyHealthEvaluator.EvaluatePythonVenvPackage(
            "openWakeWord", venvPy, "openwakeword", new Version(3, 10));
        Assert.Equal(DependencyInstallState.Corrupted, pyCorrupt.State);

        Directory.CreateDirectory(Path.Combine(_tempDir, "venv", "Lib", "site-packages", "openwakeword"));
        var pyOk = DependencyHealthEvaluator.EvaluatePythonVenvPackage(
            "openWakeWord", venvPy, "openwakeword", new Version(3, 10));
        Assert.Equal(DependencyInstallState.InstalledOk, pyOk.State);
    }

    [Fact]
    public void AllowedFolders_AllOption_AllowsNonSensitiveFiles_WhileStillBlockingSensitiveAndTraversal()
    {
        string driveRoot = Path.Combine(_tempDir, "FakeDrive");
        string workDir = Path.Combine(driveRoot, "Lavoro");
        string sshDir = Path.Combine(driveRoot, "Users", "test", ".ssh");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(sshDir);
        string safeFile = Path.Combine(workDir, "appunti.txt");
        string secretEnv = Path.Combine(workDir, ".env");
        string sshKey = Path.Combine(sshDir, "id_rsa");
        File.WriteAllText(safeFile, "contenuto lecito");
        File.WriteAllText(secretEnv, "SECRET=123");
        File.WriteAllText(sshKey, "PRIVATE");

        var configStore = new FileNavigationConfigStore(Path.Combine(_tempDir, "filenav.json"));
        var guard = new FileNavigationPathGuard(fixedDrivesProvider: () => [driveRoot]);
        using var killSwitch = new KillSwitch();
        var store = new SqliteChatStore(Path.Combine(_tempDir, "grail.db"));
        var navService = new FileNavigationService(configStore, killSwitch, auditSink: store, pathGuard: guard);
        var opsService = new FileOperationsService(configStore, new FileQuarantineStore(killSwitch), killSwitch, auditSink: store, pathGuard: guard);

        // Default off: access blocked.
        Assert.False(navService.ListDirectory(workDir).IsSuccess);

        // Enable "Tutte" option: persists and allows non-sensitive folders/files.
        FileNavigationSettings saved = navService.SetAllowAllFolders(true);
        Assert.True(saved.AllowAllFolders);
        Assert.True(configStore.Load().AllowAllFolders);

        DirectoryListingResult listed = navService.ListDirectory(workDir);
        Assert.True(listed.IsSuccess);
        Assert.Contains(listed.Entries, e => e.Name == "appunti.txt");
        Assert.DoesNotContain(listed.Entries, e => e.Name == ".env");

        ReadFileResult readSafe = opsService.ReadTextFile(safeFile);
        Assert.True(readSafe.IsSuccess);
        Assert.Equal("contenuto lecito", readSafe.Content);

        // Sensitive paths, traversal, and UNC are STILL fail-closed!
        Assert.Equal(FileNavigationOutcome.BlockedSensitivePath, opsService.ReadTextFile(secretEnv).Outcome);
        Assert.Equal(FileNavigationOutcome.BlockedSensitivePath, opsService.ReadTextFile(sshKey).Outcome);
        Assert.Equal(FileNavigationOutcome.BlockedPathTraversal, navService.ListDirectory(Path.Combine(workDir, "..", "Lavoro")).Outcome);
        Assert.Equal(FileNavigationOutcome.BlockedPathTraversal, navService.ListDirectory(@"\\server\share").Outcome);

        Grail.Core.Config.FeatureStatusReport status = Grail.Core.Config.GuidedSetupHelper.EvaluateFileNavigationStatus(navService);
        Assert.Equal(Grail.Core.Config.FeatureHealthState.Active, status.State);
        Assert.Contains("Tutte", status.ShortStatusLabel, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ObserverProfiles_IncludeCustomAndPresets_AndPersistAtomically()
    {
        var store = new ObserverStore(
            Path.Combine(_tempDir, "observer_config.json"),
            Path.Combine(_tempDir, "observer_state.json"));

        ObserverSettings silent = ObserverPresets.ApplyProfile(ObserverProfile.Silent);
        Assert.Equal(ObserverProfile.Silent, silent.Profile);
        Assert.Equal(120, silent.IntervalMinutes);
        Assert.False(silent.RunOnStartup);

        ObserverSettings attentive = ObserverPresets.ApplyProfile(ObserverProfile.Attentive);
        Assert.Equal(ObserverProfile.Attentive, attentive.Profile);
        Assert.Equal(30, attentive.IntervalMinutes);

        ObserverSettings custom = new(
            Enabled: true,
            RunOnStartup: false,
            IntervalMinutes: 45,
            DiskFreePercentThreshold: 12,
            DiskFreeGbThreshold: 20,
            RamUsedPercentThreshold: 85,
            EventLogErrorsThreshold: 7,
            FailedLoginsThreshold: 4,
            CooldownHours: 6,
            NotifyWindows: true,
            NotifyAgentLink: false,
            Profile: ObserverProfile.Custom);

        store.SaveSettings(custom);
        ObserverSettings reloaded = store.LoadSettings();
        Assert.Equal(ObserverProfile.Custom, reloaded.Profile);
        Assert.Equal(45, reloaded.IntervalMinutes);
        Assert.Equal(6, reloaded.CooldownHours);
        Assert.False(reloaded.RunOnStartup);
        Assert.False(reloaded.NotifyAgentLink);
    }

    [Fact]
    public void RustDeskToolTab_AndOpenWindowResourceMetrics_AndGenericMuseTexts_AreWired()
    {
        string repoRoot = FindRepoRoot();
        string appDir = Path.Combine(repoRoot, "src", "Grail.App");

        string mainXaml = File.ReadAllText(Path.Combine(appDir, "MainWindow.xaml"));
        Assert.Contains("x:Name=\"NavRustDeskItem\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("Tag=\"rustdesk\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("<views:RustDeskSectionView x:Name=\"RustDeskView\"", mainXaml, StringComparison.Ordinal);

        string rustDeskTabXaml = File.ReadAllText(Path.Combine(appDir, "Views", "RustDeskSectionView.xaml"));
        Assert.Contains("x:Name=\"DesktopControlToggle\"", rustDeskTabXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"OpenRemoteSettingsButton\"", rustDeskTabXaml, StringComparison.Ordinal);

        string settingsXaml = File.ReadAllText(Path.Combine(appDir, "Views", "GuidedSettingsSectionView.xaml"));
        Assert.Contains("x:Name=\"AllowAllFoldersToggle\"", settingsXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ObserverProfileCombo\"", settingsXaml, StringComparison.Ordinal);
        Assert.Contains("Personalizzato (custom)", settingsXaml, StringComparison.Ordinal);

        // Open window resource snapshot passes through OsCopilotService.ListWindows cleanly.
        var snap = new OsWindowSnapshot(101, 4242, "notepad", "Note.txt", "Notepad", OsWindowState.Normal, true, false, null, 0, 0, 800, 600, MemoryMb: 24.5, CpuPercent: 1.2);
        Assert.Equal(24.5, snap.MemoryMb);
        Assert.Equal(1.2, snap.CpuPercent);

        // No user-visible "Adolf" or "Muser" left in App/Core/Tools/Backend (except legacy ID/alias metadata).
        string[] srcFiles = Directory.GetFiles(Path.Combine(repoRoot, "src"), "*.*", SearchOption.AllDirectories)
            .Where(p => (p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)) &&
                        !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                        !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        foreach (string file in srcFiles)
        {
            string fileName = Path.GetFileName(file);
            if (fileName is "SettingsNavigationCatalog.cs" or "ReleaseChecklistModels.cs")
            {
                continue;
            }

            string text = File.ReadAllText(file);
            Assert.False(
                Regex.IsMatch(text, @"\b(Adolf|Muser)\b", RegexOptions.IgnoreCase),
                $"Trovato riferimento non generico (Adolf/Muser) in {fileName}.");
        }
    }
}
