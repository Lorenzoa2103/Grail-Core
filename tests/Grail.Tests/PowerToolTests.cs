using System.Text.Json;
using Grail.Core.AgentLink;
using Grail.Core.Policy;
using Grail.Core.Power;
using Grail.Core.Storage;
using Grail.Core.Sync;
using Grail.Core.Tools;
using Grail.Tools;
using Grail.Tools.Actions;
using Grail.Tools.Security;

namespace Grail.Tests;

public sealed class PowerToolTests
{
    [Fact]
    public async Task PolicyEngine_AllowsSuspendAndLockWithoutConfirmation_RequiresConfirmationForHibernate_AndBlocksOnKillSwitch()
    {
        using var sandbox = new TempSandbox();
        var backend = new FakePowerBackend();
        using var killSwitch = new KillSwitch();
        var service = new SystemPowerService(backend, killSwitch, sandbox.Store, stateFilePath: sandbox.StatePath);
        var tool = new SuspendPcTool(service);

        int confirmCalls = 0;
        bool approveNext = false;
        var policyWithHandler = new PolicyEngine(killSwitch, new DelegateConfirmation(_ =>
        {
            confirmCalls++;
            return approveNext;
        }));
        var policyNoHandler = new PolicyEngine(killSwitch, confirmationHandler: null);

        using JsonDocument suspendDoc = JsonDocument.Parse("""{"action":"suspend"}""");
        using JsonDocument lockDoc = JsonDocument.Parse("""{"action":"lock"}""");
        using JsonDocument hibernateDoc = JsonDocument.Parse("""{"action":"hibernate"}""");
        using JsonDocument invalidDoc = JsonDocument.Parse("""{"action":"shutdown"}""");

        // 1) suspend bypasses confirmation even with NO handler (remote/headless)
        PolicyEvaluation suspendEval = await policyNoHandler.EvaluateAsync(tool.Definition.Name, tool, suspendDoc.RootElement);
        Assert.True(suspendEval.IsPermitted);
        Assert.Equal(PolicyDecision.Allowed, suspendEval.Decision);
        Assert.Equal("NoConfirmationRequired", suspendEval.ReasonCode);

        // 2) suspend does not invoke confirmation handler when present
        PolicyEvaluation suspendEval2 = await policyWithHandler.EvaluateAsync(tool.Definition.Name, tool, suspendDoc.RootElement);
        Assert.True(suspendEval2.IsPermitted);
        Assert.Equal(0, confirmCalls);

        // 3) lock bypasses confirmation too (maintainer decision 2026-12-17: "standby/sospensione" = lock screen, remote)
        PolicyEvaluation lockNoHandler = await policyNoHandler.EvaluateAsync(tool.Definition.Name, tool, lockDoc.RootElement);
        Assert.True(lockNoHandler.IsPermitted);
        Assert.Equal(0, confirmCalls);

        // 4) hibernate requires confirmation
        approveNext = false;
        PolicyEvaluation hibDenied = await policyWithHandler.EvaluateAsync(tool.Definition.Name, tool, hibernateDoc.RootElement);
        Assert.False(hibDenied.IsPermitted);
        Assert.Equal(1, confirmCalls);

        // 4b) hibernate from remote: denied, handler never called
        PolicyEvaluation hibRemote = await policyWithHandler.EvaluateAsync(
            tool.Definition.Name, tool, hibernateDoc.RootElement, isRemoteExecution: true);
        Assert.False(hibRemote.IsPermitted);
        Assert.Equal("HibernateRemoteForbidden", hibRemote.ReasonCode);
        Assert.Equal(1, confirmCalls);

        // 5) invalid action: no confirmation, rejected by tool execution
        PolicyEvaluation invNoHandler = await policyNoHandler.EvaluateAsync(tool.Definition.Name, tool, invalidDoc.RootElement);
        Assert.True(invNoHandler.IsPermitted);
        ToolExecutionResult invExec = await tool.ExecuteAsync(invalidDoc.RootElement);
        Assert.False(invExec.IsSuccess);
        Assert.Empty(backend.ExecutedActions);

        // 6) KillSwitch blocks even suspend
        killSwitch.Engage();
        PolicyEvaluation killed = await policyNoHandler.EvaluateAsync(tool.Definition.Name, tool, suspendDoc.RootElement);
        Assert.False(killed.IsPermitted);
        Assert.Equal(PolicyDecision.DeniedKillSwitch, killed.Decision);

        ToolExecutionResult killedExec = await tool.ExecuteAsync(suspendDoc.RootElement);
        Assert.False(killedExec.IsSuccess);
        Assert.Empty(backend.ExecutedActions);
    }

