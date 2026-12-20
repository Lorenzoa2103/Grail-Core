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

namespace Grail.Tests;

public sealed class CopilotEyesTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configPath;
    private readonly string _dbPath;

    public CopilotEyesTests()
    {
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
    public async Task CopilotEyes_ReadyOnDemand_NoContinuousScan_AndConfigRoundTrip()
    {
        var store = new CopilotEyesConfigStore(_configPath);
        var probe = new FakeScreenProbe();
        using var ks = new KillSwitch();

        await using var eyes = new CopilotEyesCoordinator(store, probe, ks, currentProcessId: 9999);
        CopilotEyesSnapshot snap = eyes.InitializeIfEnabled();

        // Task 76: pronti su richiesta, nessuna scansione continua né tetto CPU.
        Assert.True(eyes.Settings.Enabled);
        Assert.Equal(CopilotEyesState.Ready, snap.State);
        Assert.True(snap.IsReadyOnDemand);
        Assert.False(snap.ShowBadge);
        Assert.Equal("Occhi pronti su richiesta", snap.BadgeText);
        Assert.Equal(0, probe.CallCount);

        eyes.SetEnabled(true);
        eyes.UpdateSettings(eyes.Settings);
        Assert.Equal(0, probe.CallCount);
        Assert.Contains("solo su richiesta", eyes.BuildAgentLoopContextBlock()!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, probe.CallCount);

        probe.NextSample = NormalSample(windowHandle: 99, processName: "Code", title: "calculator.py");
        CopilotOnDemandContextResult read = await eyes.ReadScreenContextOnDemandAsync(includeVisibleText: false);
        Assert.True(read.IsSuccess);
        Assert.Equal(CopilotEyesState.Ready, read.State);
        Assert.Equal(1, probe.CallCount);

        CopilotEyesSettings saved = store.Save(new CopilotEyesSettings(
            Enabled: true,
            PauseWhenGrailForeground: true,
            MaxPrimaryControls: 200)); // clamped to 40

        Assert.True(saved.Enabled);
        Assert.Equal(CopilotEyesSettings.MaxPrimaryControlsLimit, saved.MaxPrimaryControls);
        Assert.Equal(saved, store.Load());
    }

    [Fact]
    public async Task CopilotEyes_SensitiveFields_PrivacyPauseBlocksText_AndNextExplicitRequestRecovers()
    {
        var store = new CopilotEyesConfigStore(_configPath);
        var db = new SqliteChatStore(_dbPath);
        var probe = new FakeScreenProbe();
        using var ks = new KillSwitch();
        var snapshots = new List<CopilotEyesSnapshot>();

        var eyes = new CopilotEyesCoordinator(
            store,
            probe,
            ks,
            auditSink: db,
            currentProcessId: 9999);
        eyes.StateChanged += (_, s) => snapshots.Add(s);

        try
        {
            eyes.SetEnabled(true);

            // 1) Lettura esplicita normale -> Ready (nessuna scansione continua)
            probe.NextSample = NormalSample(windowHandle: 101, processName: "msedge", title: "Documentazione .NET");
            CopilotEyesSnapshot watching = await eyes.SampleOnceAsync();
            Assert.Equal(CopilotEyesState.Ready, watching.State);
            Assert.False(watching.ShowBadge);
            Assert.Equal("Occhi pronti su richiesta", watching.BadgeText);
            string agentBlock = eyes.BuildAgentLoopContextBlock()!;
            Assert.Contains("get_screen_context", agentBlock, StringComparison.Ordinal);
            Assert.DoesNotContain("Documentazione .NET", agentBlock, StringComparison.Ordinal);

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
            Assert.DoesNotContain("Account personale", eyes.BuildAgentLoopContextBlock()!, StringComparison.Ordinal);

            // Lettura su richiesta bloccata in pausa privacy (nessuna immagine, Task 76).
            CopilotOnDemandContextResult blockedOnDemand = await eyes.ReadScreenContextOnDemandAsync(true);
            Assert.False(blockedOnDemand.IsSuccess);
            Assert.Equal(CopilotEyesState.PausedPrivacy, blockedOnDemand.State);
            Assert.Null(blockedOnDemand.Context);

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

            // 7) Nuova richiesta su app normale -> la pausa privacy non resta bloccata.
            probe.NextSample = NormalSample(windowHandle: 107, processName: "notepad", title: "Appunti riunione");
            CopilotOnDemandContextResult resumedRead = await eyes.ReadScreenContextOnDemandAsync(includeVisibleText: false);
            Assert.True(resumedRead.IsSuccess);
            CopilotEyesSnapshot resumed = eyes.CurrentSnapshot;
            Assert.Equal(CopilotEyesState.Ready, resumed.State);
            Assert.Equal(SensitiveReasonKind.None, resumed.PrivacyReason);
            Assert.Equal("Occhi pronti su richiesta", resumed.BadgeText);
            Assert.Equal("notepad", resumed.ActiveProcessName);

            IReadOnlyList<CopilotEyesAuditEntry> audits = db.GetRecentCopilotEyesAuditEntries(20);
            Assert.Contains(audits, a => a.EventKind == "privacy_pause");
            Assert.Contains(snapshots, s => s.State == CopilotEyesState.PausedPrivacy);
            Assert.Contains(snapshots, s => s.State == CopilotEyesState.Ready);
        }
        finally
        {
            await eyes.DisposeAsync();
        }
    }

    [Fact]
    public async Task CopilotEyes_RedactsSecretsInTitle_NoVisibleTextOnMetadataRead_MetadataOnlyAudit()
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
        Assert.Equal(CopilotEyesState.Ready, snap.State);
        Assert.NotNull(snap.RedactedWindowTitle);
        Assert.DoesNotContain(localKey, snap.RedactedWindowTitle, StringComparison.Ordinal);
        Assert.DoesNotContain("mySecretToken999", snap.RedactedWindowTitle, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Placeholder, snap.RedactedWindowTitle, StringComparison.Ordinal);
        Assert.Equal(1, snap.PrimaryControlsCount); // only "Salva file" (hidden & secretField excluded)

        // La lettura esplicita metadati non deve chiedere testo visibile e il blocco
        // agente non deve iniettare contesto schermo senza una nuova richiesta.
        Assert.False(probe.LastIncludeVisibleText);
        string? agentBlock = eyes.BuildAgentLoopContextBlock();
        Assert.NotNull(agentBlock);
        Assert.Contains("nessuna scansione continua", agentBlock, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TESTO_PAGINA_NON_RICHIESTO", agentBlock, StringComparison.Ordinal);
        Assert.DoesNotContain("contenuto privato", agentBlock, StringComparison.Ordinal);
        Assert.DoesNotContain("readme.md", agentBlock, StringComparison.Ordinal);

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
        Assert.Equal(CopilotEyesState.Ready, eyes.State);

        ks.Engage();
        Assert.Equal(CopilotEyesState.BlockedByKillSwitch, eyes.State);
        Assert.False(eyes.CurrentSnapshot.ShowBadge);
        Assert.Equal("Occhi bloccati", eyes.CurrentSnapshot.BadgeText);
        Assert.Null(eyes.BuildAgentLoopContextBlock());

        // Attempting to enable or read on demand while kill switch is engaged remains blocked.
        CopilotEyesSnapshot blockedEnable = eyes.SetEnabled(true);
        Assert.Equal(CopilotEyesState.BlockedByKillSwitch, blockedEnable.State);
        CopilotOnDemandContextResult blockedRead = await eyes.ReadScreenContextOnDemandAsync(true);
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

        // 1) Domanda esplicita senza finestra leggibile -> risposta onesta, zero LLM.
        ChatTurnResult offReply = await chat.SendMessageAsync(conv.Id, "Cosa sto guardando?");
        Assert.True(offReply.ApiResult.IsSuccess);
        Assert.Empty(promptsSent);
        Assert.Contains("pronti su richiesta", offReply.AssistantMessage!.Content, StringComparison.OrdinalIgnoreCase);

        // 2) "dove clicco per..." + "riassumi questa pagina": lettura solo dalla domanda.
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

        // 4) Policy + typed tool get_screen_context: nuova richiesta esplicita dopo
        // pausa privacy, senza lettura preliminare, deve riverificare e ripartire.
        probe.NextSample = NormalSample(403, "notepad", "Appunti");
        Assert.True(registry.TryGetTool("get_screen_context", out IAgentTool? tool));
        Assert.Equal(ToolRiskLevel.ReadOnly, tool!.Definition.RiskLevel);
        using var argsDoc = JsonDocument.Parse("""{"include_visible_text":false}""");
        ToolExecutionResult exec = await tool.ExecuteAsync(argsDoc.RootElement);
        Assert.True(exec.IsSuccess);
        Assert.Contains("\"source\":\"agent-desktop\"", exec.Output, StringComparison.Ordinal);
        Assert.Contains("\"state\":\"Ready\"", exec.Output, StringComparison.Ordinal);
        Assert.Contains("\"app\":\"notepad\"", exec.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopilotEyes_ExplicitSample_SelfWindowAndNoWindow_WithoutCpuCap()
    {
        var store = new CopilotEyesConfigStore(_configPath);
        var probe = new FakeScreenProbe();
        using var ks = new KillSwitch();

        await using var eyes = new CopilotEyesCoordinator(store, probe, ks, currentProcessId: 9999);
        eyes.InitializeIfEnabled();
        Assert.Equal(0, probe.CallCount);

        probe.NextSample = NormalSample(501, "msedge", "Pagina lavoro");
        CopilotEyesSnapshot ready = await eyes.SampleOnceAsync();
        Assert.Equal(CopilotEyesState.Ready, ready.State);
        Assert.Equal(1, probe.CallCount);

        probe.NextSample = new RawForegroundScreenSample(502, ProcessId: 9999, "Grail.App", "Grail", "Window", false, [], null, 100);
        CopilotEyesSnapshot selfSnap = await eyes.SampleOnceAsync();
        Assert.Equal(CopilotEyesState.PausedSelfWindow, selfSnap.State);

        probe.NextSample = null;
        CopilotEyesSnapshot idleSnap = await eyes.SampleOnceAsync();
        Assert.Equal(CopilotEyesState.PausedIdle, idleSnap.State);
        Assert.Equal(3, probe.CallCount); // solo le tre letture esplicite sopra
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
        Assert.Contains("Pausa privacy", topBar, StringComparison.Ordinal);
        Assert.DoesNotContain("Sta guardando lo schermo", topBar, StringComparison.Ordinal);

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
