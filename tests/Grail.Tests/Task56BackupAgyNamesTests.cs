using Grail.Core.Snapshot;
using Grail.Core.Sync;

namespace Grail.Tests;

public sealed class Task56BackupAgyNamesTests
{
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
    public async Task DecryptAndVerifyWithCachedKek_UsesSavedKey_AndRejectsOlderPassphraseKeyClearly()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "grail-task56-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var snapshotService = new SystemSnapshotService(
                new FakeSnapshotCollector("Task56Marker", "1.0.0"),
                snapshotsDirectory: Path.Combine(tempRoot, "snapshots"));
            SnapshotGenerationResult snap = await snapshotService.CaptureAndSaveAsync("unit_test");
            Assert.True(snap.IsSuccess);
            SnapshotChainEntry entry = (await snapshotService.GetChainEntriesAsync())[0];
            byte[] snapshotBytes = await File.ReadAllBytesAsync(snap.FilePath!);

            using CachedRecoveryKek savedKek = ReportCryptoEngine.DeriveRecoveryKek(
                "frase-segreta-salvata-task56",
                iterations: EncryptedReportFormat.MinKdfIterations);
            EncryptedReportEnvelope envelope = ReportCryptoEngine.EncryptSnapshot(entry, snapshotBytes, savedKek);

            // Saved key: no passphrase re-entry needed.
            ReportRestoreResult restored = ReportCryptoEngine.DecryptAndVerifyWithCachedKek(envelope, savedKek);
            Assert.True(restored.IsSuccess);
            Assert.Equal(entry.SnapshotId, restored.Snapshot!.SnapshotId);

            // A key saved later (different salt) must fail with an actionable message,
            // not a generic wrong-passphrase error.
            using CachedRecoveryKek newerKek = ReportCryptoEngine.DeriveRecoveryKek(
                "frase-segreta-nuova-task56",
                iterations: EncryptedReportFormat.MinKdfIterations);
            ReportRestoreResult mismatch = ReportCryptoEngine.DecryptAndVerifyWithCachedKek(envelope, newerKek);
            Assert.False(mismatch.IsSuccess);
            Assert.Equal("Failed:SavedRecoveryKeyMismatch", mismatch.Summary);
            Assert.Contains("frase segreta precedente", mismatch.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("nessun file", mismatch.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ReportBackButton_GrayHoldVerify_AndAgyCombo_AreWiredWithoutTruncation()
    {
        string root = FindRepoRoot();
        string reportXaml = File.ReadAllText(Path.Combine(root, "src", "Grail.App", "Views", "ReportSectionView.xaml"));
        string reportCode = File.ReadAllText(Path.Combine(root, "src", "Grail.App", "Views", "ReportSectionView.xaml.cs"));
        string mainCode = File.ReadAllText(Path.Combine(root, "src", "Grail.App", "MainWindow.xaml.cs"));
        string githubXaml = File.ReadAllText(Path.Combine(root, "src", "Grail.App", "Views", "GitHubSyncSectionView.xaml"));
        string githubCode = File.ReadAllText(Path.Combine(root, "src", "Grail.App", "Views", "GitHubSyncSectionView.xaml.cs"));
        string agyXaml = File.ReadAllText(Path.Combine(root, "src", "Grail.App", "Views", "AgySectionView.xaml"));

        // Contextual back button: hidden by default, shown only from Backup GitHub.
        Assert.Contains("x:Name=\"BackToGitHubButton\"", reportXaml, StringComparison.Ordinal);
        Assert.Contains("Content=\"← Torna a Backup GitHub\"", reportXaml, StringComparison.Ordinal);
        Assert.Contains("Visibility=\"Collapsed\"", reportXaml, StringComparison.Ordinal);
        Assert.Contains("BackToGitHubRequested", reportCode, StringComparison.Ordinal);
        Assert.Contains("ReportView.SetBackToGitHubVisible(true)", mainCode, StringComparison.Ordinal);
        Assert.Contains("ReportView.SetBackToGitHubVisible(false)", mainCode, StringComparison.Ordinal);
        Assert.Contains("SelectSection(\"github\")", mainCode, StringComparison.Ordinal);

        // Verify: gray hold-to-confirm 1s, clear no-restore/no-cleartext explanation,
        // saved passphrase not asked again.
        Assert.Contains("x:Name=\"RestoreVerifyButton\"", githubXaml, StringComparison.Ordinal);
        // Task 74: hold-to-confirm ripristinato solo su questo pulsante.
        Assert.Contains("controls:HoldToConfirmButton", githubXaml, StringComparison.Ordinal);
        Assert.Contains("HoldDuration=\"0:0:1\"", githubXaml, StringComparison.Ordinal);
        Assert.Contains("Background=\"#6B7280\"", githubXaml, StringComparison.Ordinal);
        Assert.Contains("Non ripristina lo stato del PC", githubXaml, StringComparison.Ordinal);
        Assert.Contains("non scrive il report in chiaro su disco", githubXaml, StringComparison.Ordinal);
        Assert.Contains("non devi reinserirla", githubXaml, StringComparison.Ordinal);
        Assert.Contains("HasRecoveryKek()", githubCode, StringComparison.Ordinal);
        Assert.DoesNotContain("Inserisci prima la tua frase segreta", githubCode, StringComparison.Ordinal);

        // AGY request-type combo: wide enough for the full label, items padded.
        Assert.Contains("x:Name=\"AgyModeComboBox\" MinWidth=\"360\"", agyXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Width=\"255\"", agyXaml, StringComparison.Ordinal);
        Assert.Contains("Domanda / analisi (solo lettura, plan)", agyXaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Toolchain_UsesGenericMuseName_ExceptPreservedChecklistId()
    {
        string root = FindRepoRoot();
        string[] files =
        [
            "AGENTS.md", "HANDOFF.md", "PLAN.md", "QUESTIONS.md", "README.md",
            "TASKS.md", "DECISIONS.md", "GUIDA_ALL_USO.md",
            Path.Combine("src", "Grail.Core", "Config", "SettingsNavigationCatalog.cs"),
            Path.Combine("src", "Grail.App", "Views", "ReportSectionView.xaml"),
            Path.Combine("src", "Grail.App", "Views", "GitHubSyncSectionView.xaml"),
            Path.Combine("src", "Grail.App", "Views", "AgySectionView.xaml")
        ];

        foreach (string file in files)
        {
            string text = File.ReadAllText(Path.Combine(root, file));
            Assert.DoesNotContain("Ado" + "lf", text, StringComparison.OrdinalIgnoreCase);
        }

        // The only preserved personal-looking token is the saved checklist state id,
        // kept so existing collaudo progress is not lost; its visible title is generic.
        string checklist = File.ReadAllText(Path.Combine(
            root, "src", "Grail.Core", "Diagnostics", "ReleaseChecklistModels.cs"));
        Assert.Contains("Id: \"adolf_remote\"", checklist, StringComparison.Ordinal);
        Assert.Contains("Title: \"Comandi Muse da remoto\"", checklist, StringComparison.Ordinal);
    }

    private sealed class FakeSnapshotCollector(string appName, string appVersion) : ISystemSnapshotCollector
    {
        public Task<SystemSnapshot> CollectAsync(CancellationToken cancellationToken = default)
        {
            var snap = new SystemSnapshot(
                SchemaVersion: SystemSnapshotSchema.CurrentVersion,
                SnapshotId: Guid.NewGuid().ToString("N"),
                CapturedUtc: DateTimeOffset.UtcNow,
                AppVersion: "0.1.0",
                Redacted: false,
                Hardware: new HardwareSnapshot("Test CPU", "X64", 8, 16384, 8192, ["Test GPU"]),
                WindowsBuild: new WindowsBuildSnapshot("Microsoft Windows 11", "Windows 11 Pro", "Professional", "24H2", "26100", 1234, "10.0.26100", 60),
                Drivers: [],
                InstalledApps: [new InstalledAppSnapshot(appName, appVersion, "Task56", "20261218")],
                Services: [],
                Network: [],
                Disks: [new DiskSnapshot("C:\\", "Fixed", "NTFS", 500, 250, 50)],
                RecentErrors: []);
            return Task.FromResult(snap);
        }
    }
}