    [Fact]
    public async Task SystemPowerService_SavesStateAndRunsPreSleepHookBeforeSuspend_AndNotifiesResumeWithDedup()
    {
        using var sandbox = new TempSandbox();
        var events = new List<string>();
        var backend = new FakePowerBackend
        {
            OnExecute = a => events.Add($"exec:{a}")
        };
        using var killSwitch = new KillSwitch();
        var fakeTime = new MutableTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        PowerStateRecord? resumePrevious = null;
        int resumeCalls = 0;

        var service = new SystemPowerService(
            backend,
            killSwitch,
            sandbox.Store,
            stateFilePath: sandbox.StatePath,
            prepareForSleepAsync: (action, trigger, _) =>
            {
                events.Add($"prep:{action}:{trigger}");
                return Task.FromResult(new PreSuspendReportResult(true, true, true, "snap-42"));
            },
            notifyResumedAsync: (prev, _) =>
            {
                resumeCalls++;
                resumePrevious = prev;
                events.Add("resume_notify");
                return Task.FromResult(true);
            },
            timeProvider: fakeTime);

        PowerActionResult res = await service.ExecuteAsync(PowerAction.Suspend, triggerSource: "chat");
        Assert.True(res.IsSuccess);
        Assert.True(res.SnapshotSaved);
        Assert.True(res.ReportSynced);
        Assert.True(res.BackendNotified);
        Assert.Equal(["prep:Suspend:chat", "exec:Suspend"], events);

        PowerStateRecord? state = service.ReadLastState();
        Assert.NotNull(state);
        Assert.Equal("standby", state!.State);
        Assert.Equal("snap-42", state.SnapshotId);

        // Resume notifies and updates state to online
        fakeTime.Advance(TimeSpan.FromMinutes(30));
        bool notified1 = await service.NotifyResumedAsync("power_resume");
        Assert.True(notified1);
        Assert.Equal(1, resumeCalls);
        Assert.Equal("standby", resumePrevious?.State);
        Assert.Equal("online", service.ReadLastState()?.State);

        // Duplicate resume within 10s is deduplicated
        fakeTime.Advance(TimeSpan.FromSeconds(2));
        bool notified2 = await service.NotifyResumedAsync("power_resume");
        Assert.False(notified2);
        Assert.Equal(1, resumeCalls);

        // Startup-after-sleep check does nothing when already online
        fakeTime.Advance(TimeSpan.FromMinutes(1));
        Assert.False(await service.NotifyResumedIfWasSleepingAsync());

        // Audit recorded both suspend and resume
        IReadOnlyList<PowerAuditEntry> audit = service.GetRecentAuditEntries();
        Assert.Equal(2, audit.Count);
        Assert.Equal("resume", audit[0].Action);
        Assert.Equal("suspend", audit[1].Action);
    }

