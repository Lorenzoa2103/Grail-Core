using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Grail.Core.Autonomy;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.FileNavigation;
using Grail.Core.Files;
using Grail.Core.Gemini;
using Grail.Core.Policy;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Tools.Files;

namespace Grail.Tests;

public sealed class SafeAutonomyTests : IDisposable
{
    private readonly string _tempDir;

    public SafeAutonomyTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "grail-autonomy-tests-" + Guid.NewGuid().ToString("N"));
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
            // Ignore temp cleanup race conditions on Windows.
        }
    }

    [Fact]
    public void Leases_EnforceBounds_ExpireAutomatically_RevokeImmediately_AndAuditMetadataOnly()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var ks = new KillSwitch();
        string docsDir = CreateSubDir("Documenti");
        string outsideDir = CreateSubDir("Esterna");

        var fileCfg = new FileNavigationConfigStore(Path.Combine(_tempDir, "file_nav.json"));
        fileCfg.AddFolder(docsDir);

        var chatStore = new SqliteChatStore(Path.Combine(_tempDir, "audit.db"));
        var store = new AutonomyStore(Path.Combine(_tempDir, "autonomy"));
        var service = new SafeAutonomyService(store, fileCfg, ks, auditSink: chatStore, timeProvider: clock);

        // Unauthorized folder is rejected.
        LeaseOperationResult badFolder = service.GrantLease(LeaseScopeKind.FolderReversibleWrite, outsideDir, 30);
        Assert.False(badFolder.IsSuccess);

        // Secret in reason is rejected.
        LeaseOperationResult badSecret = service.GrantLease(LeaseScopeKind.FolderReversibleWrite, docsDir, 30, "AIzaSySecretKey12345678901234567890");
        Assert.False(badSecret.IsSuccess);

        // Forbidden tool is rejected.
        LeaseOperationResult badTool = service.GrantLease(LeaseScopeKind.ToolReversibleWrite, "delete_file", 30);
        Assert.False(badTool.IsSuccess);

        // Duration > 24h is clamped to 1440 min (never permanent).
        LeaseOperationResult clamped = service.GrantLease(LeaseScopeKind.FolderReversibleWrite, docsDir, 99_999, "Lavoro su note");
        Assert.True(clamped.IsSuccess);
        Assert.NotNull(clamped.Lease);
        Assert.Equal(TimeSpan.FromHours(24), clamped.Lease!.ExpiresUtc - clamped.Lease.CreatedUtc);

        // Active lease expires automatically when clock advances.
        Assert.Single(service.GetLeases(includeInactive: false));
        clock.Advance(TimeSpan.FromHours(24).Add(TimeSpan.FromSeconds(1)));
        Assert.Empty(service.GetLeases(includeInactive: false));

        // Grant two new leases and test immediate single revocation + revoke all.
        LeaseOperationResult l1 = service.GrantLease(LeaseScopeKind.FolderReversibleWrite, docsDir, 60, "Task A");
        LeaseOperationResult l2 = service.GrantLease(LeaseScopeKind.FolderReversibleWrite, docsDir, 60, "Task B");
        Assert.Equal(2, service.GetLeases().Count);

        Assert.True(service.RevokeLease(l1.Lease!.Id));
        Assert.Single(service.GetLeases());

        int revokedAll = service.RevokeAllActiveLeases();
        Assert.Equal(1, revokedAll);
        Assert.Empty(service.GetLeases());

        // Kill switch blocks granting new leases.
        ks.Engage();
        Assert.False(service.GrantLease(LeaseScopeKind.FolderReversibleWrite, docsDir, 15).IsSuccess);

        // Audit contains metadata only (no raw folder path, no secret).
        IReadOnlyList<AutonomyAuditEntry> entries = chatStore.GetRecentAutonomyAuditEntries(20);
        Assert.NotEmpty(entries);
        foreach (AutonomyAuditEntry entry in entries)
        {
            Assert.DoesNotContain(_tempDir, entry.Summary, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("AIzaSy", entry.Summary, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task FolderRules_DefaultReadOnly_AndRespectConfirmationLeaseAndFreeWrite()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
        var ks = new KillSwitch();
        string workDir = CreateSubDir("Lavoro");
        string subFreeDir = Path.Combine(workDir, "Bozze");
        Directory.CreateDirectory(subFreeDir);
        string fileInWork = Path.Combine(workDir, "nota.txt");
        string fileInSub = Path.Combine(subFreeDir, "bozza.txt");

        var fileCfg = new FileNavigationConfigStore(Path.Combine(_tempDir, "file_nav.json"));
        fileCfg.AddFolder(workDir);
        fileCfg.AddFolder(subFreeDir);

        var service = new SafeAutonomyService(new AutonomyStore(Path.Combine(_tempDir, "autonomy")), fileCfg, ks, timeProvider: clock);
        var qStore = new FileQuarantineStore(ks, Path.Combine(_tempDir, "quarantine"));
        var fileOps = new FileOperationsService(fileCfg, qStore, ks, canWriteFolder: service.CanWriteToPath);

        var writeTool = new WriteFileTool(fileOps);
        var deleteTool = new DeleteFileTool(fileOps);
        var purgeTool = new PurgeQuarantinedFileTool(fileOps);

        int confirmCalls = 0;
        var policyWithConfirm = new PolicyEngine(ks, new DelegateConfirm(_ => { confirmCalls++; return true; }), service);
        var policyNoConfirm = new PolicyEngine(ks, confirmationHandler: null, service);

        JsonElement writeWorkArgs = JsonSerializer.SerializeToElement(new { path = fileInWork, content = "ciao" });
        JsonElement writeSubArgs = JsonSerializer.SerializeToElement(new { path = fileInSub, content = "bozza" });
        JsonElement deleteSubArgs = JsonSerializer.SerializeToElement(new { path = fileInSub });
        JsonElement purgeArgs = JsonSerializer.SerializeToElement(new { quarantine_id = "q1", confirm_permanent = true });

        // Default is ReadOnly -> denied by both PolicyEngine and FileOperationsService defense-in-depth.
        Assert.Equal(FolderAccessLevel.ReadOnly, service.GetFolderAccessLevel(fileInWork));
        PolicyEvaluation roEval = await policyWithConfirm.EvaluateAsync("write_file", writeTool, writeWorkArgs);
        Assert.False(roEval.IsPermitted);
        Assert.Equal(PolicyDecision.DeniedByPolicy, roEval.Decision);
        Assert.Equal(0, confirmCalls);
        Assert.False(fileOps.WriteTextFile(fileInWork, "ciao").IsSuccess);

        // WriteWithConfirmation -> fails closed without handler, prompts with handler.
        Assert.True(service.SetFolderAccessLevel(workDir, FolderAccessLevel.WriteWithConfirmation, out _));
        PolicyEvaluation noHandlerEval = await policyNoConfirm.EvaluateAsync("write_file", writeTool, writeWorkArgs);
        Assert.False(noHandlerEval.IsPermitted);
        Assert.Equal(PolicyDecision.DeniedNoConfirmationHandler, noHandlerEval.Decision);

        PolicyEvaluation confirmEval = await policyWithConfirm.EvaluateAsync("write_file", writeTool, writeWorkArgs);
        Assert.True(confirmEval.IsPermitted);
        Assert.Equal(1, confirmCalls);

        // Active lease on workDir allows reversible write without confirmation.
        LeaseOperationResult lease = service.GrantLease(LeaseScopeKind.FolderReversibleWrite, workDir, 30);
        Assert.True(lease.IsSuccess);
        PolicyEvaluation leaseEval = await policyNoConfirm.EvaluateAsync("write_file", writeTool, writeWorkArgs);
        Assert.True(leaseEval.IsPermitted);
        Assert.Equal("ActiveAuthorizationLease", leaseEval.ReasonCode);

        // Once lease expires, confirmation is required again.
        clock.Advance(TimeSpan.FromMinutes(31));
        PolicyEvaluation expiredEval = await policyNoConfirm.EvaluateAsync("write_file", writeTool, writeWorkArgs);
        Assert.False(expiredEval.IsPermitted);

        // Longest-prefix rule: subFreeDir = ReversibleWriteFree allows write without confirmation,
        // but delete_file and purge_quarantined_file (DestructiveOrAdmin) STILL require confirmation.
        Assert.True(service.SetFolderAccessLevel(subFreeDir, FolderAccessLevel.ReversibleWriteFree, out _));
        PolicyEvaluation freeEval = await policyNoConfirm.EvaluateAsync("write_file", writeTool, writeSubArgs);
        Assert.True(freeEval.IsPermitted);
        Assert.Equal("FolderRuleReversibleWriteFree", freeEval.ReasonCode);

        PolicyEvaluation delEval = await policyNoConfirm.EvaluateAsync("delete_file", deleteTool, deleteSubArgs);
        Assert.False(delEval.IsPermitted);

        PolicyEvaluation purgeEval = await policyNoConfirm.EvaluateAsync("purge_quarantined_file", purgeTool, purgeArgs);
        Assert.False(purgeEval.IsPermitted);

        // Kill switch always overrides free write.
        ks.Engage();
        PolicyEvaluation ksEval = await policyWithConfirm.EvaluateAsync("write_file", writeTool, writeSubArgs);
        Assert.False(ksEval.IsPermitted);
        Assert.Equal(PolicyDecision.DeniedKillSwitch, ksEval.Decision);
    }

    [Fact]
    public async Task AwayQueue_BlocksForbiddenActions_ExecutesPermitted_AndBuildsReturnSummary()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 14, 0, 0, TimeSpan.Zero));
        var ks = new KillSwitch();
        string workDir = CreateSubDir("Progetti");
        string filePath = Path.Combine(workDir, "report.txt");

        var fileCfg = new FileNavigationConfigStore(Path.Combine(_tempDir, "file_nav.json"));
        fileCfg.AddFolder(workDir);

        var service = new SafeAutonomyService(new AutonomyStore(Path.Combine(_tempDir, "autonomy")), fileCfg, ks, timeProvider: clock);
        service.SetFolderAccessLevel(workDir, FolderAccessLevel.WriteWithConfirmation, out _);
        service.SetAwayMode(true);
        Assert.True(service.GetAwayState().IsAway);

        // Secret rejected.
        Assert.False(service.EnqueueAwayTask("Note", "Usa password=SuperSecret123456!").IsSuccess);

        // Forbidden send/pay/delete tasks are immediately marked Blocked.
        AwayTaskOperationResult sendTask = service.EnqueueAwayTask("Email", "Invia email al cliente");
        AwayTaskOperationResult payTask = service.EnqueueAwayTask("Fattura", "Paga il bonifico urgente");
        AwayTaskOperationResult delTask = service.EnqueueAwayTask("Pulizia", "Elimina i vecchi file");
        Assert.Equal(AwayTaskStatus.Blocked, sendTask.Task!.Status);
        Assert.Equal(AwayTaskStatus.Blocked, payTask.Task!.Status);
        Assert.Equal(AwayTaskStatus.Blocked, delTask.Task!.Status);

        // Write without lease -> PendingConfirmation during processing.
        AwayTaskOperationResult needsConfirm = service.EnqueueAwayTask("Aggiorna", "Scrivi bozza", "write_file", filePath);
        Assert.Equal(AwayTaskStatus.Pending, needsConfirm.Task!.Status);

        AwayReturnSummary firstPass = await service.ProcessAwayQueueAsync((task, _) =>
            Task.FromResult(new AwayTaskExecutionOutcome(AwayTaskStatus.Completed, "Fatto")));
        Assert.Equal(1, firstPass.PendingConfirmationCount);
        Assert.Equal(0, firstPass.CompletedCount);

        // Grant lease and enqueue another write -> executes and completes.
        service.GrantLease(LeaseScopeKind.FolderReversibleWrite, workDir, 60);
        service.EnqueueAwayTask("Aggiorna con permesso", "Scrivi riepilogo", "write_file", filePath);

        AwayReturnSummary secondPass = await service.ProcessAwayQueueAsync((task, _) =>
            Task.FromResult(new AwayTaskExecutionOutcome(AwayTaskStatus.Completed, "Aggiornato file")));
        Assert.Equal(1, secondPass.CompletedCount);
        Assert.Equal(1, secondPass.PendingConfirmationCount);
        Assert.Equal(3, secondPass.BlockedCount);

        // Return summary disables away mode when requested.
        AwayReturnSummary returnSummary = service.BuildReturnSummary(disableAwayMode: true);
        Assert.False(service.GetAwayState().IsAway);
        Assert.Contains("Completate: 1", returnSummary.PlainTextSummary, StringComparison.Ordinal);
        Assert.Contains("In attesa di conferma: 1", returnSummary.PlainTextSummary, StringComparison.Ordinal);
        Assert.Contains("Bloccate: 3", returnSummary.PlainTextSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConversationalConfig_RequiresPreviewAndConfirmation_RefusesSecrets_AndIsZeroLlm()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 15, 0, 0, TimeSpan.Zero));
        var ks = new KillSwitch();
        string fakeDocs = CreateSubDir("FakeDocumenti");

        var fileCfg = new FileNavigationConfigStore(Path.Combine(_tempDir, "file_nav.json"));
        var chatStore = new SqliteChatStore(Path.Combine(_tempDir, "chat.db"));
        var service = new SafeAutonomyService(
            new AutonomyStore(Path.Combine(_tempDir, "autonomy")),
            fileCfg,
            ks,
            auditSink: chatStore,
            timeProvider: clock,
            specialFolderResolver: alias => alias.Equals("documenti", StringComparison.OrdinalIgnoreCase) ? fakeDocs : null);

        bool observerEnabled = false;
        bool silenceEnabled = false;
        service.AttachHandlers(
            setObserverEnabled: v => { observerEnabled = v; return true; },
            setSilenceUntil: (v, _) => { silenceEnabled = v; return true; });

        var handler = new CountingFailHandler();
        var keyStore = new GeminiApiKeyStore(new PassThroughProtector(), Path.Combine(_tempDir, "gemini.key"), _ => null);
        var chat = new ChatService(
            keyStore,
            new GeminiClient(new HttpClient(handler)),
            chatStore,
            safeAutonomyService: service);

        ChatConversation conv = chatStore.CreateConversation("Autonomia");

        // 1) "attiva osservatore" -> preview only, NOT applied yet.
        ChatTurnResult preview = await chat.SendMessageAsync(conv.Id, "attiva osservatore");
        Assert.False(observerEnabled);
        Assert.Contains("conferma", preview.AssistantMessage!.Content, StringComparison.OrdinalIgnoreCase);

        // Confirm -> applied!
        ChatTurnResult confirmed = await chat.SendMessageAsync(conv.Id, "conferma");
        Assert.True(observerEnabled);
        Assert.Contains("attivato", confirmed.AssistantMessage!.Content, StringComparison.OrdinalIgnoreCase);

        // 2) "silenzio fino a domani" -> cancel does NOT apply.
        await chat.SendMessageAsync(conv.Id, "silenzio fino a domani");
        Assert.False(silenceEnabled);
        await chat.SendMessageAsync(conv.Id, "annulla");
        Assert.False(silenceEnabled);

        // Retry and confirm.
        await chat.SendMessageAsync(conv.Id, "silenzio fino a domani");
        await chat.SendMessageAsync(conv.Id, "conferma");
        Assert.True(silenceEnabled);

        // 3) "aggiungi cartella Documenti" -> confirm adds in ReadOnly.
        await chat.SendMessageAsync(conv.Id, "aggiungi cartella Documenti");
        Assert.Empty(fileCfg.Load().AllowedFolders);
        await chat.SendMessageAsync(conv.Id, "conferma");
        Assert.Single(fileCfg.Load().AllowedFolders);
        Assert.Equal(FolderAccessLevel.ReadOnly, service.GetFolderAccessLevel(fakeDocs));

        // 4) Secret attempt in chat -> strictly refused.
        ChatTurnResult secretReply = await chat.SendMessageAsync(conv.Id, "imposta chiave gemini AIzaSyFakeSecret1234567890123456");
        Assert.Contains("mai chiavi", secretReply.AssistantMessage!.Content, StringComparison.OrdinalIgnoreCase);

        // 5) "autodiagnosi" -> runs immediately without confirmation.
        ChatTurnResult diagReply = await chat.SendMessageAsync(conv.Id, "autodiagnosi");
        Assert.Contains("Autodiagnosi Grail", diagReply.AssistantMessage!.Content, StringComparison.OrdinalIgnoreCase);

        // Zero LLM calls across all conversational config turns!
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task Diagnostics_ChecksAllSevenCapabilities_WithGuidedRepairSteps_AndNoSecrets()
    {
        var ks = new KillSwitch();
        var fileCfg = new FileNavigationConfigStore(Path.Combine(_tempDir, "file_nav.json"));
        var service = new SafeAutonomyService(new AutonomyStore(Path.Combine(_tempDir, "autonomy")), fileCfg, ks);

        service.AttachHandlers(diagnosticsProbe: _ => Task.FromResult(new DiagnosticsSnapshotInput(
            HasGeminiKey: false,
            HasGroqKey: false,
            HasOpenRouterKey: false,
            HasCustomKey: false,
            IsCustomLocalOllama: false,
            ActiveProviderLabel: "Auto",
            BackendConfigured: true,
            BackendReachable: false,
            BackendStatusNote: "Timeout",
            DashboardConfigured: false,
            DashboardStatusNote: "Non configurata",
            McpEnabled: true,
            McpApprovedServers: 0,
            McpConnectedServers: 0,
            McpAllowlistCount: 0,
            VoiceSupported: true,
            GeminiLiveReady: false,
            VoiceStatusNote: "Manca chiave Gemini",
            AuthorizedFoldersCount: 2,
            MissingAuthorizedFoldersCount: 1,
            WritableFoldersCount: 0,
            ActiveLeasesCount: 0,
            KillSwitchActive: false,
            SystemDriveFreeGb: 3.2,
            SystemDriveFreePercent: 2.1,
            SystemDriveName: "C:\\",
            ObserverEnabled: true,
            PerceptionEnabled: false)));

        DiagnosticsReport report = await service.RunDiagnosticsAsync();
        Assert.Equal(7, report.Items.Count);
        Assert.Equal(2, report.ErrorCount); // keys + low disk
        Assert.Equal(4, report.WarningCount); // backend + mcp + voice + permissions
        Assert.Equal(0, report.OkCount);

        CapabilityCheckItem keys = report.Items.Single(i => i.Id == "keys");
        Assert.Equal("gemini", keys.RepairStepKey);
        Assert.NotEmpty(keys.RepairSteps);

        CapabilityCheckItem disk = report.Items.Single(i => i.Id == "disk");
        Assert.Equal(DiagnosticSeverity.Error, disk.Severity);
        Assert.NotEmpty(disk.RepairSteps);
    }

    [Fact]
    public void SafeAutonomyControlXaml_Exists_AndContainsNoForbiddenTechnicalJargon()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? repoRoot = null;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Grail.slnx")))
            {
                repoRoot = dir.FullName;
                break;
            }
            dir = dir.Parent;
        }

        Assert.NotNull(repoRoot);
        string xamlPath = Path.Combine(repoRoot!, "src", "Grail.App", "Views", "SafeAutonomyControl.xaml");
        Assert.True(File.Exists(xamlPath));

        string content = File.ReadAllText(xamlPath);
        var forbidden = new Regex(@"\b(DPAPI|opt-in|envelope|fail-closed|HKCU|PBKDF2|AES-256-GCM)\b", RegexOptions.IgnoreCase);
        Assert.DoesNotMatch(forbidden, content);
        Assert.Contains("controls:HoldToConfirmButton", content, StringComparison.Ordinal);
        Assert.Contains("controls:SquashToggleSwitch", content, StringComparison.Ordinal);
    }

    private string CreateSubDir(string name)
    {
        string path = Path.Combine(_tempDir, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class ManualTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _now = initialUtc;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class DelegateConfirm(Func<ToolConfirmationRequest, bool> callback) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(callback(request));
    }

    private sealed class PassThroughProtector : IByteProtector
    {
        public byte[] Protect(byte[] plainBytes) => (byte[])plainBytes.Clone();
        public byte[] Unprotect(byte[] protectedBytes) => (byte[])protectedBytes.Clone();
    }

    private sealed class CountingFailHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }
}
