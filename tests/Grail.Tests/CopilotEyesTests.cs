using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Grail.Core.Brain;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Core.UiAutomation;
using Grail.Core.Vision;
using Grail.Tools;
using Grail.Tools.Security;
using Xunit.Abstractions;

namespace Grail.Tests;

public sealed class CopilotEyesTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _tempDir;
    private readonly string _configPath;
    private readonly string _dbPath;

    public CopilotEyesTests(ITestOutputHelper output)
    {
        _output = output;
        _tempDir = Path.Combine(Path.GetTempPath(), $"grail-copilot-eyes-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _configPath = Path.Combine(_tempDir, "copilot-eyes.json");
        _dbPath = Path.Combine(_tempDir, "eyes.db");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CopilotEyes_AlwaysOn_SaveScreenshotsForcedFalse_AndConfigRoundTrip()
    {
        var store = new CopilotEyesConfigStore(_configPath);
        var probe = new FakeScreenProbe();
        using var ks = new KillSwitch();

        await using var eyes = new CopilotEyesCoordinator(store, probe, ks, currentProcessId: 9999);
        CopilotEyesSnapshot snap = eyes.InitializeIfEnabled();

        // Task 61: occhi sempre attivi e impliciti con Grail aperto.
        Assert.True(eyes.Settings.Enabled);
        Assert.False(eyes.Settings.SaveScreenshotsToDisk);
        Assert.Equal(CopilotEyesState.Watching, snap.State);
        Assert.True(snap.ShowAlwaysVisibleBadge);
        Assert.Equal("Sta guardando lo schermo", snap.BadgeText);

        CopilotEyesSettings saved = store.Save(new CopilotEyesSettings(
            Enabled: true,
            ActiveIntervalMs: 100,       // below min -> clamped to 1000
            IdleIntervalMs: 999_999,     // above max -> clamped to 60000
            IdleAfterSeconds: 1,         // clamped to 5
            CpuCapPercent: 99.0,         // clamped to 10.0
            PauseWhenGrailForeground: true,
            SaveScreenshotsToDisk: true, // must be forced false
            MaxPrimaryControls: 200,     // clamped to 40
            IncludeContextInAgentLoop: true));

        Assert.True(saved.Enabled);
        Assert.Equal(CopilotEyesSettings.MinActiveIntervalMs, saved.ActiveIntervalMs);
        Assert.Equal(CopilotEyesSettings.MaxIdleIntervalMs, saved.IdleIntervalMs);
        Assert.Equal(CopilotEyesSettings.MinIdleAfterSeconds, saved.IdleAfterSeconds);
        Assert.Equal(CopilotEyesSettings.MaxCpuCapPercent, saved.CpuCapPercent);
        Assert.False(saved.SaveScreenshotsToDisk);
        Assert.Equal(CopilotEyesSettings.MaxPrimaryControlsLimit, saved.MaxPrimaryControls);
        Assert.Equal(saved, store.Load());
    }

    [Fact]
    public async Task CopilotEyes_SensitiveFields_AutoPausePrivacy_BlockScreenshotAndText_AndAutoResume()
    {
        var store = new CopilotEyesConfigStore(_configPath);
        var db = new SqliteChatStore(_dbPath);
        var probe = new FakeScreenProbe();
        using var ks = new KillSwitch();
        var uiBackend = new FakeUiBackend();
        var snapshots = new List<CopilotEyesSnapshot>();

        CopilotEyesCoordinator? eyes = null;
        var vision = new ScreenVisionService(
            uiBackend,
            ks,
            brainSettingsProvider: () => BrainSettings.Default with { ActiveProviderMode = AiProviderMode.Gemini },
            visionAnalyzer: (_, _, _) => Task.FromResult<string?>("Dovrebbe essere bloccato."),
            currentProcessId: 9999,
            sensitiveScreenChecker: () => eyes?.CheckCurrentSensitivity() ?? SensitiveScreenDetection.None);

        eyes = new CopilotEyesCoordinator(
            store,
            probe,
            ks,
            screenVisionService: vision,
            auditSink: db,
            currentProcessId: 9999);
        eyes.StateChanged += (_, s) => snapshots.Add(s);

        try
        {
            eyes.SetEnabled(true);

            // 1) Normal browser window -> Watching + "Sta guardando lo schermo"
            probe.NextSample = NormalSample(windowHandle: 101, processName: "msedge", title: "Documentazione .NET");
            CopilotEyesSnapshot watching = await eyes.SampleOnceAsync();
            Assert.Equal(CopilotEyesState.Watching, watching.State);
            Assert.True(watching.ShowAlwaysVisibleBadge);
            Assert.Equal("Sta guardando lo schermo", watching.BadgeText);
            Assert.NotNull(eyes.BuildAgentLoopContextBlock());

            // 2) Password field focused -> PausedPrivacy + "Pausa privacy" + context wiped + vision blocked
            probe.NextSample = new RawForegroundScreenSample(
                WindowHandle: 102,
                ProcessId: 2002,
                ProcessName: "msedge",
                RawTitle: "Account personale",
                WindowClassName: "Chrome_WidgetWin_1",
                IsMinimized: false,
                Controls: [new UiControlNode("pwd", "Password", "Edit", "Edit", true, false, true, ["Value"], "[PASSWORD_REDACTED]", 1, 0)],
                FocusedControl: new RawFocusedControlProbe("pwd", "Password", "Edit", "Edit", IsPassword: true, null, null),
                IdleTimeMs: 100,
                VisibleTextOnDemand: "Testo segreto non leggibile");

            CopilotEyesSnapshot pausedPwd = await eyes.SampleOnceAsync();
            Assert.Equal(CopilotEyesState.PausedPrivacy, pausedPwd.State);
            Assert.Equal(SensitiveReasonKind.PasswordField, pausedPwd.PrivacyReason);
            Assert.Equal("Pausa privacy", pausedPwd.BadgeText);
            Assert.Null(pausedPwd.RedactedWindowTitle);
            Assert.Equal(0, pausedPwd.PrimaryControlsCount);
            Assert.Contains("IN PAUSA PRIVACY", eyes.BuildAgentLoopContextBlock()!, StringComparison.Ordinal);

            // On-demand read AND ScreenVisionService capture both blocked!
            CopilotOnDemandContextResult blockedOnDemand = await eyes.ReadScreenContextOnDemandAsync(true, true, "Cosa vedi?");
            Assert.False(blockedOnDemand.IsSuccess);
            Assert.Equal(CopilotEyesState.PausedPrivacy, blockedOnDemand.State);
            Assert.Null(blockedOnDemand.Context);
            Assert.False(blockedOnDemand.UsedVision);
            Assert.False(blockedOnDemand.SavedToDisk);

            ScreenCaptureResult blockedShot = await vision.CaptureAsync(windowHandle: 102, sendToModel: true);
            Assert.False(blockedShot.IsSuccess);
            Assert.Equal(ScreenVisionOutcome.BlockedSensitiveScreen, blockedShot.Outcome);
            Assert.Equal(0, uiBackend.CaptureCalls);

            // 3) Masked control (••••) -> PausedPrivacy
            probe.NextSample = new RawForegroundScreenSample(
                103, 2003, "app", "Impostazioni", "Win", false, [],
                new RawFocusedControlProbe("pin", "Codice", "Edit", "Edit", false, null, "••••••"),
                100);
            Assert.Equal(CopilotEyesState.PausedPrivacy, (await eyes.SampleOnceAsync()).State);

            // 4) Payment card / CVV -> PausedPrivacy
            probe.NextSample = new RawForegroundScreenSample(
                104, 2004, "msedge", "Negozio Online", "Chrome_WidgetWin_1", false,
                [new UiControlNode("cc", "Numero carta di credito", "Edit", "Edit", true, false, false, ["Value"], null, 1, 0)],
                null, 100);
            CopilotEyesSnapshot cardPause = await eyes.SampleOnceAsync();
            Assert.Equal(CopilotEyesState.PausedPrivacy, cardPause.State);
            Assert.Equal(SensitiveReasonKind.PaymentCardField, cardPause.PrivacyReason);

            // 5) OTP / verification code -> PausedPrivacy
            probe.NextSample = new RawForegroundScreenSample(
                105, 2005, "msedge", "Verifica codice OTP", "Chrome_WidgetWin_1", false, [], null, 100);
            CopilotEyesSnapshot otpPause = await eyes.SampleOnceAsync();
            Assert.Equal(CopilotEyesState.PausedPrivacy, otpPause.State);
            Assert.Equal(SensitiveReasonKind.OtpOrSecretCodeField, otpPause.PrivacyReason);

            // 6) Password manager process (KeePassXC) -> PausedPrivacy
            probe.NextSample = new RawForegroundScreenSample(
                106, 2006, "KeePassXC", "Database personale", "Qt5QWindow", false, [], null, 100);
            CopilotEyesSnapshot procPause = await eyes.SampleOnceAsync();
            Assert.Equal(CopilotEyesState.PausedPrivacy, procPause.State);
            Assert.Equal(SensitiveReasonKind.SensitiveProcess, procPause.PrivacyReason);

            // 7) Return to normal app -> automatic resume to Watching!
            probe.NextSample = NormalSample(windowHandle: 107, processName: "notepad", title: "Appunti riunione");
            CopilotEyesSnapshot resumed = await eyes.SampleOnceAsync();
            Assert.Equal(CopilotEyesState.Watching, resumed.State);
            Assert.Equal(SensitiveReasonKind.None, resumed.PrivacyReason);
            Assert.Equal("Sta guardando lo schermo", resumed.BadgeText);
            Assert.Equal("notepad", resumed.ActiveProcessName);

            IReadOnlyList<CopilotEyesAuditEntry> audits = db.GetRecentCopilotEyesAuditEntries(20);
            Assert.Contains(audits, a => a.EventKind == "privacy_pause");
            Assert.Contains(audits, a => a.EventKind == "privacy_resume");
            Assert.Contains(snapshots, s => s.State == CopilotEyesState.PausedPrivacy);
            Assert.Contains(snapshots, s => s.State == CopilotEyesState.Watching);
        }
        finally
        {
            await eyes.DisposeAsync();
        }
    }

    [Fact]
    public async Task CopilotEyes_RedactsSecretsInTitle_NoVisibleTextInBackground_MetadataOnlyAudit()
    {
        var store = new CopilotEyesConfigStore(_configPath);
        var db = new SqliteChatStore(_dbPath);
        var probe = new FakeScreenProbe();
        using var ks = new KillSwitch();

        string localKey = "AIzaSyTestSecretKey1234567890abcdef";
        await using var eyes = new CopilotEyesCoordinator(
            store,
            probe,
            ks,
            auditSink: db,
            extraSecretsProvider: () => [localKey],
            currentProcessId: 9999);

        eyes.SetEnabled(true);
        probe.NextSample = new RawForegroundScreenSample(
            WindowHandle: 201,
            ProcessId: 3001,
            ProcessName: "Code",
            RawTitle: $"readme.md?token=mySecretToken999&key={localKey} — Visual Studio Code",
            WindowClassName: "Chrome_WidgetWin_1",
            IsMinimized: false,
            Controls:
            [
                new UiControlNode("btnSave", "Salva file", "Button", "Button", true, false, false, ["Invoke"], "contenuto privato non richiesto", 1, 0),
                new UiControlNode("hidden", "Nascosto", "Button", "Button", true, IsOffscreen: true, false, ["Invoke"], null, 1, 1),
                new UiControlNode("secretField", "API Key utente", "Edit", "Edit", true, false, false, ["Value"], "supersecret", 1, 2)
            ],
            FocusedControl: null,
            IdleTimeMs: 100,
            VisibleTextOnDemand: "TESTO_PAGINA_NON_RICHIESTO");

        CopilotEyesSnapshot snap = await eyes.SampleOnceAsync();
        Assert.Equal(CopilotEyesState.Watching, snap.State);
        Assert.NotNull(snap.RedactedWindowTitle);
        Assert.DoesNotContain(localKey, snap.RedactedWindowTitle, StringComparison.Ordinal);
        Assert.DoesNotContain("mySecretToken999", snap.RedactedWindowTitle, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Placeholder, snap.RedactedWindowTitle, StringComparison.Ordinal);
        Assert.Equal(1, snap.PrimaryControlsCount); // only "Salva file" (hidden & secretField excluded)

        // Background monitoring MUST NEVER request visible text
        Assert.False(probe.LastIncludeVisibleText);
        string? agentBlock = eyes.BuildAgentLoopContextBlock();
        Assert.NotNull(agentBlock);
        Assert.DoesNotContain("TESTO_PAGINA_NON_RICHIESTO", agentBlock, StringComparison.Ordinal);
        Assert.DoesNotContain("contenuto privato", agentBlock, StringComparison.Ordinal);

        // SQLite audit stores strictly metadata (never titles, control labels, or secrets)
        IReadOnlyList<CopilotEyesAuditEntry> audits = db.GetRecentCopilotEyesAuditEntries(10);
        Assert.NotEmpty(audits);
        foreach (CopilotEyesAuditEntry entry in audits)
        {
            Assert.DoesNotContain(localKey, entry.ReasonCode, StringComparison.Ordinal);
            Assert.DoesNotContain("readme.md", entry.ReasonCode, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task CopilotEyes_KillSwitch_StopsImmediately_HidesBadge_AndBlocksRestart()
    {
        var store = new CopilotEyesConfigStore(_configPath);
        var db = new SqliteChatStore(_dbPath);
        var probe = new FakeScreenProbe();
        using var ks = new KillSwitch();

        await using var eyes = new CopilotEyesCoordinator(store, probe, ks, auditSink: db, currentProcessId: 9999);
        eyes.SetEnabled(true);
        probe.NextSample = NormalSample(301, "notepad", "Note di lavoro");
        await eyes.SampleOnceAsync();
        Assert.Equal(CopilotEyesState.Watching, eyes.State);

        ks.Engage();
        Assert.Equal(CopilotEyesState.BlockedByKillSwitch, eyes.State);
        Assert.False(eyes.CurrentSnapshot.ShowAlwaysVisibleBadge);
        Assert.Equal("Occhi bloccati", eyes.CurrentSnapshot.BadgeText);
        Assert.Null(eyes.BuildAgentLoopContextBlock());

        // Attempting to enable or read on demand while kill switch is engaged remains blocked.
        CopilotEyesSnapshot blockedEnable = eyes.SetEnabled(true);
        Assert.Equal(CopilotEyesState.BlockedByKillSwitch, blockedEnable.State);
        CopilotOnDemandContextResult blockedRead = await eyes.ReadScreenContextOnDemandAsync(true, false);
        Assert.False(blockedRead.IsSuccess);
        Assert.Equal(CopilotEyesState.BlockedByKillSwitch, blockedRead.State);

        IReadOnlyList<CopilotEyesAuditEntry> audits = db.GetRecentCopilotEyesAuditEntries(10);
        Assert.Contains(audits, a => a.EventKind == "kill_switch_stop" && a.StateAfter == "BlockedByKillSwitch");
    }

    [Fact]
    public async Task CopilotEyes_NaturalCommands_AndAgentLoopContext_WithPrivacyGuardAndPolicy()
    {
        Assert.Equal(ScreenCommandKind.DescribeCurrentView, ScreenContextCommandDetector.Detect("Cosa sto guardando?").Kind);
        Assert.Equal(ScreenCommandKind.SummarizePage, ScreenContextCommandDetector.Detect("Riassumi questa pagina").Kind);
        ScreenCommandMatch where = ScreenContextCommandDetector.Detect("Dove clicco per esportare il file?");
        Assert.Equal(ScreenCommandKind.WhereToClick, where.Kind);
        Assert.Equal("esportare il file", where.TargetQuery);
        Assert.Equal(ScreenCommandKind.None, ScreenContextCommandDetector.Detect("Quanto fa 2 + 2?").Kind);

        var promptsSent = new List<string>();
        using var http = new HttpClient(new StubHandler(async (req, ct) =>
        {
            string body = await req.Content!.ReadAsStringAsync(ct);
            promptsSent.Add(body);
            string json = JsonSerializer.Serialize(new
            {
                id = $"int-{promptsSent.Count}",
                outputs = new[] { new { type = "text", text = "Risposta basata sul contesto reale." } }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }));

        var db = new SqliteChatStore(_dbPath);
        var keyStore = new GeminiApiKeyStore(new StubProtector(), Path.Combine(_tempDir, "key.bin"), _ => null);
        keyStore.SaveToDpapi("AIzaSyFakeKeyForTests1234567890abcd");
        var geminiClient = new GeminiClient(http);
        var ks = new KillSwitch();
        var policy = new PolicyEngine(ks);
        var eyesStore = new CopilotEyesConfigStore(_configPath);
        var probe = new FakeScreenProbe();
        await using var eyes = new CopilotEyesCoordinator(eyesStore, probe, ks, auditSink: db, currentProcessId: 9999);

        ToolRegistry registry = ToolsCatalog.CreateDefaultRegistry(copilotEyesCoordinator: eyes);
        var chat = new ChatService(keyStore, geminiClient, db, registry, policyEngine: policy, copilotEyesCoordinator: eyes);
        ChatConversation conv = chat.EnsureActiveConversation();

        // 1) Opt-in OFF -> polite prompt without calling LLM
        ChatTurnResult offReply = await chat.SendMessageAsync(conv.Id, "Cosa sto guardando?");
        Assert.True(offReply.ApiResult.IsSuccess);
        Assert.Empty(promptsSent);
        Assert.Contains("spenti di default", offReply.AssistantMessage!.Content, StringComparison.OrdinalIgnoreCase);

        // 2) Enable and test "dove clicco per..." + "riassumi questa pagina"
        eyes.SetEnabled(true);
        probe.NextSample = new RawForegroundScreenSample(
            WindowHandle: 401,
            ProcessId: 4001,
            ProcessName: "msedge",
            RawTitle: "Report mensile — Browser",
            WindowClassName: "Chrome_WidgetWin_1",
            IsMinimized: false,
            Controls:
            [
                new UiControlNode("btnExport", "Esporta PDF", "Button", "Button", true, false, false, ["Invoke"], null, 1, 0),
                new UiControlNode("btnClose", "Chiudi", "Button", "Button", true, false, false, ["Invoke"], null, 1, 1)
            ],
            FocusedControl: null,
            IdleTimeMs: 50,
            VisibleTextOnDemand: "Vendite Q4 aumentate del 12%.");

        ChatTurnResult whereReply = await chat.SendMessageAsync(conv.Id, "Dove clicco per esportare?");
        Assert.True(whereReply.ApiResult.IsSuccess);
        Assert.Single(promptsSent);
        Assert.Contains("Esporta PDF", promptsSent[0], StringComparison.Ordinal);
        Assert.Contains("msedge", promptsSent[0], StringComparison.Ordinal);

        ChatTurnResult sumReply = await chat.SendMessageAsync(conv.Id, "Riassumi questa pagina");
        Assert.True(sumReply.ApiResult.IsSuccess);
        Assert.Equal(2, promptsSent.Count);
        Assert.Contains("Vendite Q4 aumentate del 12%.", promptsSent[1], StringComparison.Ordinal);

        // 3) Privacy pause -> zero HTTP call on natural screen command
        probe.NextSample = new RawForegroundScreenSample(
            402, 4002, "msedge", "Accesso banca", "Chrome_WidgetWin_1", false,
            [new UiControlNode("pwd", "Password", "Edit", "Edit", true, false, true, ["Value"], null, 1, 0)],
            new RawFocusedControlProbe("pwd", "Password", "Edit", "Edit", true, null, null),
            50, "CODICE_SEGRETO_NON_INVIARE");

        ChatTurnResult privReply = await chat.SendMessageAsync(conv.Id, "Riassumi questa pagina");
        Assert.True(privReply.ApiResult.IsSuccess);
        Assert.Equal(2, promptsSent.Count); // zero new LLM calls
        Assert.Contains("Pausa privacy", privReply.AssistantMessage!.Content, StringComparison.OrdinalIgnoreCase);

        // 4) Policy + typed tool get_screen_context
        probe.NextSample = NormalSample(403, "notepad", "Appunti");
        await eyes.SampleOnceAsync();
        Assert.True(registry.TryGetTool("get_screen_context", out IAgentTool? tool));
        Assert.Equal(ToolRiskLevel.ReadOnly, tool!.Definition.RiskLevel);
        using var argsDoc = JsonDocument.Parse("""{"include_visible_text":false}""");
        ToolExecutionResult exec = await tool.ExecuteAsync(argsDoc.RootElement);
        Assert.True(exec.IsSuccess);
        Assert.Contains("\"saved_to_disk\":false", exec.Output, StringComparison.Ordinal);
        Assert.Contains("\"app\":\"notepad\"", exec.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopilotEyes_AdaptiveResources_SelfWindowPause_IdleBackoff_CpuCap_AndMeasuredOverhead()
    {
        var store = new CopilotEyesConfigStore(_configPath);
        var probe = new FakeScreenProbe();
        using var ks = new KillSwitch();
        double simulatedCpu = 0.2;

        await using var eyes = new CopilotEyesCoordinator(
            store,
            probe,
            ks,
            currentProcessId: 9999,
            cpuReadingOverride: () => simulatedCpu);
        eyes.UpdateSettings(new CopilotEyesSettings(
            Enabled: true,
            ActiveIntervalMs: 2000,
            IdleIntervalMs: 8000,
            IdleAfterSeconds: 10,
            CpuCapPercent: 3.0,
            PauseWhenGrailForeground: true));

        // 1) Self-window foreground -> PausedSelfWindow + idle interval
        probe.NextSample = NormalSample(501, "msedge", "Pagina lavoro");
        await eyes.SampleOnceAsync();
        probe.NextSample = new RawForegroundScreenSample(502, ProcessId: 9999, "Grail.App", "Grail", "Window", false, [], null, 100);
        CopilotEyesSnapshot selfSnap = await eyes.SampleOnceAsync();
        Assert.Equal(CopilotEyesState.PausedSelfWindow, selfSnap.State);
        Assert.Equal(8000, selfSnap.CurrentIntervalMs);

        // 2) Static screen / idle backoff -> PausedIdle + 8000 ms
        probe.NextSample = NormalSample(503, "notepad", "Statico", idleMs: 15_000);
        CopilotEyesSnapshot idleSnap = await eyes.SampleOnceAsync();
        Assert.Equal(CopilotEyesState.PausedIdle, idleSnap.State);
        Assert.Equal(8000, idleSnap.CurrentIntervalMs);

        // 3) CPU cap exceeded -> PausedCpuCap + throttled interval, skips probe
        int callsBeforeCap = probe.CallCount;
        simulatedCpu = 5.4;
        CopilotEyesSnapshot cpuCapSnap = await eyes.SampleOnceAsync();
        Assert.Equal(CopilotEyesState.PausedCpuCap, cpuCapSnap.State);
        Assert.Equal(callsBeforeCap, probe.CallCount);
        Assert.True(cpuCapSnap.CurrentIntervalMs >= 16_000);

        // 4) Real measured CPU/latency benchmark without override (200 ticks simulating 200 * 2s = 400s window)
        var benchProbe = new FakeScreenProbe
        {
            NextSample = NormalSample(600, "msedge", "Docs?token=abc123456 — Edge", idleMs: 100, controlCount: 15)
        };
        await using var realCpuEyes = new CopilotEyesCoordinator(store, benchProbe, ks, currentProcessId: 9999);
        realCpuEyes.SetEnabled(true);
        await realCpuEyes.SampleOnceAsync(); // warmup JIT

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 200; i++)
        {
            benchProbe.NextSample = NormalSample(600 + i, "msedge", $"Scheda {i} — Docs", idleMs: 100, controlCount: 15);
            await realCpuEyes.SampleOnceAsync();
        }
        sw.Stop();

        double totalMs = sw.Elapsed.TotalMilliseconds;
        double avgTickMs = totalMs / 200.0;
        double simulatedWindowMs = 200.0 * 2000.0;
        double realCpuPct = (totalMs / simulatedWindowMs) * 100.0;
        _output.WriteLine(string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            "CopilotEyes benchmark: 200 ticks in {0:0.000} ms ({1:0.0000} ms/tick), CPU equivalente @2s={2:0.0000}%",
            totalMs,
            avgTickMs,
            realCpuPct));
        Assert.True(realCpuPct < 3.0, $"Expected real CPU % < 3.0%, actual {realCpuPct:0.4}%");
    }

    [Fact]
    public void CopilotEyes_XamlViews_ContainBadgeAndControls_AndNoForbiddenJargon()
    {
        string repoRoot = FindRepoRoot();
        string appDir = Path.Combine(repoRoot, "src", "Grail.App");
        string[] xamlFiles =
        [
            Path.Combine(appDir, "MainWindow.xaml"),
            Path.Combine(appDir, "Views", "TopStatusBarControl.xaml"),
            Path.Combine(appDir, "Views", "FloatingWidgetWindow.xaml"),
            Path.Combine(appDir, "Views", "GuidedSettingsSectionView.xaml"),
            Path.Combine(appDir, "Views", "CopilotEyesControl.xaml")
        ];

        var forbiddenJargon = new Regex(@"\b(DPAPI|opt-in|envelope|fail-closed|HKCU|PBKDF2|AES-256-GCM)\b", RegexOptions.IgnoreCase);
        foreach (string file in xamlFiles)
        {
            Assert.True(File.Exists(file), $"Missing XAML file: {file}");
            string content = File.ReadAllText(file);
            Assert.DoesNotMatch(forbiddenJargon, content);
        }

        string topBar = File.ReadAllText(Path.Combine(appDir, "Views", "TopStatusBarControl.xaml"));
        Assert.Contains("Sta guardando lo schermo", topBar, StringComparison.Ordinal);

        string eyesView = File.ReadAllText(Path.Combine(appDir, "Views", "CopilotEyesControl.xaml"));
        Assert.Contains("Pausa privacy", eyesView, StringComparison.Ordinal);
        Assert.DoesNotContain("controls:SquashToggleSwitch", eyesView, StringComparison.Ordinal);

        string widget = File.ReadAllText(Path.Combine(appDir, "Views", "FloatingWidgetWindow.xaml"));
        Assert.Contains("OrbEyesBadge", widget, StringComparison.Ordinal);
    }

    private static RawForegroundScreenSample NormalSample(
        long windowHandle,
        string processName,
        string title,
        long idleMs = 100,
        int controlCount = 3)
    {
        var controls = new List<UiControlNode>(controlCount);
        for (int i = 0; i < controlCount; i++)
        {
            controls.Add(new UiControlNode($"btn{i}", $"Azione {i}", "Button", "Button", true, false, false, ["Invoke"], null, 1, i));
        }

        return new RawForegroundScreenSample(
            WindowHandle: windowHandle,
            ProcessId: 2001,
            ProcessName: processName,
            RawTitle: title,
            WindowClassName: "WindowClass",
            IsMinimized: false,
            Controls: controls,
            FocusedControl: null,
            IdleTimeMs: idleMs);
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

    private sealed class FakeScreenProbe : ICopilotScreenProbe
    {
        public int CallCount { get; private set; }
        public bool LastIncludeVisibleText { get; private set; }
        public RawForegroundScreenSample? NextSample { get; set; }

        public RawForegroundScreenSample? ProbeForeground(
            int maxControls,
            bool includeVisibleText,
            long? fallbackWindowHandle = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastIncludeVisibleText = includeVisibleText;
            return NextSample;
        }
    }

    private sealed class FakeUiBackend : IUiAutomationBackend
    {
        public int CaptureCalls { get; private set; }
        public IReadOnlyList<UiWindowInfo> ListWindows(string? titleFilter, string? processFilter, int maxWindows) => [];
        public UiWindowInfo? GetWindowInfo(long windowHandle) =>
            new(windowHandle, 2002, "msedge", "Window", "Chrome", true, false, new UiBoundingBox(0, 0, 800, 600));
        public UiBackendTreeSnapshot InspectWindowTree(long windowHandle, int maxDepth, int maxNodes) => new(null, [], false);
        public UiBackendActionResult ClickControl(long windowHandle, UiControlSelector selector) => new(true, UiAutomationOutcome.Succeeded, "Button", "OK");
        public UiBackendActionResult SetControlText(long windowHandle, UiControlSelector selector, string text) => new(true, UiAutomationOutcome.Succeeded, "Edit", "OK");
        public UiBackendScreenshotData CaptureScreenshot(long? windowHandle, int maxWidth, int maxHeight)
        {
            CaptureCalls++;
            return new(true, UiAutomationOutcome.Succeeded, [0x89, 0x50, 0x4E, 0x47], 640, 360, "msedge", "OK");
        }
        public UiBackendActionResult ExecuteFallbackAction(long windowHandle, UiFallbackActionKind action, int? x, int? y, string? text) =>
            new(true, UiAutomationOutcome.Succeeded, null, "OK");
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class StubProtector : IByteProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.ToArray();
    }
}