    [Fact]
    public async Task SystemPowerService_HandlesHibernateDisabled_WindowsFailureRollback_AndLockWithoutPreSleep()
    {
        using var sandbox = new TempSandbox();
        var backend = new FakePowerBackend { HibernateEnabled = false };
        using var killSwitch = new KillSwitch();
        int prepCalls = 0;

        var service = new SystemPowerService(
            backend,
            killSwitch,
            sandbox.Store,
            stateFilePath: sandbox.StatePath,
            prepareForSleepAsync: (_, _, _) =>
            {
                prepCalls++;
                return Task.FromResult(new PreSuspendReportResult(true, false, false));
            });

        // Hibernate disabled -> clean error, no execute, no prep
        PowerActionResult hib = await service.ExecuteAsync(PowerAction.Hibernate);
        Assert.False(hib.IsSuccess);
        Assert.Equal(PowerActionOutcome.HibernateDisabled, hib.Outcome);
        Assert.Contains("disabilitata", hib.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(backend.ExecutedActions);
        Assert.Equal(0, prepCalls);

        // Windows refuses suspend -> rolls back power_state.json to online, no crash
        backend.NextResult = new PowerBackendResult(false, false, 50, null);
        PowerActionResult failed = await service.ExecuteAsync(PowerAction.Suspend);
        Assert.False(failed.IsSuccess);
        Assert.Equal(PowerActionOutcome.Failed, failed.Outcome);
        Assert.Equal("online", service.ReadLastState()?.State);
        Assert.Equal(1, prepCalls);

        // Lock executes without running pre-sleep hook
        backend.NextResult = new PowerBackendResult(true);
        PowerActionResult locked = await service.ExecuteAsync(PowerAction.Lock);
        Assert.True(locked.IsSuccess);
        Assert.Equal(1, prepCalls);
    }

    [Fact]
    public async Task AgentLink_DispatchesApprovedRemoteSuspend_AcksBeforeExecuting_AndRejectsUnsafeReplies()
    {
        using var sandbox = new TempSandbox();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        AgentLinkReply MakeReply(string id, string instruction, bool requiresConfirm = false) =>
            new(id, null, "pc-1", "task_suggestion", "Power", instruction, "pending", null, now, now.AddHours(1), null);

        Assert.True(AgentLinkBridgeService.IsApprovedRemoteSuspendCommand(MakeReply("1", "suspend_pc:suspend", false)));
        Assert.True(AgentLinkBridgeService.IsApprovedRemoteSuspendCommand(MakeReply("2", """{"tool":"suspend_pc","action":"suspend","reason":"notte"}""", false)));
        // Exact suspend/lock commands run with no local confirmation (Task 71).
        Assert.True(AgentLinkBridgeService.IsApprovedRemoteSuspendCommand(MakeReply("3", "suspend_pc:suspend", true)));
        Assert.True(AgentLinkBridgeService.IsApprovedRemoteSuspendCommand(MakeReply("4", "suspend_pc:lock", false)));
        Assert.True(AgentLinkBridgeService.IsApprovedRemoteSuspendCommand(MakeReply("4b", "suspend_pc:lock", true)));
        Assert.True(AgentLinkBridgeService.IsApprovedRemoteSuspendCommand(MakeReply("4c", """{"tool":"suspend_pc","action":"lock"}""", true)));
        // True Windows hibernate is never approved remotely, flag or no flag.
        Assert.False(AgentLinkBridgeService.IsApprovedRemoteSuspendCommand(MakeReply("5", "suspend_pc:hibernate", false)));
        Assert.False(AgentLinkBridgeService.IsApprovedRemoteSuspendCommand(MakeReply("5b", "suspend_pc:hibernate", true)));
        Assert.False(AgentLinkBridgeService.IsApprovedRemoteSuspendCommand(MakeReply("5c", """{"tool":"suspend_pc","action":"hibernate"}""", false)));
        Assert.False(AgentLinkBridgeService.IsApprovedRemoteSuspendCommand(MakeReply("6", "Per favore metti in standby suspend_pc:suspend", false)));
        Assert.False(AgentLinkBridgeService.IsApprovedRemoteSuspendCommand(MakeReply("7", """{"tool":"suspend_pc","action":"suspend","extra":"evil"}""", false)));

        var order = new List<string>();
        var transport = new FakeAgentLinkTransport
        {
            RepliesToReturn =
            [
                MakeReply("r-suspend", "suspend_pc:lock", true),
                MakeReply("r-normal", "Controlla gli aggiornamenti", false)
            ],
            OnAck = (id, outcome) => order.Add($"ack:{id}:{outcome}")
        };

        var configStore = new AgentLinkConfigStore(
            new DpapiByteProtector(),
            Path.Combine(sandbox.Root, "agentlink"),
            name => name == AgentLinkConfigStore.ApiKeyEnvVar ? "test-key-27" : null);
        configStore.SaveSettings(new AgentLinkSettings(true, "https://example.onrender.com", "pc-1", 30, true));

        using var killSwitch = new KillSwitch();
        var policy = new PolicyEngine(killSwitch, confirmationHandler: null);
        var bridge = new AgentLinkBridgeService(
            configStore,
            transport,
            policy,
            sandbox.Store,
            remoteSuspendHandler: (reply, _) =>
            {
                order.Add($"suspend:{reply.Id}");
                return Task.FromResult(true);
            });

        AgentLinkPollResult poll = await bridge.PollPendingGuidanceAsync();
        Assert.True(poll.IsSuccess);
        // Remote suspend reply consumed & removed; normal reply remains in list
        Assert.Single(poll.Replies);
        Assert.Equal("r-normal", poll.Replies[0].Id);
        // ACK happened strictly BEFORE suspend execution
        Assert.Equal(["ack:r-suspend:executed", "suspend:r-suspend"], order);

        // Polling the same reply ID again is deduplicated (no second suspend)
        await bridge.PollPendingGuidanceAsync();
        Assert.Equal(2, order.Count);

        // ToolsCatalog includes suspend_pc only when powerService is provided
        ToolRegistry withoutPower = ToolsCatalog.CreateDefaultRegistry();
        Assert.False(withoutPower.TryGetTool(SystemPowerService.ToolName, out _));

        var powerService = new SystemPowerService(new FakePowerBackend(), killSwitch, sandbox.Store, stateFilePath: sandbox.StatePath);
        ToolRegistry withPower = ToolsCatalog.CreateDefaultRegistry(powerService: powerService);
        Assert.True(withPower.TryGetTool(SystemPowerService.ToolName, out _));
    }

    private sealed class FakePowerBackend : ISystemPowerBackend
    {
        public bool HibernateEnabled { get; set; } = true;
        public PowerBackendResult NextResult { get; set; } = new(true);
        public Action<PowerAction>? OnExecute { get; set; }
        public List<PowerAction> ExecutedActions { get; } = [];

        public bool IsHibernateEnabled() => HibernateEnabled;

        public PowerBackendResult Execute(PowerAction action)
        {
            ExecutedActions.Add(action);
            OnExecute?.Invoke(action);
            return NextResult;
        }
    }

    private sealed class DelegateConfirmation(Func<ToolConfirmationRequest, bool> callback) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(callback(request));
    }

