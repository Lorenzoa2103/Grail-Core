using Grail.Core.Config;
using Grail.Core.FileNavigation;
using Grail.Core.Integrations;
using Grail.Core.Policy;
using Grail.Core.Sync;

namespace Grail.Tests;

/// <summary>
/// Task 68 (preconfigurato attivo all'apertura) e Task 69 (Impostazioni
/// tutte in ordine con pin salvato): logica Core + agganci UI in sorgente.
/// Le prove live Windows (riavvio/persistenza) restano nel collaudo.
/// </summary>
public sealed class Task6869AutoSettingsTests
{
    [Fact]
    public void Settings_AllVisibleByDefault_AndChoiceSaved()
    {
        using var temp = new TempDir();
        var store = new FirstRunConfigStore(Path.Combine(temp.Path, "onboarding.json"));

        // Primo avvio: tutte in ordine come "apri tutte", nessuna scelta salvata.
        Assert.True(store.Load().ResolveSettingsAllVisible());

        // Scelta esplicita salvata e ritrovata al riavvio (nuovo store).
        store.Save(store.Load() with { SettingsAllVisible = false });
        var reopened = new FirstRunConfigStore(Path.Combine(temp.Path, "onboarding.json"));
        Assert.False(reopened.Load().ResolveSettingsAllVisible());
    }

    [Fact]
    public void Settings_PinMovesToTop_UnpinReturnsInOrder_AndPersists()
    {
        using var temp = new TempDir();
        string path = Path.Combine(temp.Path, "onboarding.json");
        var store = new FirstRunConfigStore(path);

        store.Save(store.Load().TogglePinnedSetting("browser"));
        store.Save(store.Load().TogglePinnedSetting("github"));

        // Persistenza dopo riavvio: pin salvati subito, senza pulsante Salva.
        var reopened = new FirstRunConfigStore(path);
        IReadOnlyList<string> pinned = reopened.Load().PinnedSettingsKeys ?? [];
        Assert.Equal(["browser", "github"], pinned);

        IReadOnlyList<SettingsNavigationItem> all =
            SettingsNavigationCatalog.Filter(string.Empty, showAdvanced: true);
        IReadOnlyList<SettingsNavigationItem> ordered =
            SettingsNavigationCatalog.OrderWithPinned(all, pinned);
        Assert.Equal("browser", ordered[0].Key);
        Assert.Equal("github", ordered[1].Key);
        // Le altre restano sotto in ordine di catalogo.
        Assert.Equal("gemini", ordered[2].Key);

        // Ricerca funzionante anche con le fissate.
        IReadOnlyList<SettingsNavigationItem> search =
            SettingsNavigationCatalog.Filter("browser", showAdvanced: false);
        Assert.Contains(search, i => i.Key == "browser");

        // Sfissa: torna nella sua posizione in ordine.
        reopened.Save(reopened.Load().TogglePinnedSetting("browser"));
        IReadOnlyList<string> afterUnpin = reopened.Load().PinnedSettingsKeys ?? [];
        IReadOnlyList<SettingsNavigationItem> reordered =
            SettingsNavigationCatalog.OrderWithPinned(all, afterUnpin);
        Assert.Equal("github", reordered[0].Key);
        Assert.True(
            reordered.ToList().FindIndex(i => i.Key == "browser") >
            reordered.ToList().FindIndex(i => i.Key == "eyes"));
    }

    [Fact]
    public void Folders_AllByDefaultOnFirstRun_ManualChoiceRespectedAfter()
    {
        using var temp = new TempDir();
        string path = Path.Combine(temp.Path, "file_navigation_config.json");
        var store = new FileNavigationConfigStore(path);

        // Primissimo avvio: Tutte di default, salvato subito.
        FileNavigationSettings first = store.EnsureFirstRunAllFoldersDefault(isFirstRun: true);
        Assert.True(first.AllowAllFolders);
        Assert.True(new FileNavigationConfigStore(path).Load().AllowAllFolders);

        // L'utente toglie il toggle: scelta salvata, non si riattiva da sola.
        store.SetAllowAllFolders(false);
        FileNavigationSettings after = store.EnsureFirstRunAllFoldersDefault(isFirstRun: true);
        Assert.False(after.AllowAllFolders);

        // Non primo avvio e nessuna configurazione: nessuna attivazione sorpresa.
        using var temp2 = new TempDir();
        var store2 = new FileNavigationConfigStore(Path.Combine(temp2.Path, "cfg.json"));
        Assert.False(store2.EnsureFirstRunAllFoldersDefault(isFirstRun: false).AllowAllFolders);
    }

