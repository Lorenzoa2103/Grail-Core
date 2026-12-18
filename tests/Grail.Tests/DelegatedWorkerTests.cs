using System.Net;
using System.Text;
using System.Text.Json;
using Grail.Core.Agent;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.DelegatedWorker;
using Grail.Core.Policy;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Tools;

namespace Grail.Tests;

public sealed class DelegatedWorkerTests : IDisposable
{
    private readonly string _tempDir;

    public DelegatedWorkerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "grail-worker-tests-" + Guid.NewGuid().ToString("N")[..8]);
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
            // Ignore temp cleanup races.
        }
    }

    [Fact]
    public void Guards_ValidateN8nPathsAndZapierUrls_Strictly()
    {
        Assert.True(DelegatedWorkerGuards.TryValidateN8nWebhookPath("grail-salva-nota", out string p1, out _));
        Assert.Equal("grail-salva-nota", p1);
        Assert.True(DelegatedWorkerGuards.TryBuildN8nWebhookUri(5678, "team/notify_1", out Uri? n8nUri, out _));
        Assert.Equal("http://127.0.0.1:5678/webhook/team/notify_1", n8nUri!.AbsoluteUri);

        Assert.False(DelegatedWorkerGuards.TryValidateN8nWebhookPath("", out _, out _));
        Assert.False(DelegatedWorkerGuards.TryValidateN8nWebhookPath("../admin", out _, out _));
        Assert.False(DelegatedWorkerGuards.TryValidateN8nWebhookPath("hook?x=1", out _, out _));
        Assert.False(DelegatedWorkerGuards.TryValidateN8nWebhookPath("hook#frag", out _, out _));
        Assert.False(DelegatedWorkerGuards.TryBuildN8nWebhookUri(80, "ok", out _, out _));

        // Zapier: HTTPS-only, hooks.zapier.com/hooks/catch/... only
        Assert.True(DelegatedWorkerGuards.TryValidateZapierWebhookUrl("https://hooks.zapier.com/hooks/catch/123456/abcdefg/", out Uri? zapUri, out _));
        Assert.Equal("hooks.zapier.com", zapUri!.Host);

        Assert.False(DelegatedWorkerGuards.TryValidateZapierWebhookUrl("http://hooks.zapier.com/hooks/catch/123456/abcdefg/", out _, out _));
        Assert.False(DelegatedWorkerGuards.TryValidateZapierWebhookUrl("https://evil.example.com/hooks/catch/123/abc/", out _, out _));
        Assert.False(DelegatedWorkerGuards.TryValidateZapierWebhookUrl("https://127.0.0.1/hooks/catch/123/abc/", out _, out _));
        Assert.False(DelegatedWorkerGuards.TryValidateZapierWebhookUrl("https://user:pass@hooks.zapier.com/hooks/catch/123/abc/", out _, out _));
        Assert.False(DelegatedWorkerGuards.TryValidateZapierWebhookUrl("https://hooks.zapier.com/hooks/catch/", out _, out _));
        Assert.False(DelegatedWorkerGuards.TryValidateZapierWebhookUrl("https://hooks.zapier.com:8443/hooks/catch/123/abc/", out _, out _));
    }

    [Fact]
    public void SecretStore_EncryptsOnDisk_AndNeverWritesPlaintextToConfig()
    {
        string cfgPath = Path.Combine(_tempDir, "config.json");
        string secPath = Path.Combine(_tempDir, "secrets.dpapi");
        var protector = new FakeXorProtector();
        var configStore = new DelegatedWorkerConfigStore(cfgPath);
        var secretStore = new DelegatedWorkerSecretStore(protector, secPath);

        string secret1 = secretStore.GetOrCreateN8nWebhookSecret();
        Assert.False(string.IsNullOrWhiteSpace(secret1));
        Assert.Equal(secret1, secretStore.GetOrCreateN8nWebhookSecret());

        string encKey = secretStore.GetOrCreateN8nEncryptionKey();
        Assert.NotEqual(secret1, encKey);

        string zapierUrl = "https://hooks.zapier.com/hooks/catch/998877/superSecretToken99/";
        secretStore.SetZapierWebhookUrl("wf-zap", zapierUrl);
        Assert.Equal(zapierUrl, secretStore.GetZapierWebhookUrl("wf-zap"));

        string rawDiskSecrets = Encoding.UTF8.GetString(File.ReadAllBytes(secPath));
        Assert.DoesNotContain(secret1, rawDiskSecrets);
        Assert.DoesNotContain(encKey, rawDiskSecrets);
        Assert.DoesNotContain("superSecretToken99", rawDiskSecrets);

        configStore.Save(new DelegatedWorkerSettings(
            Enabled: true,
            ActiveEngine: DelegatedWorkerEngine.ZapierCloud,
            Workflows: [new DelegatedWorkflowDefinition("wf-zap", "Zap Test", "desc", DelegatedWorkerEngine.ZapierCloud, HasZapierWebhookUrl: true)]));

        string rawConfig = File.ReadAllText(cfgPath);
        Assert.DoesNotContain("superSecretToken99", rawConfig);
        Assert.DoesNotContain(secret1, rawConfig);

        string secret2 = secretStore.RotateN8nWebhookSecret();
        Assert.NotEqual(secret1, secret2);
    }

    [Fact]
    public async Task RunWorkflow_N8nLocal_SendsProtectedHeadersAndHmac_AndWritesMetadataOnlyAudit()
    {
        string dbPath = Path.Combine(_tempDir, "audit.db");
        var store = new SqliteChatStore(dbPath);
        var runtime = new FakeN8nRuntimeManager(installed: true, running: true);
        HttpRequestMessage? captured = null;
        string? capturedBody = null;

        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/healthz")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"status":"ok"}""", Encoding.UTF8, "application/json")
                };
            }

            captured = req;
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"echo":"risposta-segreta-test"}""", Encoding.UTF8, "application/json")
            };
        });

        await using DelegatedWorkerService svc = CreateService(runtime, handler, store, autoApprove: true);
        await svc.SetEnabledAsync(true);

        Assert.True(svc.TryAddOrUpdateWorkflow(
            "Salva nota", "Salva nota test", DelegatedWorkerEngine.N8nLocal,
            "grail-nota", null, ToolRiskLevel.ReversibleWrite, out _, out _));

        string expectedSecret = svc.GetOrCreateN8nWebhookSecret();

        using JsonDocument data = JsonDocument.Parse("""{"title":"Spesa privata XYZ","items":["pane"]}""");
        DelegatedWorkflowRunResult res = await svc.RunWorkflowAsync("Salva nota", data.RootElement, note: "nota-privata-123");

        Assert.True(res.IsSuccess);
        Assert.Equal(DelegatedWorkerOutcome.Succeeded, res.Outcome);
        Assert.Equal(200, res.HttpStatusCode);
        Assert.Contains("[DATI NON FIDATI DAL MOTORE ESTERNO]", res.UntrustedResponseText);

        Assert.NotNull(captured);
        Assert.Equal("http://127.0.0.1:5678/webhook/grail-nota", captured!.RequestUri!.AbsoluteUri);
        string sentSecret = captured.Headers.GetValues(DelegatedWorkerDefaults.WebhookSecretHeaderName).Single();
        string sentTs = captured.Headers.GetValues(DelegatedWorkerDefaults.WebhookTimestampHeaderName).Single();
        string sentSig = captured.Headers.GetValues(DelegatedWorkerDefaults.WebhookSignatureHeaderName).Single();

        Assert.Equal(expectedSecret, sentSecret);
        Assert.Equal(DelegatedWorkerGuards.ComputeHmacSha256Signature(expectedSecret, sentTs, capturedBody!), sentSig);

        // Verify metadata-only audit (no payload, no response body, no secret, no raw workflow name)
        IReadOnlyList<DelegatedWorkerAuditEntry> audits = store.GetRecentDelegatedWorkerAuditEntries(10);
        DelegatedWorkerAuditEntry runAudit = audits.First(a => a.Operation == "run_workflow");
        Assert.Equal("N8nLocal", runAudit.Engine);
        Assert.Equal("Succeeded", runAudit.Outcome);
        Assert.Equal(200, runAudit.HttpStatusCode);
        Assert.True(runAudit.PayloadBytes > 0);
        Assert.True(runAudit.ResponseBytes > 0);
        Assert.NotNull(runAudit.WorkflowIdHash);
        Assert.DoesNotContain("Spesa privata XYZ", runAudit.Summary);
        Assert.DoesNotContain("nota-privata-123", runAudit.Summary);
        Assert.DoesNotContain("risposta-segreta-test", runAudit.Summary);
        Assert.DoesNotContain(expectedSecret, runAudit.Summary);
    }

    [Fact]
    public async Task RunWorkflow_ZapierCloud_Works_AndBlocksKnownSecretsAndHonorsPolicyAndKillSwitch()
    {
        const string fakeApiKey = "AIzaSySuperSecretKeyForTesting123456";
        const string zapUrl = "https://hooks.zapier.com/hooks/catch/555111/tokXYZ987/";
        var runtime = new FakeN8nRuntimeManager(installed: false, running: false);
        var confirmCalls = 0;

        Uri? capturedUri = null;
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            capturedUri = req.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"status":"success","id":"req_1"}""", Encoding.UTF8, "application/json")
            });
        });

        var killSwitch = new KillSwitch();
        await using DelegatedWorkerService svc = CreateService(
            runtime, handler, null,
            confirmCallback: _ => { confirmCalls++; return true; },
            killSwitch: killSwitch,
            extraSecrets: () => [fakeApiKey]);

        // Disabled by default
        DelegatedWorkflowRunResult disabledRes = await svc.RunWorkflowAsync("any");
        Assert.Equal(DelegatedWorkerOutcome.Disabled, disabledRes.Outcome);

        await svc.SetEnabledAsync(true);
        await svc.SetActiveEngineAsync(DelegatedWorkerEngine.ZapierCloud);

        Assert.True(svc.TryAddOrUpdateWorkflow(
            "Invia Zap", "desc", DelegatedWorkerEngine.ZapierCloud,
            null, zapUrl, ToolRiskLevel.ReversibleWrite, out _, out _));

        // Secret leak guard blocks sending known local secret to Zapier cloud
        using JsonDocument leaky = JsonDocument.Parse($$"""{"key":"{{fakeApiKey}}"}""");
        DelegatedWorkflowRunResult leakRes = await svc.RunWorkflowAsync("invia-zap", leaky.RootElement);
        Assert.False(leakRes.IsSuccess);
        Assert.Equal(DelegatedWorkerOutcome.BlockedSecretLeak, leakRes.Outcome);
        Assert.Null(capturedUri);

        // Clean payload succeeds and hits hooks.zapier.com
        using JsonDocument clean = JsonDocument.Parse("""{"msg":"ciao"}""");
        DelegatedWorkflowRunResult okRes = await svc.RunWorkflowAsync("invia-zap", clean.RootElement);
        Assert.True(okRes.IsSuccess);
        Assert.Equal(zapUrl, capturedUri!.AbsoluteUri);
        Assert.Equal(2, confirmCalls);

        // Sensitive workflow (DestructiveOrAdmin) ALWAYS requires direct PolicyEngine confirmation even when alreadyConfirmedStandardByPolicy=true
        Assert.True(svc.TryAddOrUpdateWorkflow(
            "Archivia Zap", "desc", DelegatedWorkerEngine.ZapierCloud,
            null, zapUrl, ToolRiskLevel.DestructiveOrAdmin, out _, out _));
        int before = confirmCalls;
        DelegatedWorkflowRunResult sensRes = await svc.RunWorkflowAsync("archivia-zap", clean.RootElement, alreadyConfirmedStandardByPolicy: true);
        Assert.True(sensRes.IsSuccess);
        Assert.Equal(before + 1, confirmCalls);

        // Kill switch blocks immediately
        killSwitch.Engage();
        DelegatedWorkflowRunResult killRes = await svc.RunWorkflowAsync("invia-zap", clean.RootElement);
        Assert.Equal(DelegatedWorkerOutcome.BlockedKillSwitch, killRes.Outcome);
    }

    [Fact]
    public async Task Status_IsHonestWhenN8nMissingOrUnreachable_AndUnreachableRunReturnsHonestError()
    {
        var runtime = new FakeN8nRuntimeManager(installed: false, running: false, nodeInstalled: true);
        var handler = new StubHttpMessageHandler((_, _) => throw new HttpRequestException("Connection refused"));

        await using DelegatedWorkerService svc = CreateService(runtime, handler, null, autoApprove: true);
        await svc.SetEnabledAsync(true);

        DelegatedWorkerStatusSnapshot snapMissing = await svc.RefreshStatusAsync(probeN8nHealth: true);
        Assert.Equal(DelegatedWorkerReadinessState.MissingN8n, snapMissing.ReadinessState);
        Assert.Contains("non è ancora installato", snapMissing.HonestSummary, StringComparison.OrdinalIgnoreCase);

        runtime.Installed = true;
        DelegatedWorkerStatusSnapshot snapStopped = await svc.RefreshStatusAsync(probeN8nHealth: true);
        Assert.Equal(DelegatedWorkerReadinessState.N8nStopped, snapStopped.ReadinessState);
        Assert.False(snapStopped.N8nStatus.IsHealthy);

        Assert.True(svc.TryAddOrUpdateWorkflow("Test", "", DelegatedWorkerEngine.N8nLocal, "test-hook", null, ToolRiskLevel.ReversibleWrite, out _, out _));
        DelegatedWorkflowRunResult runRes = await svc.RunWorkflowAsync("test");
        Assert.False(runRes.IsSuccess);
        Assert.Equal(DelegatedWorkerOutcome.Unreachable, runRes.Outcome);
        Assert.Contains("non risponde", runRes.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Examples_ToolsCatalog_IntentRouter_Discovery_AndPlanDetector_AreWired()
    {
        IReadOnlyList<DelegatedWorkflowExample> examples = DelegatedWorkerGuards.GetGuidedExamples();
        Assert.True(examples.Count >= 3);
        foreach (DelegatedWorkflowExample ex in examples)
        {
            string json = DelegatedWorkerGuards.BuildImportableN8nWorkflowJson(ex.Name, ex.DefaultN8nWebhookPath);
            using JsonDocument doc = JsonDocument.Parse(json);
            Assert.Contains("n8n-nodes-base.webhook", json);
            Assert.Contains("n8n-nodes-base.respondToWebhook", json);
            Assert.Contains(DelegatedWorkerDefaults.WebhookSecretHeaderName, json);
            Assert.Equal(JsonValueKind.Array, doc.RootElement.GetProperty("nodes").ValueKind);
        }

        await using DelegatedWorkerService svc = CreateService(new FakeN8nRuntimeManager(false, false), new StubHttpMessageHandler((_, _) => throw new HttpRequestException()), null, autoApprove: true);
        ToolRegistry registry = ToolsCatalog.CreateDefaultRegistry(delegatedWorkerService: svc);
        Assert.True(registry.TryGetTool("worker_status", out IAgentTool? statusTool));
        Assert.True(registry.TryGetTool("worker_list_workflows", out IAgentTool? listTool));
        Assert.True(registry.TryGetTool("worker_run_workflow", out IAgentTool? runTool));
        Assert.Equal(ToolRiskLevel.ReadOnly, statusTool!.Definition.RiskLevel);
        Assert.Equal(ToolRiskLevel.ReadOnly, listTool!.Definition.RiskLevel);
        Assert.Equal(ToolRiskLevel.ReversibleWrite, runTool!.Definition.RiskLevel);

        // ChatIntentRouter
        ChatIntentClassification cls = ChatIntentRouter.Classify("Avvia il flusso n8n per salvare una nota");
        Assert.Equal(ChatIntent.PcAction, cls.Intent);
        Assert.True((cls.Categories & ChatToolCategory.Automation) != 0);

        // AgentToolDiscovery & AgentPlanDetector
        Assert.True(AgentToolDiscovery.TryParseCategory("zapier", out ChatToolCategory parsedCat, out _));
        Assert.Equal(ChatToolCategory.Automation, parsedCat);
        Assert.Contains("automation", AgentToolDiscovery.SupportedCategoryKeys);
        Assert.Equal("Avvia flusso delegato", AgentPlanDetector.FormatReadableToolName("worker_run_workflow"));
    }

    private DelegatedWorkerService CreateService(
        IN8nRuntimeManager runtime,
        HttpMessageHandler httpHandler,
        IDelegatedWorkerAuditSink? auditSink,
        bool autoApprove = true,
        Func<ToolConfirmationRequest, bool>? confirmCallback = null,
        KillSwitch? killSwitch = null,
        Func<IEnumerable<string?>>? extraSecrets = null)
    {
        var ks = killSwitch ?? new KillSwitch();
        var handler = new DelegateConfirmationHandler(confirmCallback ?? (_ => autoApprove));
        var policy = new PolicyEngine(ks, handler);
        var cfg = new DelegatedWorkerConfigStore(Path.Combine(_tempDir, $"cfg-{Guid.NewGuid():N}.json"));
        var sec = new DelegatedWorkerSecretStore(new FakeXorProtector(), Path.Combine(_tempDir, $"sec-{Guid.NewGuid():N}.dpapi"));
        return new DelegatedWorkerService(cfg, sec, runtime, new HttpClient(httpHandler), policy, ks, auditSink: auditSink, extraSecretsProvider: extraSecrets);
    }

    private sealed class FakeXorProtector : IByteProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[] Unprotect(byte[] ciphertext) => ciphertext.Select(b => (byte)(b ^ 0x5A)).ToArray();
    }

    private sealed class DelegateConfirmationHandler(Func<ToolConfirmationRequest, bool> callback) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(callback(request));
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fn(request, cancellationToken);
    }

    private sealed class FakeN8nRuntimeManager(bool installed, bool running, bool nodeInstalled = true) : IN8nRuntimeManager
    {
        public bool Installed { get; set; } = installed;
        public bool IsManagedProcessRunning { get; set; } = running;

        public N8nEnvironmentStatus InspectEnvironment(int port) =>
            new(
                NodeInstalled: nodeInstalled,
                NodeExecutablePath: nodeInstalled ? @"C:\Program Files\nodejs\node.exe" : null,
                NodeVersion: nodeInstalled ? "v22.0.0" : null,
                NpmCliScriptPath: nodeInstalled ? @"C:\Program Files\nodejs\node_modules\npm\bin\npm-cli.js" : null,
                N8nInstalled: Installed,
                N8nEntryScriptPath: Installed ? @"C:\fake\n8n\bin\n8n" : null,
                N8nVersion: Installed ? "1.100.0" : null,
                InstallSource: Installed ? "preinstallato con Grail" : "none",
                IsManagedProcessRunning: IsManagedProcessRunning,
                IsHealthy: false,
                BaseUrl: $"http://127.0.0.1:{port}",
                HonestSummary: Installed
                    ? "n8n locale installato."
                    : "n8n locale non è ancora installato.");

        public Task<N8nInstallResult> InstallN8nAsync(CancellationToken cancellationToken = default)
        {
            Installed = true;
            return Task.FromResult(new N8nInstallResult(true, "npm", "1.100.0", @"C:\fake\n8n\bin\n8n", "Installato."));
        }

        public Task<N8nInstallResult> InstallNodeGuidedAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new N8nInstallResult(true, "winget", null, null, "OK"));

        public Task<N8nProcessResult> StartAsync(int port, string encryptionKey, CancellationToken cancellationToken = default)
        {
            IsManagedProcessRunning = true;
            return Task.FromResult(new N8nProcessResult(true, true, "Avviato."));
        }

        public Task<N8nProcessResult> StopAsync(CancellationToken cancellationToken = default)
        {
            IsManagedProcessRunning = false;
            return Task.FromResult(new N8nProcessResult(true, false, "Fermato."));
        }

        public bool TryOpenEditorInBrowser(int port, out string message) { message = "OK"; return true; }
        public bool TryOpenExternalUrl(string httpsUrl, out string message) { message = "OK"; return true; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