    private sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class FakeAgentLinkTransport : IAgentLinkTransport
    {
        public IReadOnlyList<AgentLinkReply> RepliesToReturn { get; set; } = [];
        public Action<string, string>? OnAck { get; set; }

        public Task<AgentLinkPollResult> PollRepliesAsync(string baseUrl, string apiKey, string deviceId, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentLinkPollResult(true, AgentLinkErrorKind.None, "OK", RepliesToReturn, 0, 200));

        public Task<AgentLinkOperationResult> AcknowledgeReplyAsync(string baseUrl, string apiKey, string replyId, string outcome, CancellationToken cancellationToken = default)
        {
            OnAck?.Invoke(replyId, outcome);
            return Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK", 200, replyId));
        }

        public Task<AgentLinkOperationResult> UploadEncryptedReportAsync(string baseUrl, string apiKey, string deviceId, EncryptedReportEnvelope envelope, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK", 201));

        public Task<AgentLinkOperationResult> SendReportSummaryAsync(string baseUrl, string apiKey, AgentLinkReportSummaryPayload payload, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK", 201));

        public Task<AgentLinkOperationResult> SendMessageAsync(string baseUrl, string apiKey, AgentLinkMessagePayload payload, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK", 201));

        public Task<AgentLinkOperationResult> RevokeApiKeyAsync(string baseUrl, string apiKey, string? keyId, string? reason, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK", 200));
    }

    private sealed class TempSandbox : IDisposable
    {
        public string Root { get; }
        public string StatePath { get; }
        public SqliteChatStore Store { get; }

        public TempSandbox()
        {
            Root = Path.Combine(Path.GetTempPath(), "grail-27-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            StatePath = Path.Combine(Root, "power_state.json");
            Store = new SqliteChatStore(Path.Combine(Root, "grail.db"));
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }
}