    [Fact]
    public async Task RustDesk_AutoStartsWhenInstalled_ManualOffRespected()
    {
        using var temp = new TempDir();
        var runner = new FakeRustDeskRunner { ExePath = @"C:\Program Files\RustDesk\rustdesk.exe" };
        var store = new RustDeskConfigStore(new PassThroughProtector(), temp.Path);
        await using var service = new RustDeskService(store, new KillSwitch(), runner);

        // Installato e mai spento a mano: attivo da solo all'apertura.
        RustDeskOperationResult auto = await service.AutoStartIfInstalledAsync();
        Assert.True(auto.IsSuccess);
        Assert.True(runner.ProcessRunning);
        Assert.True(service.GetSettings().Enabled);

        // Spegnimento manuale esplicito: salvato e rispettato ai riavvii.
        await service.SetEnabledAsync(false);
        Assert.True(service.GetSettings().ManuallyDisabled);
        RustDeskOperationResult afterManualOff = await service.AutoStartIfInstalledAsync();
        Assert.Equal("manually_disabled", afterManualOff.Method);
        Assert.False(runner.ProcessRunning);
    }

    [Fact]
    public async Task RustDesk_NotInstalled_DeclaredWithoutBlocking()
    {
        using var temp = new TempDir();
        var runner = new FakeRustDeskRunner { ExePath = null };
        var store = new RustDeskConfigStore(new PassThroughProtector(), temp.Path);
        await using var service = new RustDeskService(store, new KillSwitch(), runner);

        RustDeskOperationResult auto = await service.AutoStartIfInstalledAsync();
        Assert.False(auto.IsSuccess);
        Assert.Equal("not_installed", auto.Method);
        Assert.Contains("non è installato", auto.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Backup_ActiveByDefaultWhenConfigured_ManualOffRespected()
    {
        using var temp = new TempDir();
        var configStore = new ReportSyncConfigStore(new PassThroughProtector(), temp.Path);
        var service = new EncryptedReportSyncService(
            configStore,
            new OfflineSyncQueueStore(Path.Combine(temp.Path, "queue")),
            new FakeSyncTransport());

        // Default: backup attivo, ma mai configurato resta guidato (Enabled off).
        Assert.True(ReportSyncSettings.Default.AutoBackupEnabled);
        Assert.False(service.EnsureAutoBackupActiveByDefault().Enabled);

        // Configurato ma trovato spento senza spegnimento manuale: riparte attivo.
        service.UpdateSettings(new ReportSyncSettings(
            Enabled: true,
            Owner: "owner",
            Repository: "reports",
            Branch: "main",
            AutoBackupEnabled: false));
        Assert.True(service.EnsureAutoBackupActiveByDefault().AutoBackupEnabled);

        // Spegnimento manuale esplicito: rispettato.
        service.UpdateSettings(service.GetSettings() with
        {
            AutoBackupEnabled = false,
            AutoBackupManuallyDisabled = true
        });
        Assert.False(service.EnsureAutoBackupActiveByDefault().AutoBackupEnabled);
    }

    [Fact]
    public void AutoStartAndSettingsUi_AreWiredInSource()
    {
        string root = FindRepoRoot();
        string main = File.ReadAllText(Path.Combine(root, "src/Grail.App/MainWindow.xaml.cs"));
        string mainXaml = File.ReadAllText(Path.Combine(root, "src/Grail.App/MainWindow.xaml"));

        // Task 68: ripartenza automatica da configurazione salvata.
        Assert.Contains("AutoConnectIfConfiguredAsync", main, StringComparison.Ordinal);
        Assert.Contains("AutoStartIfInstalledAsync", main, StringComparison.Ordinal);
        Assert.Contains("EnsureAutoBackupActiveByDefault", main, StringComparison.Ordinal);
        Assert.Contains("EnsureFirstRunAllFoldersDefault", main, StringComparison.Ordinal);
        Assert.Contains("ScreenProjectionManuallyDisabled", main, StringComparison.Ordinal);
        Assert.Contains("_agentLinkService.StartAutoPolling()", main, StringComparison.Ordinal);

        // Scheda Browser semplificata in Strumenti.
        Assert.Contains("x:Name=\"NavBrowserItem\"", mainXaml, StringComparison.Ordinal);
        Assert.Contains("<views:BrowserSectionView x:Name=\"BrowserView\"", mainXaml, StringComparison.Ordinal);
        string browserView = File.ReadAllText(Path.Combine(root, "src/Grail.App/Views/BrowserSectionView.xaml"));
        Assert.Contains("Content=\"Collega al browser\"", browserView, StringComparison.Ordinal);
        Assert.Contains("Content=\"Disconnetti\"", browserView, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ExtensionTokenBox\"", browserView, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ExtensionTokenStatusText\"", browserView, StringComparison.Ordinal);

        // Task 69: niente accesso rapido/altre impostazioni, pin + pallino.
        Assert.DoesNotContain("SettingsOriginOverlay", mainXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Accesso rapido", mainXaml, StringComparison.Ordinal);
        string guidedCode = File.ReadAllText(Path.Combine(root, "src/Grail.App/Views/GuidedSettingsSectionView.xaml.cs"));
        Assert.Contains("TogglePinnedSetting", guidedCode, StringComparison.Ordinal);
        Assert.Contains("ResolveSettingDotBrush", guidedCode, StringComparison.Ordinal);
        Assert.Contains("GroupPinned", guidedCode, StringComparison.Ordinal);
        string guidedXaml = File.ReadAllText(Path.Combine(root, "src/Grail.App/Views/GuidedSettingsSectionView.xaml"));
        Assert.Contains("Content=\"Mostra tutte le impostazioni\"", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"SettingsSearchBox\"", guidedXaml, StringComparison.Ordinal);

        // Crash avvio 2026-12-19: Checked da IsChecked=True in XAML scatta
        // prima che SettingsSearchBox esista; handler soppresso fino a
        // InitializeComponent completata e rebuild difensivo sui null.
        Assert.Contains("private bool _suppressImmediateSave = true;", guidedCode, StringComparison.Ordinal);
        Assert.Contains("SettingsSearchBox?.Text", guidedCode, StringComparison.Ordinal);
        Assert.Contains("SettingsNavigation is null", guidedCode, StringComparison.Ordinal);
        string skeletonXaml = File.ReadAllText(Path.Combine(root, "src/Grail.App/Controls/SkeletonPlaceholder.xaml"));
        Assert.DoesNotContain("ShimmerTranslate", skeletonXaml, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TASKS.md")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Repo root not found.");
    }

    private sealed class PassThroughProtector : IByteProtector
    {
        public byte[] Protect(byte[] plaintext) => [.. plaintext];
        public byte[] Unprotect(byte[] ciphertext) => [.. ciphertext];
    }

    private sealed class FakeSyncTransport : IReportSyncTransport
    {
        public Task<RemoteFileWriteResult> PutFileAsync(
            SyncRemoteTarget target, string remotePath, byte[] contentBytes,
            string commitMessage, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteFileWriteResult(true, "sha", 200, 1, "OK"));

        public Task<RemoteFileReadResult> GetFileAsync(
            SyncRemoteTarget target, string remotePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteFileReadResult(true, false, null, null, 404, "NotFound"));
    }

    private sealed class FakeRustDeskRunner : IRustDeskProcessRunner
    {
        public string? ExePath { get; set; }
        public bool ProcessRunning { get; set; }

        public string? FindRustDeskExecutable() => ExePath;
        public string? FindWingetExecutable() => null;
        public bool IsRustDeskProcessRunning() => ProcessRunning;
        public Task<bool> IsRustDeskServiceRunningAsync(CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<RustDeskCommandOutput> RunAsync(
            string fileName, IReadOnlyList<string> arguments,
            TimeSpan timeout, CancellationToken cancellationToken) =>
            Task.FromResult(new RustDeskCommandOutput(true, 0, "123456789", string.Empty));

        public bool StartDetached(string fileName, IReadOnlyList<string> arguments)
        {
            ProcessRunning = true;
            return true;
        }

        public (int StoppedCount, bool RemainingElevated) StopUserProcesses()
        {
            int count = ProcessRunning ? 1 : 0;
            ProcessRunning = false;
            return (count, false);
        }

        public bool OpenUrl(string url) => true;
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "grail-t6869-" + Guid.NewGuid().ToString("N")[..8]);

        public TempDir() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch
            {
                // Ignore cleanup errors.
            }
        }
    }
}
