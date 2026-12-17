using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Grail.Core.Agent;
using Grail.Core.Brain;
using Grail.Core.Chat;
using Grail.Core.FileNavigation;
using Grail.Core.Files;
using Grail.Core.Integrations;
using Grail.Core.Maintenance;
using Grail.Core.Policy;
using Grail.Core.Tools;
using Grail.Core.UiAutomation;
using Grail.Core.Vision;
using Grail.Core.Web;
using Grail.Tools;
using Grail.Tools.Files;

namespace Grail.Tests;

public sealed class HandsToolsTests : IDisposable
{
    private readonly string _tempRoot;

    public HandsToolsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "grail-hands-tests-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup races.
        }
    }

    [Fact]
    public void FileOperations_ReadWriteRenameMoveCopyQuarantineRestorePurge_WorksInsideAllowlist()
    {
        string allowed = Path.Combine(_tempRoot, "Docs");
        string outside = Path.Combine(_tempRoot, "Outside");
        string quarantineDir = Path.Combine(_tempRoot, "quarantine");
        string cfgPath = Path.Combine(_tempRoot, "filenav.json");
        Directory.CreateDirectory(allowed);
        Directory.CreateDirectory(outside);

        var cfgStore = new FileNavigationConfigStore(cfgPath);
        cfgStore.AddFolder(allowed);
        var ks = new KillSwitch();
        var qStore = new FileQuarantineStore(ks, quarantineDir);
        var svc = new FileOperationsService(cfgStore, qStore, ks);

        // Write
        string notePath = Path.Combine(allowed, "note.txt");
        FileMutationResult wr = svc.WriteTextFile(notePath, "Ciao mondo! api_key=SUPERSECRET1234567890", overwrite: false);
        Assert.True(wr.IsSuccess);
        Assert.True(File.Exists(notePath));

        // Read with secret redaction & limit
        ReadFileResult rd = svc.ReadTextFile(notePath, maxChars: 100);
        Assert.True(rd.IsSuccess);
        Assert.DoesNotContain("SUPERSECRET1234567890", rd.Content);

        // Binary rejection
        string binPath = Path.Combine(allowed, "data.bin");
        File.WriteAllBytes(binPath, [0x89, 0x50, 0x4E, 0x47, 0x00, 0x01]);
        Assert.False(svc.ReadTextFile(binPath).IsSuccess);

        // Copy
        string copyPath = Path.Combine(allowed, "note_copy.txt");
        Assert.True(svc.CopyFile(notePath, copyPath).IsSuccess);
        Assert.True(File.Exists(copyPath));

        // Rename
        Assert.True(svc.RenameFile(copyPath, "note_renamed.txt").IsSuccess);
        string renamedPath = Path.Combine(allowed, "note_renamed.txt");
        Assert.True(File.Exists(renamedPath));
        Assert.False(File.Exists(copyPath));

        // Move
        string subDir = Path.Combine(allowed, "Sub");
        Directory.CreateDirectory(subDir);
        string movedPath = Path.Combine(subDir, "note_moved.txt");
        Assert.True(svc.MoveFile(renamedPath, movedPath).IsSuccess);
        Assert.True(File.Exists(movedPath));

        // Delete moves to quarantine (not permanent)
        FileMutationResult del = svc.DeleteFileToQuarantine(movedPath, "test_delete");
        Assert.True(del.IsSuccess);
        Assert.False(File.Exists(movedPath));
        Assert.False(string.IsNullOrWhiteSpace(del.QuarantineId));

        // Index.json must not contain raw file contents
        string indexJson = File.ReadAllText(qStore.IndexPath);
        Assert.DoesNotContain("SUPERSECRET", indexJson);
        Assert.DoesNotContain("Ciao mondo", indexJson);

        // List & Restore
        IReadOnlyList<QuarantineEntryMetadata> listed = svc.ListQuarantinedFiles();
        Assert.Single(listed);
        Assert.True(svc.RestoreQuarantinedFile(del.QuarantineId!).IsSuccess);
        Assert.True(File.Exists(movedPath));

        // Delete again and test purge guard
        FileMutationResult del2 = svc.DeleteFileToQuarantine(movedPath);
        Assert.False(svc.PurgeQuarantinedFile(del2.QuarantineId!, confirmPermanent: false).IsSuccess);
        Assert.True(svc.PurgeQuarantinedFile(del2.QuarantineId!, confirmPermanent: true).IsSuccess);
        Assert.Empty(svc.ListQuarantinedFiles());

        // Outside allowlist, traversal, sensitive file blocked
        Assert.False(svc.WriteTextFile(Path.Combine(outside, "evil.txt"), "x").IsSuccess);
        Assert.False(svc.WriteTextFile(Path.Combine(allowed, "..", "Outside", "evil.txt"), "x").IsSuccess);
        Assert.False(svc.WriteTextFile(Path.Combine(allowed, ".env"), "SECRET=1").IsSuccess);
        Assert.False(svc.RenameFile(notePath, "../escape.txt").IsSuccess);
    }

    [Fact]
    public void FileOperations_KillSwitch_BlocksAndUndoToolExposesPaths()
    {
        string allowed = Path.Combine(_tempRoot, "Docs");
        Directory.CreateDirectory(allowed);
        var cfgStore = new FileNavigationConfigStore(Path.Combine(_tempRoot, "fn.json"));
        cfgStore.AddFolder(allowed);
        var ks = new KillSwitch();
        var svc = new FileOperationsService(cfgStore, new FileQuarantineStore(ks, Path.Combine(_tempRoot, "q")), ks);

        string src = Path.Combine(allowed, "a.txt");
        string dst = Path.Combine(allowed, "b.txt");
        File.WriteAllText(src, "hello");

        var moveTool = new MoveFileTool(svc);
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(new { source_path = src, destination_path = dst }));
        IReadOnlyList<string> targets = ((IFileModifyingTool)moveTool).GetTargetFilePaths(doc.RootElement);
        Assert.Equal(2, targets.Count);

        ks.Engage();
        Assert.Equal(FileNavigationOutcome.BlockedKillSwitch, svc.ReadTextFile(src).Outcome);
        Assert.Equal(FileNavigationOutcome.BlockedKillSwitch, svc.WriteTextFile(dst, "x").Outcome);
    }

    [Fact]
    public async Task WebService_SearchFetchAndBrowser_MockedAndGuarded()
    {
        string ddgHtml = """
            <html><body>
              <a class="result__a" href="https://example.com/article">Esempio &amp; Guida</a>
              <a class="result__snippet">Breve estratto utile.</a>
              <a class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fdocs.example.org%2Fpage">Docs</a>
              <div class="result__snippet">Seconda fonte.</div>
            </body></html>
            """;

        string pageHtml = """
            <html><head><title>Titolo Pagina</title><script>alert('bad')</script><style>body{}</style></head>
            <body><h1>Ciao</h1><p>Contenuto pubblico con api_key=LEAKED999999999999</p></body></html>
            """;

        var handler = new StubHttpHandler(req =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("duckduckgo.com", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ddgHtml, Encoding.UTF8, "text/html") };
            }

            if (url == "https://example.com/article")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(pageHtml, Encoding.UTF8, "text/html") };
            }

            if (url == "https://example.com/bot")
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("<html>Please verify you are human (cf-turnstile)</html>", Encoding.UTF8, "text/html") };
            }

            if (url == "https://example.com/bin")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) { Headers = { ContentType = new("application/octet-stream") } } };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        string? openedUrl = null;
        var launcher = new StubBrowserLauncher(u => openedUrl = u);
        var ks = new KillSwitch();
        var web = new WebService(new HttpClient(handler), ks, launcher);

        // Search
        WebSearchResult search = await web.SearchAsync("test", 5);
        Assert.True(search.IsSuccess);
        Assert.Equal(2, search.Results.Count);
        Assert.Equal("Esempio & Guida", search.Results[0].Title);
        Assert.Equal("https://docs.example.org/page", search.Results[1].Url);

        // Fetch strips scripts and redacts secrets
        WebFetchResult fetch = await web.FetchPageAsync("https://example.com/article");
        Assert.True(fetch.IsSuccess);
        Assert.Equal("Titolo Pagina", fetch.Title);
        Assert.DoesNotContain("alert", fetch.Content);
        Assert.DoesNotContain("LEAKED999999999999", fetch.Content);
        Assert.Contains("Contenuto pubblico", fetch.Content);

        // Anti-bot blocked honestly
        WebFetchResult bot = await web.FetchPageAsync("https://example.com/bot");
        Assert.False(bot.IsSuccess);
        Assert.Equal(WebOutcome.BlockedByAntiBot, bot.Outcome);

        // Binary rejected
        WebFetchResult bin = await web.FetchPageAsync("https://example.com/bin");
        Assert.False(bin.IsSuccess);
        Assert.Equal(WebOutcome.BlockedUnsupportedContentType, bin.Outcome);

        // SSRF & invalid schemes blocked
        Assert.Equal(WebOutcome.BlockedPrivateNetwork, (await web.FetchPageAsync("http://127.0.0.1/secret")).Outcome);
        Assert.Equal(WebOutcome.BlockedPrivateNetwork, (await web.FetchPageAsync("http://localhost:8080")).Outcome);
        Assert.Equal(WebOutcome.BlockedPrivateNetwork, (await web.FetchPageAsync("http://192.168.1.1/")).Outcome);
        Assert.Equal(WebOutcome.BlockedInvalidUrl, (await web.FetchPageAsync("file:///C:/Windows/win.ini")).Outcome);
        Assert.Equal(WebOutcome.BlockedInvalidUrl, (await web.FetchPageAsync("https://user:pass@example.com/")).Outcome);

        // Browser open
        BrowserOpenResult opened = web.OpenInBrowser("https://example.com/article");
        Assert.True(opened.IsSuccess);
        Assert.Equal("https://example.com/article", openedUrl);
        Assert.False(web.OpenInBrowser("javascript:alert(1)").IsSuccess);
    }

    [Fact]
    public async Task ScreenVision_InMemoryOnly_BadgeToggles_AndProviderGating()
    {
        var ks = new KillSwitch();
        var backend = new StubUiBackend();
        var badgeEvents = new List<bool>();
        BrainSettings currentBrain = BrainSettings.Default with { ActiveProviderMode = AiProviderMode.Groq };

        var vision = new ScreenVisionService(
            backend,
            ks,
            brainSettingsProvider: () => currentBrain,
            visionAnalyzer: (_, _, _) => Task.FromResult<string?>("Vedo una finestra di test."),
            currentProcessId: 9999);
        vision.LookingStateChanged += (_, looking) => badgeEvents.Add(looking);

        // Local capture without sending to model works even on Groq
        ScreenCaptureResult local = await vision.CaptureAsync(sendToModel: false);
        Assert.True(local.IsSuccess);
        Assert.False(local.SentToModel);
        Assert.False(vision.IsLooking);
        Assert.Equal([true, false], badgeEvents);

        // Sending to text-only Groq is blocked
        ScreenCaptureResult blocked = await vision.CaptureAsync(sendToModel: true);
        Assert.False(blocked.IsSuccess);
        Assert.Equal(ScreenVisionOutcome.BlockedNoVisionProvider, blocked.Outcome);

        // Self-window blocked
        ScreenCaptureResult self = await vision.CaptureAsync(windowHandle: 42);
        Assert.False(self.IsSuccess);
        Assert.Equal(ScreenVisionOutcome.BlockedSelfWindow, self.Outcome);

        // Switching to Gemini allows vision analysis
        currentBrain = BrainSettings.Default with { ActiveProviderMode = AiProviderMode.Gemini };
        ScreenCaptureResult analyzed = await vision.CaptureAsync(sendToModel: true, question: "Cosa vedi?");
        Assert.True(analyzed.IsSuccess);
        Assert.True(analyzed.SentToModel);
        Assert.Equal("Vedo una finestra di test.", analyzed.ModelAnalysis);
        Assert.False(vision.IsLooking);

        // Kill switch blocks
        ks.Engage();
        Assert.Equal(ScreenVisionOutcome.BlockedKillSwitch, (await vision.CaptureAsync()).Outcome);
    }

    [Fact]
    public async Task Maintenance_DiskCleanQuarantineAndSevenAreaHealth()
    {
        string allowed = Path.Combine(_tempRoot, "Work");
        string fakeTemp = Path.Combine(_tempRoot, "Temp");
        string quarantineDir = Path.Combine(_tempRoot, "q");
        Directory.CreateDirectory(Path.Combine(allowed, "Big"));
        Directory.CreateDirectory(Path.Combine(allowed, "Small"));
        Directory.CreateDirectory(fakeTemp);

        File.WriteAllBytes(Path.Combine(allowed, "Big", "big.dat"), new byte[10_000]);
        File.WriteAllBytes(Path.Combine(allowed, "Small", "small.dat"), new byte[500]);

        string oldTmp = Path.Combine(fakeTemp, "old.tmp");
        string newTmp = Path.Combine(fakeTemp, "new.tmp");
        File.WriteAllText(oldTmp, "old temp content");
        File.WriteAllText(newTmp, "fresh temp content");
        File.SetLastWriteTimeUtc(oldTmp, DateTime.UtcNow.AddDays(-10));

        var cfgStore = new FileNavigationConfigStore(Path.Combine(_tempRoot, "fn.json"));
        cfgStore.AddFolder(allowed);
        var ks = new KillSwitch();
        var qStore = new FileQuarantineStore(ks, quarantineDir);
        var probe = new StubMaintenanceProbe(fakeTemp);
        var maint = new MaintenanceService(probe, cfgStore, qStore, ks);

        // Disk usage
        DiskUsageResult disk = maint.AnalyzeDiskUsage(allowed);
        Assert.True(disk.IsSuccess);
        Assert.Equal(10_500, disk.TotalBytes);
        Assert.Equal("Big", disk.TopFolders[0].Name);

        // Scan cleanable (only old.tmp)
        CleanScanResult scan = maint.ScanCleanableFiles(minAgeDays: 3);
        Assert.True(scan.IsSuccess);
        Assert.Single(scan.Items);
        Assert.Equal("old.tmp", scan.Items[0].FileName);

        // Clean to quarantine
        CleanExecuteResult cleaned = maint.CleanFilesToQuarantine([oldTmp]);
        Assert.True(cleaned.IsSuccess);
        Assert.Equal(1, cleaned.QuarantinedCount);
        Assert.False(File.Exists(oldTmp));
        Assert.True(File.Exists(newTmp));

        // Health 7 areas, temperature null (never fake zero)
        PcHealthReport health = await maint.GetHealthReportAsync();
        Assert.True(health.IsSuccess);
        Assert.Equal(7, health.Areas.Count);
        HealthAreaReport tempArea = Assert.Single(health.Areas, a => a.AreaKey == "temperature");
        Assert.True(tempArea.RequiresAdmin);
        Assert.Null(tempArea.Metrics["celsius"]);
    }

    [Fact]
    public async Task EmailCalendar_DefaultsOff_NoCredentials_AndNullProviders()
    {
        string cfgPath = Path.Combine(_tempRoot, "integrations.json");
        var store = new EmailCalendarConfigStore(cfgPath);
        EmailCalendarSettings defaults = store.Load();
        Assert.False(defaults.EmailEnabled);
        Assert.False(defaults.CalendarEnabled);
        Assert.True(defaults.ReadOnlyMode);

        // Ensure no credential properties exist on EmailCalendarSettings
        string[] propNames = typeof(EmailCalendarSettings).GetProperties().Select(p => p.Name.ToLowerInvariant()).ToArray();
        Assert.DoesNotContain(propNames, p => p.Contains("password") || p.Contains("token") || p.Contains("secret") || p.Contains("address"));

        store.Save(defaults with { EmailEnabled = true });
        Assert.True(store.Load().EmailEnabled);

        var email = new NullEmailProvider();
        var cal = new NullCalendarProvider();
        Assert.False(email.IsConfigured);
        Assert.False(cal.IsConfigured);
        Assert.False((await email.ListRecentAsync()).IsAvailable);
        Assert.False((await cal.ListUpcomingAsync(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1))).IsAvailable);
    }

    [Fact]
    public void ToolsCatalog_AndDiscovery_RegisterAllNewHandsTools()
    {
        var ks = new KillSwitch();
        var cfgStore = new FileNavigationConfigStore(Path.Combine(_tempRoot, "fn.json"));
        var qStore = new FileQuarantineStore(ks, Path.Combine(_tempRoot, "q"));
        var fileOps = new FileOperationsService(cfgStore, qStore, ks);
        var web = new WebService(new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))), ks);
        var vision = new ScreenVisionService(new StubUiBackend(), ks);
        var maint = new MaintenanceService(new StubMaintenanceProbe(_tempRoot), cfgStore, qStore, ks);

        ToolRegistry reg = ToolsCatalog.CreateDefaultRegistry(
            fileOperationsService: fileOps,
            webService: web,
            screenVisionService: vision,
            maintenanceService: maint);

        string[] expected =
        [
            "read_file", "write_file", "rename_file", "move_file", "copy_file",
            "delete_file", "list_quarantine", "restore_quarantined_file", "purge_quarantined_file",
            "web_search", "web_fetch", "open_url",
            "capture_screen",
            "analyze_disk_usage", "pc_health_check", "scan_cleanable_files", "clean_files_to_quarantine"
        ];

        foreach (string name in expected)
        {
            Assert.True(reg.TryGetTool(name, out IAgentTool? tool), $"Missing tool: {name}");
            Assert.NotEqual(ChatToolCategory.None, ChatIntentRouter.GetToolCategory(name));
            Assert.NotNull(tool);
        }

        Assert.Equal(ToolRiskLevel.DestructiveOrAdmin, reg.TryGetTool("purge_quarantined_file", out var purge) ? purge!.Definition.RiskLevel : default);
        Assert.Equal(ToolRiskLevel.DestructiveOrAdmin, reg.TryGetTool("capture_screen", out var cap) ? cap!.Definition.RiskLevel : default);
        Assert.Equal(ToolRiskLevel.ReversibleWrite, reg.TryGetTool("delete_file", out var del) ? del!.Definition.RiskLevel : default);

        Assert.True(AgentToolDiscovery.TryParseCategory("web", out ChatToolCategory webCat, out _));
        Assert.Equal(ChatToolCategory.Web, webCat);
        Assert.True(AgentToolDiscovery.TryParseCategory("manutenzione", out ChatToolCategory mCat, out _));
        Assert.Equal(ChatToolCategory.Maintenance, mCat);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class StubBrowserLauncher(Action<string> onOpen) : IBrowserLauncher
    {
        public void OpenUrl(string validatedHttpUrl) => onOpen(validatedHttpUrl);
    }

    private sealed class StubUiBackend : IUiAutomationBackend
    {
        public IReadOnlyList<UiWindowInfo> ListWindows(string? titleFilter, string? processFilter, int maxWindows) => [];
        public UiWindowInfo? GetWindowInfo(long windowHandle) => windowHandle == 42
            ? new UiWindowInfo(42, 9999, "Grail.App", "Grail", "Window", true, false, new UiBoundingBox(0, 0, 800, 600))
            : null;
        public UiBackendTreeSnapshot InspectWindowTree(long windowHandle, int maxDepth, int maxNodes) => new(null, [], false);
        public UiBackendActionResult ClickControl(long windowHandle, UiControlSelector selector) => new(true, UiAutomationOutcome.Succeeded, "Button", "OK");
        public UiBackendActionResult SetControlText(long windowHandle, UiControlSelector selector, string text) => new(true, UiAutomationOutcome.Succeeded, "Edit", "OK");
        public UiBackendScreenshotData CaptureScreenshot(long? windowHandle, int maxWidth, int maxHeight) =>
            new(true, UiAutomationOutcome.Succeeded, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A], 640, 360, "test", "OK");
        public UiBackendActionResult ExecuteFallbackAction(long windowHandle, UiFallbackActionKind action, int? x, int? y, string? text) =>
            new(true, UiAutomationOutcome.Succeeded, null, "OK");
    }

    private sealed class StubMaintenanceProbe(string tempDir) : IMaintenanceProbe
    {
        public string GetUserTempDirectory() => tempDir;

        public Task<IReadOnlyList<HealthAreaReport>> CollectSevenAreasAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HealthAreaReport>>(
            [
                new("resources", "Risorse", "ok", "OK", false, null, new Dictionary<string, object?> { ["cpu_cores"] = 8 }),
                new("disk", "Dischi", "ok", "OK", false, null, new Dictionary<string, object?>()),
                new("security", "Sicurezza", "ok", "OK", false, null, new Dictionary<string, object?>()),
                new("processes", "Processi", "ok", "OK", false, null, new Dictionary<string, object?>()),
                new("startup", "Avvio", "ok", "OK", false, null, new Dictionary<string, object?>()),
                new("power", "Energia", "ok", "OK", false, null, new Dictionary<string, object?>()),
                new("temperature", "Temperatura", "admin_required", "Non leggibile", true, "Richiede admin", new Dictionary<string, object?> { ["available"] = false, ["celsius"] = null })
            ]);
    }
}

