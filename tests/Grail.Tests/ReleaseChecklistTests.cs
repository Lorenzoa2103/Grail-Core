using Grail.Core.Diagnostics;
using Grail.Core.Security;
using Xunit;

namespace Grail.Tests;

public sealed class ReleaseChecklistTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _storePath;

    public ReleaseChecklistTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "grail-checklist-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _storePath = Path.Combine(_tempDir, "release-checklist.json");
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
            // Ignore cleanup issues on temp folder.
        }
    }

    [Fact]
    public void Catalog_ContainsAll20RequiredItems_WithUniqueIdsAndOrders()
    {
        IReadOnlyList<ChecklistItemDefinition> items = ReleaseChecklistCatalog.All;
        Assert.Equal(20, items.Count);

        string[] expectedIds =
        [
            "first_run",
            "chat_cascade",
            "memory",
            "voice_wake",
            "eyes_privacy",
            "browser_playwright",
            "os_apps_files_media",
            "observer_perception",
            "autonomy_away",
            "worker_n8n_zapier",
            "dashboard_pc2",
            "rustdesk",
            "tailscale_fallback",
            "adolf_remote",
            "power_suspend_lock",
            "install_dependencies",
            "clean_shutdown",
            "ram_before_after",
            "docker_exe_build",
            "clean_pc_exe"
        ];

        Assert.Equal(expectedIds, items.Select(static i => i.Id).ToArray());
        Assert.Equal(Enumerable.Range(1, 20), items.Select(static i => i.Order));
        Assert.All(items, item =>
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Title));
            Assert.False(string.IsNullOrWhiteSpace(item.HowToTest));
            Assert.False(string.IsNullOrWhiteSpace(item.ExpectedResult));
            Assert.False(string.IsNullOrWhiteSpace(item.Category));
        });
        Assert.Equal(5, items.Count(static i => i.IsRemote));
    }

    [Fact]
    public void Store_UpdateItem_PersistsAtomically_AndComputesSummary()
    {
        DateTimeOffset fixedNow = new(2026, 12, 18, 9, 45, 0, TimeSpan.Zero);
        var store = new ReleaseChecklistStore(_storePath, () => fixedNow);

        ReleaseChecklistState initial = store.Load();
        ReleaseChecklistSummary initialSummary = ReleaseChecklistStore.ComputeSummary(initial);
        Assert.Equal(20, initialSummary.Total);
        Assert.Equal(0, initialSummary.Passed);
        Assert.Equal(0, initialSummary.Failed);
        Assert.Equal(20, initialSummary.Pending);

        store.UpdateItem("first_run", ChecklistItemStatus.Pass, "Tutto liscio su 4 passi.");
        store.UpdateItem("rustdesk", ChecklistItemStatus.Fail, "Servizio non avviato sul telefono.");

        // Reload with a brand-new store instance.
        var reloadedStore = new ReleaseChecklistStore(_storePath);
        ReleaseChecklistState reloaded = reloadedStore.Load();
        ReleaseChecklistSummary summary = ReleaseChecklistStore.ComputeSummary(reloaded);

        Assert.Equal(1, summary.Passed);
        Assert.Equal(1, summary.Failed);
        Assert.Equal(18, summary.Pending);
        Assert.Equal(2, summary.Completed);
        Assert.Equal(ChecklistItemStatus.Pass, ReleaseChecklistStore.GetResult(reloaded, "first_run").Status);
        Assert.Equal("Tutto liscio su 4 passi.", ReleaseChecklistStore.GetResult(reloaded, "first_run").Notes);
        Assert.Equal(fixedNow, ReleaseChecklistStore.GetResult(reloaded, "first_run").UpdatedUtc);
        Assert.False(File.Exists(_storePath + ".tmp"));
    }

    [Fact]
    public void Store_RedactsSecrets_InNotesAndMarkdownExport()
    {
        var store = new ReleaseChecklistStore(_storePath);
        const string fakeGroq = "gsk_1234567890abcdef1234567890abcdef";
        const string fakeGithub = "github_pat_1234567890ABCDEFGH";
        string rawNote = $"Provato con chiave {fakeGroq} e token {fakeGithub} | ok";

        store.UpdateItem("chat_cascade", ChecklistItemStatus.Pass, rawNote);

        string rawJson = File.ReadAllText(_storePath);
        Assert.DoesNotContain(fakeGroq, rawJson, StringComparison.Ordinal);
        Assert.DoesNotContain(fakeGithub, rawJson, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Placeholder, rawJson, StringComparison.Ordinal);

        ReleaseChecklistState loaded = store.Load();
        string markdown = ReleaseChecklistStore.ExportMarkdown(loaded, new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero));
        Assert.DoesNotContain(fakeGroq, markdown, StringComparison.Ordinal);
        Assert.DoesNotContain(fakeGithub, markdown, StringComparison.Ordinal);
        Assert.Contains("\\|", markdown, StringComparison.Ordinal);
        Assert.Contains("**PASS**", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Store_RamMeasurements_SaveComputeDelta_AndResetClearsEverything()
    {
        var store = new ReleaseChecklistStore(_storePath);
        const long mb = 1024L * 1024L;

        var before = new RamMeasurementSnapshot(
            "Prima (a riposo)",
            new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero),
            GrailWorkingSetBytes: 120 * mb,
            GrailPrivateBytes: 95 * mb,
            RelatedProcesses: []);

        var after = new RamMeasurementSnapshot(
            "Dopo (strumenti spenti)",
            new DateTimeOffset(2026, 12, 18, 9, 30, 0, TimeSpan.Zero),
            GrailWorkingSetBytes: 126 * mb,
            GrailPrivateBytes: 98 * mb,
            RelatedProcesses: [new RamProcessGroupSnapshot("tailscaled", 1, 22 * mb)]);

        store.SaveRamMeasurement(isBefore: true, before);
        store.SaveRamMeasurement(isBefore: false, after);
        store.UpdateItem("ram_before_after", ChecklistItemStatus.Pass, "Delta accettabile.");

        ReleaseChecklistState state = store.Load();
        Assert.NotNull(state.RamBefore);
        Assert.NotNull(state.RamAfter);
        Assert.Equal(22 * mb, state.RamAfter.RelatedTotalWorkingSetBytes);
        Assert.Equal(1, state.RamAfter.RelatedTotalCount);
        Assert.Equal("+6,0 MB", ReleaseChecklistStore.FormatDeltaMegabytes(120 * mb, 126 * mb));
        Assert.Equal("-3,0 MB", ReleaseChecklistStore.FormatDeltaMegabytes(126 * mb, 123 * mb));

        string markdown = ReleaseChecklistStore.ExportMarkdown(state);
        Assert.Contains("120,0 MB", markdown, StringComparison.Ordinal);
        Assert.Contains("126,0 MB", markdown, StringComparison.Ordinal);
        Assert.Contains("+6,0 MB", markdown, StringComparison.Ordinal);
        Assert.Contains("tailscaled×1", markdown, StringComparison.Ordinal);

        ReleaseChecklistState cleared = store.Reset();
        Assert.Null(cleared.RamBefore);
        Assert.Null(cleared.RamAfter);
        Assert.Equal(0, ReleaseChecklistStore.ComputeSummary(cleared).Completed);
    }

    [Fact]
    public void Store_HandlesCorruptJson_AndRejectsUnknownItemId()
    {
        File.WriteAllText(_storePath, "{ non-e-json-valido");
        var store = new ReleaseChecklistStore(_storePath);

        ReleaseChecklistState state = store.Load();
        Assert.Equal(20, ReleaseChecklistStore.ComputeSummary(state).Pending);

        Assert.Throws<ArgumentException>(() => store.UpdateItem("voce_inesistente", ChecklistItemStatus.Pass, null));
    }

    [Fact]
    public void RuntimeProcessRamSampler_CapturesCurrentProcessWithoutShell()
    {
        var sampler = new RuntimeProcessRamSampler();
        RamMeasurementSnapshot snapshot = sampler.Capture("Test");

        Assert.Equal("Test", snapshot.Label);
        Assert.True(snapshot.GrailWorkingSetBytes > 0);
        Assert.NotNull(snapshot.RelatedProcesses);
    }
}
