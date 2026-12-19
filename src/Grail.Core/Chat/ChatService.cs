using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Grail.Core.Agent;
using Grail.Core.Autonomy;
using Grail.Core.Brain;
using Grail.Core.BrowserCopilot;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Groq;
using Grail.Core.Maintenance;
using Grail.Core.Mcp;
using Grail.Core.Memory;
using Grail.Core.OsCopilot;
using Grail.Core.Perception;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Settings;
using Grail.Core.Skills;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Core.Vision;

namespace Grail.Core.Chat;

public sealed record ChatTurnResult(
    ChatMessage UserMessage,
    ChatMessage? AssistantMessage,
    GeminiChatResult ApiResult,
    string? MemoryNotice = null,
    AgentRunSnapshot? AgentRun = null);

/// <summary>
/// Coordinates Grail Chat across the AI brain cascade (Gemini primary -> Groq fast reserve -> OpenRouter free -> optional custom OpenAI-compatible),
/// hot provider/model switching, rich context (with intent routing reserved for quota-emergency mode),
/// 4-layer local memory with episodic compaction, policy-checked function calling, global kill switch,
/// SQLite persistence, and metadata-only audit logging.
/// </summary>
public sealed class ChatService(
    GeminiApiKeyStore keyStore,
    GeminiClient geminiClient,
    SqliteChatStore store,
    ToolRegistry? toolRegistry = null,
    int maxToolRounds = AgentDefaults.DefaultMaxSteps,
    PolicyEngine? policyEngine = null,
    GroqApiKeyStore? groqKeyStore = null,
    GroqClient? groqClient = null,
    ChatRoutingOptions? routingOptions = null,
    TimeSpan? perAttemptTimeout = null,
    BrainConfigStore? brainConfigStore = null,
    OpenAiCompatibleClient? openAiClient = null,
    MemoryService? memoryService = null,
    AgentConfigStore? agentConfigStore = null,
    AgentUndoService? undoService = null,
    SharedKillSwitchState? sharedKillSwitch = null,
    MaintenanceService? maintenanceService = null,
    SkillService? skillService = null,
    McpClientService? mcpClientService = null,
    PerceptionService? perceptionService = null,
    SafeAutonomyService? safeAutonomyService = null,
    CopilotEyesCoordinator? copilotEyesCoordinator = null,
    BrowserCopilotService? browserCopilotService = null,
    OsCopilotService? osCopilotService = null)
{
    public static readonly TimeSpan DefaultPerAttemptTimeout = TimeSpan.FromSeconds(30);
    private static readonly IReadOnlyDictionary<string, string> OpenRouterHeaders = new Dictionary<string, string>
    {
        ["HTTP-Referer"] = BrainDefaults.OpenRouterReferer,
        ["X-Title"] = BrainDefaults.OpenRouterTitle
    };

    private readonly GeminiApiKeyStore _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
    private readonly GeminiClient _geminiClient = geminiClient ?? throw new ArgumentNullException(nameof(geminiClient));
    private readonly SqliteChatStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ToolRegistry? _toolRegistry = toolRegistry;
    private readonly PolicyEngine _policyEngine = policyEngine ?? new PolicyEngine(new KillSwitch());
    private readonly GroqApiKeyStore? _groqKeyStore = groqKeyStore;
    private readonly GroqClient? _groqClient = groqClient;
    private readonly BrainConfigStore? _brainConfigStore = brainConfigStore;
    private readonly OpenAiCompatibleClient? _openAiClient = openAiClient;
    private readonly MemoryService? _memoryService = memoryService;
    private readonly AgentConfigStore? _agentConfigStore = agentConfigStore;
    private readonly AgentUndoService? _undoService = undoService;
    private readonly SharedKillSwitchState? _sharedKillSwitch = sharedKillSwitch;
    private readonly MaintenanceService? _maintenanceService = maintenanceService;
    private readonly SkillService? _skillService = skillService;
    private readonly McpClientService? _mcpClientService = mcpClientService;
    private readonly PerceptionService? _perceptionService = perceptionService;
    private readonly SafeAutonomyService? _safeAutonomyService = safeAutonomyService;
    private readonly CopilotEyesCoordinator? _copilotEyesCoordinator = copilotEyesCoordinator;
    private readonly BrowserCopilotService? _browserCopilotService = browserCopilotService;
    private readonly OsCopilotService? _osCopilotService = osCopilotService;
    private readonly ChatRoutingOptions _routingOptions = routingOptions ?? new ChatRoutingOptions();
    private readonly TimeSpan _perAttemptTimeout = perAttemptTimeout is { TotalMilliseconds: > 0 } t
        ? t
        : DefaultPerAttemptTimeout;
    private readonly int _maxToolRounds = maxToolRounds > 0
        ? maxToolRounds
        : throw new ArgumentOutOfRangeException(nameof(maxToolRounds), "maxToolRounds deve essere positivo.");

    private readonly Lock _runLock = new();
    private readonly ConcurrentDictionary<string, AgentPendingPlan> _pendingPlans = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeSubagentCts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _dismissedAgentRunIds = new(StringComparer.Ordinal);
    private CancellationTokenSource? _activeUserCancelCts;
    private AgentSettings? _inMemoryAgentSettings;
    private AgentRunSnapshot? _latestAgentRunSnapshot;

    public KillSwitch KillSwitch => _policyEngine.KillSwitch;
    public MemoryService? MemoryService => _memoryService;
    public AgentUndoService? UndoService => _undoService;
    public SkillService? SkillService => _skillService;
    public McpClientService? McpClientService => _mcpClientService;
    public CopilotEyesCoordinator? CopilotEyesCoordinator => _copilotEyesCoordinator;
    public IReadOnlyList<ProviderTokenUsageSummary> GetTokenUsageByProvider() => _store.GetTokenUsageByProvider();
    public BrowserCopilotService? BrowserCopilotService => _browserCopilotService;
    public OsCopilotService? OsCopilotService => _osCopilotService;
    public bool IsManualPlanMode { get; set; }
    public bool HasActiveRun { get { lock (_runLock) { return _activeUserCancelCts is not null; } } }
    public AgentRunSnapshot? LatestAgentRunSnapshot { get { lock (_runLock) { return _latestAgentRunSnapshot; } } }

    public event EventHandler<BrainSettings>? BrainSelectionChanged;
    public event EventHandler<AgentRunSnapshot>? AgentProgressChanged;

    public AgentSettings GetAgentSettings()
    {
        if (_agentConfigStore is not null)
        {
            return _agentConfigStore.Load();
        }

        if (_inMemoryAgentSettings is not null)
        {
            return _inMemoryAgentSettings;
        }

        return AgentSettings.Default with
        {
            MaxSteps = _maxToolRounds,
            AutoPlanForComplex = false
        };
    }

    public AgentSettings SetAgentSettings(AgentSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AgentSettings normalized = settings.Normalize();
        if (_agentConfigStore is not null)
        {
            normalized = _agentConfigStore.Save(normalized);
        }
        else
        {
            _inMemoryAgentSettings = normalized;
        }

        _store.RecordAgentAudit("config", "save_settings", "OK", normalized.MaxSteps, 0,
            $"timeout={normalized.TotalTimeoutSeconds}s,autoPlan={normalized.AutoPlanForComplex},progDisc={normalized.ProgressiveToolDiscoveryEnabled}");
        return normalized;
    }

    public AgentPendingPlan? GetPendingPlan(string conversationId) =>
        !string.IsNullOrWhiteSpace(conversationId) && _pendingPlans.TryGetValue(conversationId, out AgentPendingPlan? plan)
            ? plan
            : null;

    public bool CancelActiveRun()
    {
        lock (_runLock)
        {
            if (_activeUserCancelCts is null || _activeUserCancelCts.IsCancellationRequested)
            {
                return false;
            }

            _activeUserCancelCts.Cancel();
            return true;
        }
    }

    public bool CancelSubagent(string subagentId)
    {
        if (string.IsNullOrWhiteSpace(subagentId))
        {
            return false;
        }

        if (_activeSubagentCts.TryGetValue(subagentId.Trim(), out CancellationTokenSource? cts) && !cts.IsCancellationRequested)
        {
            try
            {
                cts.Cancel();
                return true;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        return false;
    }

    public bool CancelPendingPlan(string conversationId, string? planId = null)
    {
        if (string.IsNullOrWhiteSpace(conversationId) || !_pendingPlans.TryGetValue(conversationId, out AgentPendingPlan? plan))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(planId) && !string.Equals(plan.PlanId, planId, StringComparison.Ordinal))
        {
            return false;
        }

        if (!_pendingPlans.TryRemove(conversationId, out _))
        {
            return false;
        }

        var cancelledSnapshot = new AgentRunSnapshot(
            RunId: plan.PlanId,
            ConversationId: conversationId,
            Mode: AgentRunMode.PlanModeReadOnly,
            Status: AgentRunStatus.CancelledByUser,
            StepCount: 0,
            MaxSteps: GetAgentSettings().MaxSteps,
            ElapsedMs: 0,
            Steps: [],
            Summary: new AgentRunSummary([], ["Piano annullato prima di qualsiasi modifica."], "Piano annullato."),
            StatusMessage: "Piano annullato dall'utente. Nessuna modifica eseguita.");
        PublishAgentSnapshot(cancelledSnapshot);
        _store.RecordAgentAudit(plan.PlanId, "plan_decision", "CancelledByUser", 0, 0, "UserCancelledPlan");
        return true;
    }

    public Task<ChatTurnResult> ApprovePendingPlanAsync(
        string conversationId,
        string? planId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(conversationId) || !_pendingPlans.TryGetValue(conversationId, out AgentPendingPlan? plan))
        {
            throw new InvalidOperationException("Nessun piano in attesa di approvazione per questa conversazione.");
        }

        if (!string.IsNullOrWhiteSpace(planId) && !string.Equals(plan.PlanId, planId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Il piano indicato non è più attivo.");
        }

        _pendingPlans.TryRemove(conversationId, out _);
        _store.RecordAgentAudit(plan.PlanId, "plan_decision", "Approved", 0, 0, "UserApprovedPlan");

        string approvedPrompt =
            $"Piano approvato dall'utente. Esegui la richiesta seguente passo dopo passo, " +
            $"verificando l'esito finale e rispettando i blocchi di sicurezza:\n\n" +
            $"Richiesta originale: {plan.OriginalUserMessage}\n\n" +
            $"Piano approvato:\n{plan.PlanText}";

        return SendMessageCoreAsync(
            conversationId,
            approvedPrompt,
            new ChatSendOptions(PlanModeOverride: false, SkipAutoPlan: true, ExplicitSkillSlug: plan.ExplicitSkillSlug),
            forcedMode: AgentRunMode.PlanApprovedExecution,
            displayUserMessage: "Approvo il piano. Procedi.",
            cancellationToken);
    }

    public Task<ChatTurnResult> ModifyPendingPlanAsync(
        string conversationId,
        string feedback,
        string? planId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(feedback))
        {
            throw new ArgumentException("Inserisci come vuoi modificare il piano.", nameof(feedback));
        }

        if (string.IsNullOrWhiteSpace(conversationId) || !_pendingPlans.TryGetValue(conversationId, out AgentPendingPlan? plan))
        {
            throw new InvalidOperationException("Nessun piano in attesa di approvazione per questa conversazione.");
        }

        if (!string.IsNullOrWhiteSpace(planId) && !string.Equals(plan.PlanId, planId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Il piano indicato non è più attivo.");
        }

        _pendingPlans.TryRemove(conversationId, out _);
        _store.RecordAgentAudit(plan.PlanId, "plan_decision", "ModifyRequested", 0, 0, "UserRequestedPlanEdit");

        string revisedPrompt =
            $"L'utente ha chiesto di modificare il piano precedente. Resta in sola lettura e proponi un piano aggiornato.\n\n" +
            $"Richiesta originale: {plan.OriginalUserMessage}\n\n" +
            $"Piano precedente:\n{plan.PlanText}\n\n" +
            $"Modifiche richieste dall'utente: {feedback.Trim()}";

        return SendMessageCoreAsync(
            conversationId,
            revisedPrompt,
            new ChatSendOptions(PlanModeOverride: true, SkipAutoPlan: true, ExplicitSkillSlug: plan.ExplicitSkillSlug),
            forcedMode: AgentRunMode.PlanModeReadOnly,
            displayUserMessage: $"Modifica piano: {feedback.Trim()}",
            cancellationToken,
            originalUserMessageForPlan: plan.OriginalUserMessage);
    }

    public async Task<AgentUndoResult> UndoLatestAgentActionAsync(string? runId = null, CancellationToken cancellationToken = default)
    {
        if (_undoService is null)
        {
            return new AgentUndoResult(false, string.Empty, 0, 0, 0, "Servizio ripristino non inizializzato.");
        }

        if (IsAnyKillSwitchEngaged())
        {
            return new AgentUndoResult(false, runId ?? string.Empty, 0, 0, 0, "Ripristino bloccato dallo Stop emergenza.");
        }

        AgentUndoResult result = string.IsNullOrWhiteSpace(runId)
            ? await _undoService.UndoLatestRunAsync(cancellationToken).ConfigureAwait(false)
            : await _undoService.UndoRunAsync(runId, cancellationToken).ConfigureAwait(false);

        AgentRunSnapshot? latest = LatestAgentRunSnapshot;
        if (latest is not null && string.Equals(latest.RunId, result.RunId, StringComparison.Ordinal))
        {
            PublishAgentSnapshot(latest with
            {
                CanUndo = _undoService.GetLatestUndoableRunId() is not null,
                StatusMessage = result.Message
            });
        }

        return result;
    }

    private bool IsAnyKillSwitchEngaged() =>
        _policyEngine.KillSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private async Task<string?> TryHandleMaintenanceSlashCommandAsync(string content, CancellationToken ct)
    {
        if (_maintenanceService is null || string.IsNullOrWhiteSpace(content)) return null;
        string trimmed = content.Trim();
        if (trimmed.Equals("/health", StringComparison.OrdinalIgnoreCase))
        {
            PcHealthReport report = await _maintenanceService.GetHealthReportAsync(ct).ConfigureAwait(false);
            return MaintenanceService.FormatHealthReportMarkdown(report);
        }

        if (trimmed.Equals("/disk", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("/disk ", StringComparison.OrdinalIgnoreCase))
        {
            string? arg = trimmed.Length > 5 ? trimmed[5..].Trim() : null;
            DiskUsageResult disk = _maintenanceService.AnalyzeDiskUsage(arg);
            return MaintenanceService.FormatDiskUsageMarkdown(disk);
        }

        if (trimmed.Equals("/clean", StringComparison.OrdinalIgnoreCase))
        {
            CleanScanResult scan = _maintenanceService.ScanCleanableFiles();
            if (!scan.IsSuccess) return $"Impossibile cercare file temporanei: {scan.ErrorMessage}";
            if (scan.Items.Count == 0) return "**Pulizia PC**: nessun file temporaneo vecchio da spostare in quarantena.";
            double mb = Math.Round(scan.TotalBytes / (1024.0 * 1024.0), 2);
            return $"**Pulizia PC (solo anteprima)**\nTrovati **{scan.Items.Count} file temporanei** (~{mb} MB) che posso spostare nella quarantena ripristinabile. Chiedimi pure di pulirli: li sposto subito in quarantena, senza conferma.";
        }

        return null;
    }

    public void DismissAgentRun(string? runId)
    {
        if (string.IsNullOrWhiteSpace(runId))
        {
            return;
        }

        string cleanId = runId.Trim();
        if (_dismissedAgentRunIds.Count >= 200)
        {
            _dismissedAgentRunIds.Clear();
        }

        _dismissedAgentRunIds[cleanId] = 0;
        lock (_runLock)
        {
            if (_latestAgentRunSnapshot is not null &&
                string.Equals(_latestAgentRunSnapshot.RunId, cleanId, StringComparison.Ordinal) &&
                _latestAgentRunSnapshot.Status is not AgentRunStatus.Running and not AgentRunStatus.AwaitingPlanApproval)
            {
                _latestAgentRunSnapshot = null;
            }
        }
    }

    public bool IsAgentRunDismissed(string? runId) =>
        !string.IsNullOrWhiteSpace(runId) && _dismissedAgentRunIds.ContainsKey(runId.Trim());

    public IReadOnlyList<SlashCommandItem> GetAvailableSlashCommands() =>
        SlashCommandCatalog.BuildCatalog(_skillService?.GetActiveSkills());

    public bool RenameConversation(string conversationId, string newTitle) =>
        _store.UpdateConversationTitle(conversationId, newTitle);

    public bool DeleteConversation(string conversationId)
    {
        if (string.IsNullOrWhiteSpace(conversationId))
        {
            return false;
        }

        _pendingPlans.TryRemove(conversationId, out _);
        lock (_runLock)
        {
            if (_latestAgentRunSnapshot is not null &&
                string.Equals(_latestAgentRunSnapshot.ConversationId, conversationId, StringComparison.Ordinal))
            {
                _latestAgentRunSnapshot = null;
            }
        }

        return _store.DeleteConversation(conversationId);
    }

    private void PublishAgentSnapshot(AgentRunSnapshot snapshot)
    {
        bool isTerminal = snapshot.Status is not AgentRunStatus.Running and not AgentRunStatus.AwaitingPlanApproval;
        if (isTerminal && IsAgentRunDismissed(snapshot.RunId))
        {
            return;
        }

        lock (_runLock)
        {
            _latestAgentRunSnapshot = snapshot;
        }

        AgentProgressChanged?.Invoke(this, snapshot);
    }

    public BrainSettings GetBrainSettings() =>
        _brainConfigStore?.LoadSettings() ?? BrainSettings.Default;

    public BrainSettings SetBrainSelection(AiProviderMode mode, string? modelOverride = null, bool? emergencyQuotaMode = null)
    {
        if (_brainConfigStore is null)
        {
            return BrainSettings.Default;
        }

        BrainSettings current = _brainConfigStore.LoadSettings();
        BrainSettings updated = _brainConfigStore.SaveSettings(current with
        {
            ActiveProviderMode = mode,
            SelectedModelOverride = modelOverride,
            EmergencyQuotaMode = emergencyQuotaMode ?? current.EmergencyQuotaMode
        });

        _store.AppendAuditEntry("brain_switch", $"{updated.ActiveProviderMode}/{updated.SelectedModelOverride ?? "default"}", true, null, GeminiConnectionErrorKind.None);
        BrainSelectionChanged?.Invoke(this, updated);
        return updated;
    }

    public ChatConversation EnsureActiveConversation() =>
        _store.GetLatestConversation() ?? _store.CreateConversation();

    public ChatConversation StartNewConversation(string? title = null) =>
        _store.CreateConversation(title);

    public IReadOnlyList<ChatConversation> GetConversations(int limit = 50) =>
        _store.GetConversations(limit);

    public ChatConversation? GetConversation(string conversationId) =>
        _store.GetConversation(conversationId);

    public IReadOnlyList<ChatMessage> GetMessages(string conversationId) =>
        _store.GetMessages(conversationId);

    public IReadOnlyList<ApiAuditEntry> GetRecentAuditEntries(int limit = 20) =>
        _store.GetRecentAuditEntries(limit);

    public IReadOnlyList<ToolAuditEntry> GetRecentToolAuditEntries(int limit = 20) =>
        _store.GetRecentToolAuditEntries(limit);

    public IReadOnlyList<PolicyAuditEntry> GetRecentPolicyAuditEntries(int limit = 20) =>
        _store.GetRecentPolicyAuditEntries(limit);

    public IReadOnlyList<ChatRoutingAuditEntry> GetRecentChatRoutingAuditEntries(int limit = 20) =>
        _store.GetRecentChatRoutingAuditEntries(limit);

    public bool EngageKillSwitch()
    {
        bool changed = _policyEngine.KillSwitch.Engage();
        if (changed)
        {
            _store.AppendPolicyAuditEntry(
                conversationId: null,
                toolName: "global_kill_switch",
                riskLevel: ToolRiskLevel.DestructiveOrAdmin,
                decision: "KillSwitchEngaged",
                reasonCode: "UserOrHotkeyTriggered");
        }

        return changed;
    }

    public bool ResetKillSwitch()
    {
        bool changed = _policyEngine.KillSwitch.Reset();
        if (changed)
        {
            _store.AppendPolicyAuditEntry(
                conversationId: null,
                toolName: "global_kill_switch",
                riskLevel: ToolRiskLevel.DestructiveOrAdmin,
                decision: "KillSwitchReset",
                reasonCode: "UserReset");
        }

        return changed;
    }

    public void RecordPolicyEvent(string toolName, ToolRiskLevel riskLevel, string decision, string reasonCode) =>
        _store.AppendPolicyAuditEntry(
            conversationId: null,
            toolName: toolName,
            riskLevel: riskLevel,
            decision: decision,
            reasonCode: reasonCode);

    public async Task<GeminiConnectionResult> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        string model = _keyStore.ResolveModel();
        if (_policyEngine.KillSwitch.IsEngaged)
        {
            _store.AppendPolicyAuditEntry(null, "connection_test", ToolRiskLevel.ReadOnly, nameof(PolicyDecision.DeniedKillSwitch), "KillSwitchActive");
            return new GeminiConnectionResult(false, model, "Operazione bloccata dal kill switch globale.", GeminiConnectionErrorKind.ApiError);
        }

        ApiKeyResolution resolution;
        try
        {
            resolution = _keyStore.ResolveApiKey();
        }
        catch (InvalidOperationException ex)
        {
            _store.AppendAuditEntry("connection_test", model, isSuccess: false, httpStatusCode: null, GeminiConnectionErrorKind.ApiError);
            return new GeminiConnectionResult(false, model, ex.Message, GeminiConnectionErrorKind.ApiError);
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _policyEngine.KillSwitch.Token);
        try
        {
            GeminiConnectionResult result = await _geminiClient
                .TestConnectionAsync(resolution.ApiKey, model, linkedCts.Token)
                .ConfigureAwait(false);

            _store.AppendAuditEntry("connection_test", result.Model, result.IsSuccess, result.HttpStatusCode, result.ErrorKind);
            return result;
        }
        catch (OperationCanceledException) when (_policyEngine.KillSwitch.IsEngaged && !cancellationToken.IsCancellationRequested)
        {
            _store.AppendPolicyAuditEntry(null, "connection_test", ToolRiskLevel.ReadOnly, nameof(PolicyDecision.DeniedKillSwitch), "KillSwitchCancelledInFlight");
            return new GeminiConnectionResult(false, model, "Test connessione interrotto dal kill switch globale.", GeminiConnectionErrorKind.ApiError);
        }
    }

    public async Task<GeminiConnectionResult> TestGroqConnectionAsync(CancellationToken cancellationToken = default)
    {
        string model = _groqKeyStore?.ResolveModel() ?? GroqApiKeyStore.DefaultModel;
        if (_groqKeyStore is null || _groqClient is null)
        {
            return new GeminiConnectionResult(false, model, "Provider Groq non inizializzato.", GeminiConnectionErrorKind.ApiError);
        }

        if (_policyEngine.KillSwitch.IsEngaged)
        {
            _store.AppendPolicyAuditEntry(null, "groq_connection_test", ToolRiskLevel.ReadOnly, nameof(PolicyDecision.DeniedKillSwitch), "KillSwitchActive");
            return new GeminiConnectionResult(false, model, "Operazione bloccata dallo Stop emergenza.", GeminiConnectionErrorKind.ApiError);
        }

        ApiKeyResolution resolution;
        try
        {
            resolution = _groqKeyStore.ResolveApiKey();
        }
        catch (InvalidOperationException ex)
        {
            _store.AppendAuditEntry("groq_connection_test", $"groq/{model}", isSuccess: false, httpStatusCode: null, GeminiConnectionErrorKind.ApiError);
            return new GeminiConnectionResult(false, model, ex.Message, GeminiConnectionErrorKind.ApiError);
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _policyEngine.KillSwitch.Token);
        try
        {
            GeminiConnectionResult result = await _groqClient
                .TestConnectionAsync(resolution.ApiKey, model, linkedCts.Token)
                .ConfigureAwait(false);

            _store.AppendAuditEntry("groq_connection_test", $"groq/{result.Model}", result.IsSuccess, result.HttpStatusCode, result.ErrorKind);
            return result;
        }
        catch (OperationCanceledException) when (_policyEngine.KillSwitch.IsEngaged && !cancellationToken.IsCancellationRequested)
        {
            _store.AppendPolicyAuditEntry(null, "groq_connection_test", ToolRiskLevel.ReadOnly, nameof(PolicyDecision.DeniedKillSwitch), "KillSwitchCancelledInFlight");
            return new GeminiConnectionResult(false, model, "Test connessione Groq interrotto dallo Stop emergenza.", GeminiConnectionErrorKind.ApiError);
        }
    }

    public async Task<GeminiConnectionResult> TestOpenRouterConnectionAsync(CancellationToken cancellationToken = default)
    {
        string model = _brainConfigStore?.ResolveOpenRouterModel() ?? BrainDefaults.DefaultOpenRouterModel;
        if (_brainConfigStore is null || _openAiClient is null)
        {
            return new GeminiConnectionResult(false, model, "Provider OpenRouter non inizializzato.", GeminiConnectionErrorKind.ApiError);
        }

        if (_policyEngine.KillSwitch.IsEngaged)
        {
            _store.AppendPolicyAuditEntry(null, "openrouter_connection_test", ToolRiskLevel.ReadOnly, nameof(PolicyDecision.DeniedKillSwitch), "KillSwitchActive");
            return new GeminiConnectionResult(false, model, "Operazione bloccata dallo Stop emergenza.", GeminiConnectionErrorKind.ApiError);
        }

        ApiKeyResolution resolution;
        try
        {
            resolution = _brainConfigStore.ResolveOpenRouterApiKey();
        }
        catch (InvalidOperationException ex)
        {
            _store.AppendAuditEntry("openrouter_connection_test", $"openrouter/{model}", false, null, GeminiConnectionErrorKind.ApiError);
            return new GeminiConnectionResult(false, model, ex.Message, GeminiConnectionErrorKind.ApiError);
        }

        var endpoint = new Uri(BrainDefaults.OpenRouterBaseUrl + "/chat/completions");
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _policyEngine.KillSwitch.Token);
        try
        {
            GeminiConnectionResult result = await _openAiClient
                .TestConnectionAsync(endpoint, "OpenRouter", resolution.ApiKey, model, requireApiKey: true, OpenRouterHeaders, linkedCts.Token)
                .ConfigureAwait(false);
            _store.AppendAuditEntry("openrouter_connection_test", $"openrouter/{result.Model}", result.IsSuccess, result.HttpStatusCode, result.ErrorKind);
            return result;
        }
        catch (OperationCanceledException) when (_policyEngine.KillSwitch.IsEngaged && !cancellationToken.IsCancellationRequested)
        {
            _store.AppendPolicyAuditEntry(null, "openrouter_connection_test", ToolRiskLevel.ReadOnly, nameof(PolicyDecision.DeniedKillSwitch), "KillSwitchCancelledInFlight");
            return new GeminiConnectionResult(false, model, "Test connessione OpenRouter interrotto dallo Stop emergenza.", GeminiConnectionErrorKind.ApiError);
        }
    }

    public async Task<GeminiConnectionResult> TestCustomProviderConnectionAsync(CancellationToken cancellationToken = default)
    {
        if (_brainConfigStore is null || _openAiClient is null)
        {
            return new GeminiConnectionResult(false, string.Empty, "Provider personalizzato non inizializzato.", GeminiConnectionErrorKind.ApiError);
        }

        CustomProviderSettings custom = _brainConfigStore.LoadSettings().CustomProvider ?? new CustomProviderSettings();
        if (_policyEngine.KillSwitch.IsEngaged)
        {
            _store.AppendPolicyAuditEntry(null, "custom_connection_test", ToolRiskLevel.ReadOnly, nameof(PolicyDecision.DeniedKillSwitch), "KillSwitchActive");
            return new GeminiConnectionResult(false, custom.Model, "Operazione bloccata dallo Stop emergenza.", GeminiConnectionErrorKind.ApiError);
        }

        if (!BrainUrlValidator.TryNormalizeChatCompletionsEndpoint(custom.BaseUrl, out Uri? endpoint, out bool isLoopback, out string? urlError))
        {
            return new GeminiConnectionResult(false, custom.Model, urlError ?? "URL non valido.", GeminiConnectionErrorKind.InvalidRequest);
        }

        ApiKeyResolution resolution;
        try
        {
            resolution = _brainConfigStore.ResolveCustomApiKey();
        }
        catch (InvalidOperationException ex)
        {
            _store.AppendAuditEntry("custom_connection_test", $"custom/{custom.Model}", false, null, GeminiConnectionErrorKind.ApiError);
            return new GeminiConnectionResult(false, custom.Model, ex.Message, GeminiConnectionErrorKind.ApiError);
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _policyEngine.KillSwitch.Token);
        try
        {
            GeminiConnectionResult result = await _openAiClient
                .TestConnectionAsync(endpoint!, custom.Name, resolution.ApiKey, custom.Model, requireApiKey: !isLoopback, extraHeaders: null, linkedCts.Token)
                .ConfigureAwait(false);
            _store.AppendAuditEntry("custom_connection_test", $"custom/{result.Model}", result.IsSuccess, result.HttpStatusCode, result.ErrorKind);
            return result;
        }
        catch (OperationCanceledException) when (_policyEngine.KillSwitch.IsEngaged && !cancellationToken.IsCancellationRequested)
        {
            _store.AppendPolicyAuditEntry(null, "custom_connection_test", ToolRiskLevel.ReadOnly, nameof(PolicyDecision.DeniedKillSwitch), "KillSwitchCancelledInFlight");
            return new GeminiConnectionResult(false, custom.Model, $"Test connessione {custom.Name} interrotto dallo Stop emergenza.", GeminiConnectionErrorKind.ApiError);
        }
    }

    public Task<ChatTurnResult> SendMessageAsync(
        string conversationId,
        string userMessage,
        CancellationToken cancellationToken = default) =>
        SendMessageCoreAsync(conversationId, userMessage, options: null, forcedMode: null, displayUserMessage: null, cancellationToken);

    public Task<ChatTurnResult> SendMessageAsync(
        string conversationId,
        string userMessage,
        ChatSendOptions? options,
        CancellationToken cancellationToken = default) =>
        SendMessageCoreAsync(conversationId, userMessage, options, forcedMode: null, displayUserMessage: null, cancellationToken);

    private async Task<ChatTurnResult> SendMessageCoreAsync(
        string conversationId,
        string userMessage,
        ChatSendOptions? options,
        AgentRunMode? forcedMode,
        string? displayUserMessage,
        CancellationToken cancellationToken,
        string? originalUserMessageForPlan = null)
    {
        if (string.IsNullOrWhiteSpace(conversationId))
        {
            throw new ArgumentException("Conversation ID obbligatorio.", nameof(conversationId));
        }

        if (string.IsNullOrWhiteSpace(userMessage))
        {
            throw new ArgumentException("Il messaggio utente non può essere vuoto.", nameof(userMessage));
        }

        ChatConversation conversation = _store.GetConversation(conversationId)
            ?? throw new InvalidOperationException("Conversazione non trovata nello storico locale.");

        string storedText = string.IsNullOrWhiteSpace(displayUserMessage) ? userMessage : displayUserMessage;
        IReadOnlyList<ChatMessage> priorMessages = _store.GetMessages(conversation.Id);
        ChatMessage savedUserMessage = _store.AddMessage(conversation.Id, "user", storedText);
        if (string.Equals(conversation.Title, "Nuova chat", StringComparison.OrdinalIgnoreCase))
        {
            string autoTitle = BuildConversationTitle(savedUserMessage.Content);
            if (!string.IsNullOrWhiteSpace(autoTitle))
            {
                _store.UpdateConversationTitle(conversation.Id, autoTitle);
            }
        }

        string defaultModelLabel = _keyStore.ResolveModel();

        if (IsAnyKillSwitchEngaged())
        {
            _store.AppendPolicyAuditEntry(
                conversation.Id,
                "chat_turn",
                ToolRiskLevel.ReadOnly,
                nameof(PolicyDecision.DeniedKillSwitch),
                "KillSwitchActive");
            var blocked = new GeminiChatResult(
                false,
                defaultModelLabel,
                "Kill switch globale attivo: agente fermo. Ripristina l'agente per continuare.",
                GeminiConnectionErrorKind.ApiError);
            return new ChatTurnResult(savedUserMessage, null, blocked);
        }

        // Task 77: skill da slash = istruzioni complete caricate da Grail nel prompt
        // del turno (anche emergency quota), mai dipendenti da load_skill opzionale.
        // Fail-closed: skill non attiva/modificata/bloccata => esito dichiarato, niente
        // risposta generica fingendo di averla caricata.
        string? explicitSkillPromptBlock = null;
        if (!string.IsNullOrWhiteSpace(options?.ExplicitSkillSlug))
        {
            string explicitSlug = options!.ExplicitSkillSlug!.Trim();
            SkillLoadResult? loadedSkill = _skillService?.LoadEnabledSkillForAgent(explicitSlug);
            explicitSkillPromptBlock = loadedSkill is null
                ? null
                : SkillService.BuildExplicitSkillPromptBlock(loadedSkill);
            if (explicitSkillPromptBlock is null)
            {
                string reason = loadedSkill?.ErrorMessage
                    ?? $"Skill '{explicitSlug}' non disponibile su questo PC.";
                string replyText = $"Non posso usare la skill `/{explicitSlug}`: {reason} " +
                    "Controlla in Strumenti → Skill che sia attiva e revisionata, poi riprova.";
                ChatMessage skillErrMsg = _store.AddMessage(conversation.Id, "model", replyText, "Grail · Skill");
                var skillErrApi = new GeminiChatResult(false, "Grail · Skill", replyText, GeminiConnectionErrorKind.ApiError, ReplyText: replyText);
                return new ChatTurnResult(savedUserMessage, skillErrMsg, skillErrApi);
            }
        }

        ChatIntentClassification classification = ChatIntentRouter.Classify(userMessage);

        // Instant read-only maintenance slash commands (/disk, /health, /clean).
        if (forcedMode is null && explicitSkillPromptBlock is null && _maintenanceService is not null)
        {
            string? slashReply = await TryHandleMaintenanceSlashCommandAsync(savedUserMessage.Content, cancellationToken).ConfigureAwait(false);
            if (slashReply is not null)
            {
                ChatMessage slashMsg = _store.AddMessage(conversation.Id, "model", slashReply, "Grail · Manutenzione");
                var slashApi = new GeminiChatResult(true, "Grail · Manutenzione", slashReply, GeminiConnectionErrorKind.None, ReplyText: slashReply);
                return new ChatTurnResult(savedUserMessage, slashMsg, slashApi);
            }
        }

        // Safe autonomy conversational config & diagnostics: deterministic zero-LLM with preview + confirmation.
        ConversationalConfigResult? autonomyResult = forcedMode is null && explicitSkillPromptBlock is null && _safeAutonomyService is not null
            ? await _safeAutonomyService.TryHandleChatMessageAsync(conversation.Id, savedUserMessage.Content, cancellationToken).ConfigureAwait(false)
            : null;
        if (autonomyResult is { Matched: true })
        {
            string replyText = autonomyResult.UserReply ?? "Operazione completata.";
            string badge = string.IsNullOrWhiteSpace(autonomyResult.BadgeLabel) ? "Grail · Autonomia" : autonomyResult.BadgeLabel;
            ChatMessage autoMsg = _store.AddMessage(conversation.Id, "model", replyText, badge);
            var autoApi = new GeminiChatResult(true, badge, replyText, GeminiConnectionErrorKind.None, ReplyText: replyText);
            return new ChatTurnResult(savedUserMessage, autoMsg, autoApi);
        }

        // Local reminders: handle explicit "ricordami..." / "remind me..." before memory or AI provider calls.
        ReminderChatResult? reminderResult = forcedMode is null && explicitSkillPromptBlock is null
            ? _perceptionService?.TryHandleReminderInChat(savedUserMessage.Content)
            : null;
        if (reminderResult is { Matched: true })
        {
            string replyText = reminderResult.UserReply
                ?? (reminderResult.RefusedForSecret
                    ? "Per sicurezza non salvo dati sensibili nei promemoria."
                    : "Promemoria salvato.");
            ChatMessage remMsg = _store.AddMessage(conversation.Id, "model", replyText, "Grail · Promemoria");
            var remApi = new GeminiChatResult(true, "Grail · Promemoria", replyText, GeminiConnectionErrorKind.None, ReplyText: replyText);
            return new ChatTurnResult(savedUserMessage, remMsg, remApi);
        }

        // Layer 2 memory: handle explicit "ricordati..." requests before calling any AI provider.
        MemoryRememberResult? rememberResult = forcedMode is null && explicitSkillPromptBlock is null
            ? _memoryService?.TryHandleRememberInChat(savedUserMessage.Content)
            : null;
        if (rememberResult is { RefusedForSecret: true })
        {
            string refusalText = rememberResult.UserNotice
                ?? "Per sicurezza non salvo password, chiavi API, token o dati sensibili nella memoria.";
            ChatMessage refusalMsg = _store.AddMessage(conversation.Id, "model", refusalText, "Grail · Memoria");
            var refusalApi = new GeminiChatResult(true, "Grail · Memoria", refusalText, GeminiConnectionErrorKind.None, ReplyText: refusalText);
            return new ChatTurnResult(savedUserMessage, refusalMsg, refusalApi, rememberResult.UserNotice);
        }

        // Browser Co-pilot natural-language commands ("Grail, compila questa pagina", "conferma compilazione", etc.).
        if (forcedMode is null && explicitSkillPromptBlock is null && _browserCopilotService is not null)
        {
            string? browserReply = await _browserCopilotService
                .TryHandleChatCommandAsync(savedUserMessage.Content, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(browserReply))
            {
                ChatMessage browserMsg = _store.AddMessage(conversation.Id, "model", browserReply, "Grail · Browser co-pilota");
                var browserApi = new GeminiChatResult(true, "Grail · Browser co-pilota", browserReply, GeminiConnectionErrorKind.None, ReplyText: browserReply);
                return new ChatTurnResult(savedUserMessage, browserMsg, browserApi);
            }
        }

        // Copilot Eyes natural-language screen commands ("cosa sto guardando?", "vedi lo schermo?", "riassumi questa pagina", "dove clicco per...?").
        string? onDemandScreenContextBlock = null;
        ScreenCommandMatch detectedScreenCmd = new(ScreenCommandKind.None, null);
        CopilotOnDemandContextResult? onDemandScreenResult = null;
        if (forcedMode is null && explicitSkillPromptBlock is null && _copilotEyesCoordinator is not null)
        {
            detectedScreenCmd = ScreenContextCommandDetector.Detect(savedUserMessage.Content);
            if (detectedScreenCmd.Kind != ScreenCommandKind.None)
            {
                if (_copilotEyesCoordinator.State == CopilotEyesState.BlockedByKillSwitch)
                {
                    string ksText = "Gli Occhi co-pilota sono bloccati dallo Stop emergenza attivo.";
                    ChatMessage ksMsg = _store.AddMessage(conversation.Id, "model", ksText, "Grail · Occhi co-pilota");
                    var ksApi = new GeminiChatResult(true, "Grail · Occhi co-pilota", ksText, GeminiConnectionErrorKind.None, ReplyText: ksText);
                    return new ChatTurnResult(savedUserMessage, ksMsg, ksApi);
                }

                if (_copilotEyesCoordinator.State == CopilotEyesState.PausedPrivacy)
                {
                    string pauseText = "Pausa privacy attiva: in questo momento sullo schermo è rilevato un campo o una finestra sensibile (password, carta, codice o accesso). Non leggo il contenuto né catturo schermate finché non torni su una finestra normale.";
                    ChatMessage pauseMsg = _store.AddMessage(conversation.Id, "model", pauseText, "Grail · Occhi co-pilota");
                    var pauseApi = new GeminiChatResult(true, "Grail · Occhi co-pilota", pauseText, GeminiConnectionErrorKind.None, ReplyText: pauseText);
                    return new ChatTurnResult(savedUserMessage, pauseMsg, pauseApi);
                }

                if (!_copilotEyesCoordinator.Settings.Enabled)
                {
                    string offText = "Gli **Occhi co-pilota** sono spenti di default per tutelare la tua privacy.\n\nPuoi attivarli quando vuoi in **Impostazioni → Occhi co-pilota** (oppure dal menu dell'icona nella barra di sistema) e poi ripetermi la domanda.";
                    ChatMessage offMsg = _store.AddMessage(conversation.Id, "model", offText, "Grail · Occhi co-pilota");
                    var offApi = new GeminiChatResult(true, "Grail · Occhi co-pilota", offText, GeminiConnectionErrorKind.None, ReplyText: offText);
                    return new ChatTurnResult(savedUserMessage, offMsg, offApi);
                }

                bool needVisibleText = detectedScreenCmd.Kind is ScreenCommandKind.SummarizePage or ScreenCommandKind.DescribeCurrentView;
                bool allowVision = detectedScreenCmd.Kind == ScreenCommandKind.SummarizePage;
                onDemandScreenResult = await _copilotEyesCoordinator
                    .ReadScreenContextOnDemandAsync(needVisibleText, allowVision, savedUserMessage.Content, cancellationToken)
                    .ConfigureAwait(false);

                if (onDemandScreenResult.State == CopilotEyesState.PausedPrivacy)
                {
                    ChatMessage privMsg = _store.AddMessage(conversation.Id, "model", onDemandScreenResult.Message, "Grail · Occhi co-pilota");
                    var privApi = new GeminiChatResult(true, "Grail · Occhi co-pilota", onDemandScreenResult.Message, GeminiConnectionErrorKind.None, ReplyText: onDemandScreenResult.Message);
                    return new ChatTurnResult(savedUserMessage, privMsg, privApi);
                }

                if (!onDemandScreenResult.IsSuccess || onDemandScreenResult.Context is null)
                {
                    string honestReply = CopilotEyesCoordinator.FormatDeterministicScreenReply(detectedScreenCmd, onDemandScreenResult);
                    ChatMessage errEyesMsg = _store.AddMessage(conversation.Id, "model", honestReply, "Grail · Occhi co-pilota");
                    var errEyesApi = new GeminiChatResult(true, "Grail · Occhi co-pilota", honestReply, GeminiConnectionErrorKind.None, ReplyText: honestReply);
                    return new ChatTurnResult(savedUserMessage, errEyesMsg, errEyesApi);
                }

                onDemandScreenContextBlock = CopilotEyesCoordinator.FormatScreenCommandPromptContext(detectedScreenCmd, onDemandScreenResult);
            }
        }

        // Clear any stale pending plan when starting a brand-new user turn (unless approving/modifying).
        if (forcedMode is null)
        {
            _pendingPlans.TryRemove(conversation.Id, out _);
        }

        BrainSettings brainSettings = GetBrainSettings();
        AgentSettings agentSettings = GetAgentSettings();
        int maxSteps = Math.Clamp(options?.MaxStepsOverride ?? agentSettings.MaxSteps, AgentDefaults.MinMaxSteps, AgentDefaults.MaxMaxSteps);
        bool isBrowserWork = (classification.Categories & ChatToolCategory.Web) != 0;
        TimeSpan totalTimeout = options?.TotalTimeoutOverride is { TotalMilliseconds: > 0 } customTimeout
            ? customTimeout
            : agentSettings.TotalTimeout;

        bool manualPlan = options?.PlanModeOverride ?? IsManualPlanMode;
        bool autoPlanEnabled = !(options?.SkipAutoPlan ?? false) && agentSettings.AutoPlanForComplex && options?.PlanModeOverride != false;
        AgentRunMode runMode;
        string planReason = string.Empty;
        if (forcedMode.HasValue)
        {
            runMode = forcedMode.Value;
        }
        else if (AgentPlanDetector.RequiresPlanMode(userMessage, classification, manualPlan, autoPlanEnabled, out planReason))
        {
            runMode = AgentRunMode.PlanModeReadOnly;
        }
        else
        {
            runMode = AgentRunMode.Normal;
        }

        var runState = new AgentRunState(
            RunId: Guid.NewGuid().ToString("N")[..12],
            ConversationId: conversation.Id,
            Mode: runMode,
            MaxSteps: maxSteps,
            TotalTimeout: totalTimeout,
            AgentSettings: agentSettings,
            PlanReason: planReason)
        {
            ScreenContextPromptBlock = onDemandScreenContextBlock,
            ExplicitSkillPromptBlock = explicitSkillPromptBlock,
            ExplicitSkillSlug = string.IsNullOrWhiteSpace(options?.ExplicitSkillSlug) ? null : options!.ExplicitSkillSlug!.Trim(),
            IsRemoteExecution = options?.IsRemoteExecution ?? false,
            IsAwayExecution = options?.IsAwayExecution ?? false
        };

        using var userCancelCts = new CancellationTokenSource();
        // Nessun limite agentico di secondi sul browser: stop utente e kill switch restano attivi.
        using var timeoutCts = isBrowserWork ? new CancellationTokenSource() : new CancellationTokenSource(totalTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _policyEngine.KillSwitch.Token,
            userCancelCts.Token,
            timeoutCts.Token);

        lock (_runLock)
        {
            _activeUserCancelCts = userCancelCts;
        }

        ChatMessage effectivePromptMessage = string.Equals(storedText, userMessage, StringComparison.Ordinal)
            ? savedUserMessage
            : savedUserMessage with { Content = userMessage };

        bool useBrainCascade = _groqClient is not null || _openAiClient is not null || _brainConfigStore is not null;

        LoadSkillTool? loadSkillTool = _skillService is not null && _skillService.GetActiveSkills().Count > 0
            ? new LoadSkillTool(_skillService)
            : null;
        runState.LoadSkillTool = loadSkillTool;

        IReadOnlyList<ToolDefinition> mcpTools = _mcpClientService?.GetActiveToolDefinitions() ?? [];
        bool hasAnyBaseTool = (_toolRegistry?.Definitions.Count ?? 0) > 0 || mcpTools.Count > 0;
        RunSubagentsTool? runSubagentsTool = agentSettings.SubagentsEnabled && hasAnyBaseTool
            ? new RunSubagentsTool((specs, ct) => ExecuteSubagentsAsync(runState, conversation, brainSettings, useBrainCascade, specs, ct))
            : null;
        runState.RunSubagentsTool = runSubagentsTool;

        IReadOnlyList<ToolDefinition>? availableTools = BuildEffectiveToolDefinitions(
            includeLoadSkill: loadSkillTool is not null,
            loadSkillTool: loadSkillTool,
            runSubagentsTool: runSubagentsTool,
            mcpTools: mcpTools);

        TurnExecutionOutcome outcome;
        AgentRunStatus? forcedStatus = null;
        string? forcedStatusMessage = null;
        try
        {
            // OS Co-pilot natural commands (Voice & Chat): media, apps/windows, natural files with preview/undo,
            // live Agent Timeline, immediate Stop button (linkedCts), and Kill Switch.
            if (forcedMode is null && runState.ExplicitSkillPromptBlock is null && _osCopilotService is not null)
            {
                string triggerSource = string.IsNullOrWhiteSpace(options?.TriggerSource) ? "chat" : options!.TriggerSource;
                OsCopilotNaturalCommandResult osResult = await _osCopilotService.TryHandleNaturalCommandAsync(
                    conversation.Id,
                    savedUserMessage.Content,
                    runState.RunId,
                    onTimelineProgress: PublishAgentSnapshot,
                    triggerSource: triggerSource,
                    readOnlyOnly: manualPlan,
                    cancellationToken: linkedCts.Token).ConfigureAwait(false);
                if (osResult.Matched)
                {
                    ChatMessage osMsg = _store.AddMessage(conversation.Id, "model", osResult.ReplyText, osResult.BadgeLabel);
                    var osApi = new GeminiChatResult(true, osResult.BadgeLabel, osResult.ReplyText, GeminiConnectionErrorKind.None, ReplyText: osResult.ReplyText);
                    return new ChatTurnResult(savedUserMessage, osMsg, osApi, AgentRun: osResult.AgentRun);
                }
            }

            if (runMode != AgentRunMode.Normal)
            {
                PublishAgentSnapshot(runState.BuildSnapshot(
                    AgentRunStatus.Running,
                    statusMessage: runMode == AgentRunMode.PlanModeReadOnly
                        ? (string.IsNullOrWhiteSpace(planReason) ? "Plan mode attivo (sola lettura)..." : planReason)
                        : "Esecuzione del piano approvato..."));
            }

            outcome = await ExecuteWithOptionalEscalationAsync(
                conversation,
                effectivePromptMessage,
                priorMessages,
                classification,
                availableTools,
                brainSettings,
                useBrainCascade,
                runState,
                linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (IsAnyKillSwitchEngaged() && !cancellationToken.IsCancellationRequested)
        {
            _store.AppendPolicyAuditEntry(
                conversation.Id,
                "chat_turn",
                ToolRiskLevel.ReadOnly,
                nameof(PolicyDecision.DeniedKillSwitch),
                "KillSwitchCancelledInFlight");
            runState.MarkRunningStep(AgentStepStatus.BlockedKillSwitch, "Interrotto dallo Stop emergenza");
            forcedStatus = AgentRunStatus.BlockedKillSwitch;
            forcedStatusMessage = "Operazione interrotta immediatamente dal kill switch globale.";
            outcome = new TurnExecutionOutcome(
                new GeminiChatResult(false, defaultModelLabel, forcedStatusMessage, GeminiConnectionErrorKind.ApiError),
                runState.StepCount, 0, 0, 0, false, false, "KillSwitchCancelled");
        }
        catch (OperationCanceledException) when (userCancelCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            runState.MarkRunningStep(AgentStepStatus.Cancelled, "Annullato dall'utente");
            forcedStatus = AgentRunStatus.CancelledByUser;
            forcedStatusMessage = "Lavoro annullato dall'utente.";
            outcome = new TurnExecutionOutcome(
                new GeminiChatResult(false, defaultModelLabel, forcedStatusMessage, GeminiConnectionErrorKind.ApiError),
                runState.StepCount, 0, 0, 0, false, false, "CancelledByUser");
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            runState.MarkRunningStep(AgentStepStatus.Cancelled, "Tempo massimo superato");
            forcedStatus = AgentRunStatus.TimedOut;
            int totalSec = Math.Max(1, (int)Math.Ceiling(totalTimeout.TotalSeconds));
            forcedStatusMessage = $"Tempo massimo del lavoro superato ({totalSec}s).";
            outcome = new TurnExecutionOutcome(
                new GeminiChatResult(false, defaultModelLabel, forcedStatusMessage, GeminiConnectionErrorKind.NetworkOrTimeout),
                runState.StepCount, 0, 0, 0, false, false, "AgentTotalTimeout");
        }
        finally
        {
            lock (_runLock)
            {
                if (ReferenceEquals(_activeUserCancelCts, userCancelCts))
                {
                    _activeUserCancelCts = null;
                }
            }
        }

        GeminiChatResult apiResult = outcome.Result;

        if (forcedStatus is not null)
        {
            AgentRunSnapshot abortedSnapshot = FinalizeAgentRun(conversation.Id, runState, forcedStatus.Value, forcedStatusMessage, pendingPlan: null);
            return new ChatTurnResult(savedUserMessage, null, apiResult, AgentRun: abortedSnapshot);
        }

        int estimatedOutputTokens = apiResult.IsSuccess && !string.IsNullOrWhiteSpace(apiResult.ReplyText)
            ? ChatIntentRouter.EstimateTokens(apiResult.ReplyText)
            : 0;

        // Metadata-only routing audit: never stores user message text, reply text, or tool payloads.
        _store.AppendChatRoutingAuditEntry(
            conversationId: conversation.Id,
            intent: classification.Intent.ToString(),
            estimatedTokens: outcome.EstimatedTokens,
            toolsCount: outcome.ToolsCount,
            historyCount: outcome.HistoryCount,
            wasEscalated: outcome.WasEscalated,
            hadFallback: outcome.HadFallback,
            modelUsed: string.IsNullOrWhiteSpace(apiResult.Model) ? defaultModelLabel : apiResult.Model,
            isSuccess: apiResult.IsSuccess,
            summary: outcome.AuditSummary,
            outputTokens: estimatedOutputTokens);

        ChatMessage? savedAssistantMessage = null;
        if (apiResult.IsSuccess)
        {
            if (!string.IsNullOrWhiteSpace(apiResult.InteractionId))
            {
                _store.UpdateLastInteractionId(conversation.Id, apiResult.InteractionId);
            }

            if (!string.IsNullOrWhiteSpace(apiResult.ReplyText))
            {
                string finalReplyText = apiResult.ReplyText;
                if (_copilotEyesCoordinator is { Settings.Enabled: true } &&
                    ScreenContextCommandDetector.LooksLikeScreenAccessDenial(finalReplyText))
                {
                    CopilotOnDemandContextResult? fallbackCtx = onDemandScreenResult;
                    if (fallbackCtx is null && detectedScreenCmd.Kind == ScreenCommandKind.None)
                    {
                        fallbackCtx = await _copilotEyesCoordinator
                            .ReadScreenContextOnDemandAsync(includeVisibleText: false, allowVisionIfNeeded: false, savedUserMessage.Content, cancellationToken)
                            .ConfigureAwait(false);
                    }

                    ScreenCommandMatch effectiveCmd = detectedScreenCmd.Kind != ScreenCommandKind.None
                        ? detectedScreenCmd
                        : new ScreenCommandMatch(ScreenCommandKind.CheckEyesStatus, null);
                    finalReplyText = CopilotEyesCoordinator.FormatDeterministicScreenReply(effectiveCmd, fallbackCtx);
                    apiResult = apiResult with { ReplyText = finalReplyText, Message = finalReplyText };
                }

                savedAssistantMessage = _store.AddMessage(
                    conversation.Id,
                    "model",
                    finalReplyText,
                    apiResult.Model,
                    apiResult.FallbackReason);
            }

            // Layer 3 memory: prudent aggregate habit observation (counts only, never raw content).
            _memoryService?.ObserveTurn(
                classification.Intent.ToString(),
                savedUserMessage.Content,
                outcome.ExecutedToolNames);
        }

        AgentRunStatus finalStatus;
        AgentPendingPlan? pendingPlan = null;
        string? finalMsg = null;

        if (runState.HitMaxSteps)
        {
            finalStatus = AgentRunStatus.MaxStepsReached;
            finalMsg = apiResult.Message;
        }
        else if (runState.Mode == AgentRunMode.PlanModeReadOnly && apiResult.IsSuccess && !string.IsNullOrWhiteSpace(apiResult.ReplyText))
        {
            finalStatus = AgentRunStatus.AwaitingPlanApproval;
            pendingPlan = new AgentPendingPlan(
                PlanId: runState.RunId,
                ConversationId: conversation.Id,
                OriginalUserMessage: originalUserMessageForPlan ?? savedUserMessage.Content,
                PlanText: apiResult.ReplyText,
                CreatedUtc: DateTimeOffset.UtcNow,
                ReasonSummary: string.IsNullOrWhiteSpace(planReason) ? "Plan mode (sola lettura)." : planReason,
                ExplicitSkillSlug: runState.ExplicitSkillSlug);
            _pendingPlans[conversation.Id] = pendingPlan;
            finalMsg = "Piano pronto: scegli Approva, Modifica o Annulla.";
        }
        else if (apiResult.IsSuccess)
        {
            finalStatus = AgentRunStatus.Completed;
        }
        else
        {
            finalStatus = AgentRunStatus.Failed;
            finalMsg = apiResult.Message;
        }

        AgentRunSnapshot? finalSnapshot = (runState.Steps.Count > 0 || runState.Subagents.Count > 0 || runState.Mode != AgentRunMode.Normal || finalStatus != AgentRunStatus.Completed)
            ? FinalizeAgentRun(conversation.Id, runState, finalStatus, finalMsg, pendingPlan)
            : null;

        return new ChatTurnResult(savedUserMessage, savedAssistantMessage, apiResult, rememberResult?.UserNotice, finalSnapshot);
    }

    private AgentRunSnapshot FinalizeAgentRun(
        string conversationId,
        AgentRunState runState,
        AgentRunStatus status,
        string? statusMessage,
        AgentPendingPlan? pendingPlan)
    {
        bool canUndo = runState.UndoCount > 0 || (_undoService?.GetLatestUndoableRunId() is not null);
        AgentRunSummary summary = runState.BuildSummary(status);
        AgentRunSnapshot snapshot = runState.BuildSnapshot(
            status,
            summary: summary,
            pendingPlan: pendingPlan,
            undoGroupId: runState.UndoCount > 0 ? runState.RunId : _undoService?.GetLatestUndoableRunId(),
            canUndo: canUndo,
            statusMessage: statusMessage);

        PublishAgentSnapshot(snapshot);

        _store.RecordAgentAudit(
            runState.RunId,
            "run_finished",
            status.ToString(),
            runState.StepCount,
            snapshot.ElapsedMs,
            $"mode={runState.Mode},undoable={runState.UndoCount},progDisc={runState.UsedProgressiveDiscovery}");

        if (runState.Steps.Count > 0 || status != AgentRunStatus.Completed)
        {
            var succeeded = runState.Steps
                .Where(s => s.Status == AgentStepStatus.Succeeded)
                .Select(s => s.ToolName)
                .ToList();
            var failed = runState.Steps
                .Where(s => s.Status is AgentStepStatus.Failed or AgentStepStatus.Denied or AgentStepStatus.BlockedPlanMode)
                .Select(s => s.ToolName)
                .ToList();

            string? lesson = null;
            if (status == AgentRunStatus.Completed && failed.Count > 0)
            {
                lesson = "Recuperato errore intermedio e completato il lavoro.";
            }
            else if (status == AgentRunStatus.MaxStepsReached)
            {
                lesson = $"Raggiunto il limite massimo di {runState.MaxSteps} passi.";
            }
            else if (status == AgentRunStatus.TimedOut)
            {
                lesson = "Superato il tempo massimo configurato per il lavoro.";
            }
            else if (status == AgentRunStatus.CancelledByUser)
            {
                lesson = "Interrotto manualmente dall'utente.";
            }

            _memoryService?.RecordAgentRunEpisode(
                conversationId,
                status.ToString(),
                runState.StepCount,
                succeeded,
                failed,
                lesson);
        }

        return snapshot;
    }

    private async Task<TurnExecutionOutcome> ExecuteWithOptionalEscalationAsync(
        ChatConversation conversation,
        ChatMessage savedUserMessage,
        IReadOnlyList<ChatMessage> priorMessages,
        ChatIntentClassification classification,
        IReadOnlyList<ToolDefinition>? availableTools,
        BrainSettings brainSettings,
        bool useBrainCascade,
        AgentRunState runState,
        CancellationToken cancellationToken)
    {
        TurnExecutionOutcome first = useBrainCascade
            ? await ExecuteBrainTurnAsync(conversation, savedUserMessage, priorMessages, classification, availableTools, brainSettings, isEscalated: false, runState, cancellationToken).ConfigureAwait(false)
            : await ExecuteSingleGeminiTurnAsync(conversation, savedUserMessage, priorMessages, classification, availableTools, brainSettings, isEscalated: false, runState, cancellationToken).ConfigureAwait(false);

        bool canEscalate = first.UsedEmergencyQuotaMode
            && classification.Intent != ChatIntent.PcAction
            && availableTools is { Count: > 0 }
            && first.Result.IsSuccess
            && first.ExecutedToolRounds == 0
            && ChatIntentRouter.ModelRequestsTools(first.Result.ReplyText);

        if (!canEscalate)
        {
            return first;
        }

        // Retry strictly once with all tools when emergency-quota mode replied that tools are needed.
        TurnExecutionOutcome escalated = useBrainCascade
            ? await ExecuteBrainTurnAsync(conversation, savedUserMessage, priorMessages, classification, availableTools, brainSettings, isEscalated: true, runState, cancellationToken).ConfigureAwait(false)
            : await ExecuteSingleGeminiTurnAsync(conversation, savedUserMessage, priorMessages, classification, availableTools, brainSettings, isEscalated: true, runState, cancellationToken).ConfigureAwait(false);

        string summary = escalated.HadFallback ? "EscalatedFallbackSuccess" : (escalated.Result.IsSuccess ? "EscalatedOK" : "EscalatedFailed");
        return escalated with { WasEscalated = true, AuditSummary = summary };
    }

    private PreparedChatPayload PreparePayloadForProvider(
        string conversationId,
        string providerKey,
        ChatIntentClassification classification,
        string currentUserMessage,
        IReadOnlyList<ChatMessage> priorMessages,
        IReadOnlyList<ToolDefinition>? availableTools,
        int baseBudget,
        bool isEscalated,
        bool emergencyQuotaMode,
        AgentRunState runState)
    {
        int effectiveBudget = emergencyQuotaMode
            ? Math.Min(baseBudget, _routingOptions.EmergencyInputTokenBudget)
            : baseBudget;

        bool readOnlyOnly = runState.Mode == AgentRunMode.PlanModeReadOnly;
        IReadOnlyList<ToolDefinition>? candidateTools = availableTools;
        if (readOnlyOnly && candidateTools is not null)
        {
            candidateTools = candidateTools.Where(t => t.RiskLevel == ToolRiskLevel.ReadOnly).ToList();
        }

        if (emergencyQuotaMode && candidateTools is not null)
        {
            candidateTools = candidateTools
                .Where(t => !string.Equals(t.Name, AgentDefaults.RunSubagentsToolName, StringComparison.Ordinal))
                .ToList();
        }

        IReadOnlyList<ToolDefinition>? toolsForPayload = candidateTools;
        bool useProgressive = AgentToolDiscovery.ShouldUseProgressiveDiscovery(candidateTools, runState.AgentSettings, emergencyQuotaMode);
        if (useProgressive && candidateTools is not null)
        {
            var discoverTool = new DiscoverToolsTool(candidateTools, readOnlyOnly, discovered => runState.AddDiscoveredTools(discovered));
            List<ToolDefinition> initialTools = AgentToolDiscovery.SelectInitialTools(candidateTools, classification, readOnlyOnly, discoverTool.Definition);
            runState.ConfigureTools(initialTools, discoverTool, usedProgressiveDiscovery: true);
            toolsForPayload = initialTools;
        }
        else if (candidateTools is not null)
        {
            runState.ConfigureTools(candidateTools, discoverTool: null, usedProgressiveDiscovery: false);
        }

        string? memoryContext = runState.IsSubagent
            ? null
            : _memoryService?.BuildPromptContextIfAllowed(providerKey, currentUserMessage, compactOnly: emergencyQuotaMode);
        string? existingSummary = runState.IsSubagent
            ? null
            : _memoryService?.GetEpisodicSummary(conversationId)?.SummaryText;

        PreparedChatPayload payload = ChatIntentRouter.PreparePayload(
            classification,
            currentUserMessage,
            priorMessages,
            toolsForPayload,
            effectiveBudget,
            isEscalated,
            _routingOptions,
            emergencyQuotaMode,
            memoryContext,
            existingSummary);

        // When older messages are dropped near the model's real context limit, compact them episodically.
        if (payload.HistoryMessagesDropped > 0 && _memoryService is not null && !emergencyQuotaMode && priorMessages.Count > payload.IncludedHistory.Count)
        {
            int droppedCount = priorMessages.Count - payload.IncludedHistory.Count;
            if (droppedCount > 0)
            {
                var dropped = priorMessages.Take(droppedCount).ToList();
                EpisodicSummary? updated = _memoryService.CompactConversationMessages(conversationId, dropped);
                if (updated is not null && !string.Equals(updated.SummaryText, existingSummary, StringComparison.Ordinal))
                {
                    payload = ChatIntentRouter.PreparePayload(
                        classification,
                        currentUserMessage,
                        priorMessages,
                        toolsForPayload,
                        effectiveBudget,
                        isEscalated,
                        _routingOptions,
                        emergencyQuotaMode,
                        memoryContext,
                        updated.SummaryText);
                }
            }
        }

        var guidanceParts = new List<string>();
        if (runState.IsSubagent)
        {
            guidanceParts.Add(AgentDefaults.SubagentWorkerGuidance);
        }
        else if (!emergencyQuotaMode && payload.Tools.Count > 0)
        {
            guidanceParts.Add(AgentDefaults.AgentLoopSystemGuidance);
        }

        // Task 77: istruzioni complete della skill da slash sempre nel prompt del
        // turno, anche in emergency quota mode dove il catalogo skill è omesso.
        if (!runState.IsSubagent && !string.IsNullOrWhiteSpace(runState.ExplicitSkillPromptBlock))
        {
            guidanceParts.Add(runState.ExplicitSkillPromptBlock);
        }

        if (!runState.IsSubagent && !emergencyQuotaMode && runState.LoadSkillTool is not null && _skillService is not null)
        {
            string? skillsSummary = _skillService.BuildActiveSkillsPromptSummary();
            if (!string.IsNullOrWhiteSpace(skillsSummary))
            {
                guidanceParts.Add(skillsSummary);
            }
        }

        if (!runState.IsSubagent && !emergencyQuotaMode && runState.RunSubagentsTool is not null &&
            payload.Tools.Any(t => string.Equals(t.Name, AgentDefaults.RunSubagentsToolName, StringComparison.Ordinal)))
        {
            guidanceParts.Add(AgentDefaults.SubagentSystemGuidance);
        }

        if (readOnlyOnly)
        {
            guidanceParts.Add(AgentDefaults.PlanModeSystemGuidance);
        }

        if (useProgressive)
        {
            guidanceParts.Add(AgentDefaults.ProgressiveDiscoveryGuidance);
        }

        if (!runState.IsSubagent)
        {
            if (!string.IsNullOrWhiteSpace(runState.ScreenContextPromptBlock))
            {
                guidanceParts.Add(runState.ScreenContextPromptBlock);
            }
            else if (_copilotEyesCoordinator is not null)
            {
                // Always inject compact Copilot Eyes status/context even in emergency quota mode
                // (e.g. Gemini 3.5 Flash-Lite fallback) so the model never denies screen access.
                string? eyesContext = _copilotEyesCoordinator.BuildAgentLoopContextBlock(currentUserMessage);
                if (!string.IsNullOrWhiteSpace(eyesContext))
                {
                    guidanceParts.Add(eyesContext);
                }
            }
        }

        if (guidanceParts.Count > 0)
        {
            payload = payload with
            {
                SystemPrompt = payload.SystemPrompt + "\n\n" + string.Join("\n\n", guidanceParts)
            };
        }

        return payload;
    }

    private async Task<TurnExecutionOutcome> ExecuteSingleGeminiTurnAsync(
        ChatConversation conversation,
        ChatMessage savedUserMessage,
        IReadOnlyList<ChatMessage> priorMessages,
        ChatIntentClassification classification,
        IReadOnlyList<ToolDefinition>? availableTools,
        BrainSettings brainSettings,
        bool isEscalated,
        AgentRunState runState,
        CancellationToken cancellationToken)
    {
        string model = !string.IsNullOrWhiteSpace(brainSettings.SelectedModelOverride)
            ? brainSettings.SelectedModelOverride!
            : _keyStore.ResolveModel();
        bool emergencyMode = brainSettings.EmergencyQuotaMode;

        PreparedChatPayload payload = PreparePayloadForProvider(
            conversation.Id,
            "gemini",
            classification,
            savedUserMessage.Content,
            priorMessages,
            availableTools,
            _routingOptions.GeminiInputTokenBudget,
            isEscalated,
            emergencyMode,
            runState);

        ApiKeyResolution resolution;
        try
        {
            resolution = _keyStore.ResolveApiKey();
        }
        catch (InvalidOperationException ex)
        {
            _store.AppendAuditEntry("chat", model, isSuccess: false, httpStatusCode: null, GeminiConnectionErrorKind.ApiError);
            var err = new GeminiChatResult(false, model, ex.Message, GeminiConnectionErrorKind.ApiError);
            return new TurnExecutionOutcome(err, 0, payload.EstimatedTokens, payload.Tools.Count, payload.IncludedHistory.Count, isEscalated, false, "KeyUnreadable", emergencyMode, null);
        }

        // Reuse server-side interaction ID only when there is no local memory/summary/screen-context override and no emergency starvation.
        bool hasDynamicScreenContext = !string.IsNullOrWhiteSpace(runState.ScreenContextPromptBlock)
            || (_copilotEyesCoordinator?.Settings.Enabled ?? false);
        string? previousInteractionId = (_memoryService is null && !emergencyMode && !hasDynamicScreenContext && runState.Mode == AgentRunMode.Normal)
            ? conversation.LastInteractionId
            : null;

        var executedTools = new List<string>();
        var (result, rounds) = await RunGeminiModelLoopAsync(
            conversation.Id,
            payload,
            resolution.ApiKey,
            model,
            previousInteractionId,
            executedTools,
            runState,
            cancellationToken).ConfigureAwait(false);

        return new TurnExecutionOutcome(
            result,
            rounds,
            payload.EstimatedTokens,
            payload.Tools.Count,
            payload.IncludedHistory.Count,
            isEscalated,
            HadFallback: false,
            AuditSummary: result.IsSuccess ? "OK" : result.ErrorKind.ToString(),
            UsedEmergencyQuotaMode: emergencyMode,
            ExecutedToolNames: executedTools);
    }

    private async Task<TurnExecutionOutcome> ExecuteBrainTurnAsync(
        ChatConversation conversation,
        ChatMessage savedUserMessage,
        IReadOnlyList<ChatMessage> priorMessages,
        ChatIntentClassification classification,
        IReadOnlyList<ToolDefinition>? availableTools,
        BrainSettings brainSettings,
        bool isEscalated,
        AgentRunState runState,
        CancellationToken cancellationToken)
    {
        var failures = new List<ModelAttemptFailure>();
        bool anyRealFailure = false;
        bool sawQuotaEmergency = brainSettings.EmergencyQuotaMode;
        GeminiChatResult? lastFailure = null;
        PreparedChatPayload? lastPayload = null;
        int providerAttempts = 0;

        List<string> providerOrder = BuildProviderOrder(brainSettings);
        bool isAutoCascade = brainSettings.ActiveProviderMode == AiProviderMode.Auto;

        foreach (string providerKey in providerOrder)
        {
            if (providerKey == "gemini")
            {
                bool emergencyMode = sawQuotaEmergency;
                PreparedChatPayload geminiPayload = PreparePayloadForProvider(
                    conversation.Id, "gemini", classification, savedUserMessage.Content, priorMessages,
                    availableTools, _routingOptions.GeminiInputTokenBudget, isEscalated, emergencyMode, runState);
                lastPayload = geminiPayload;

                ApiKeyResolution? geminiResolution = null;
                bool geminiKeyUnreadable = false;
                try
                {
                    geminiResolution = _keyStore.ResolveApiKey();
                }
                catch (InvalidOperationException)
                {
                    geminiKeyUnreadable = true;
                    _store.AppendAuditEntry("chat", GeminiApiKeyStore.DefaultPrimaryChatModel, false, null, GeminiConnectionErrorKind.ApiError);
                }

                if (geminiResolution is not { IsConfigured: true })
                {
                    failures.Add(new ModelAttemptFailure("Gemini", geminiKeyUnreadable ? "chiave non leggibile" : "chiave assente", !geminiKeyUnreadable));
                    if (geminiKeyUnreadable) anyRealFailure = true;
                    continue;
                }

                var geminiModels = new List<string>(_keyStore.ResolveChatFallbackModels());
                if (!string.IsNullOrWhiteSpace(brainSettings.SelectedModelOverride) &&
                    (brainSettings.ActiveProviderMode == AiProviderMode.Gemini || (isAutoCascade && providerAttempts == 0)))
                {
                    string ov = brainSettings.SelectedModelOverride!.Trim();
                    geminiModels.RemoveAll(m => string.Equals(m, ov, StringComparison.OrdinalIgnoreCase));
                    geminiModels.Insert(0, ov);
                }

                for (int i = 0; i < geminiModels.Count; i++)
                {
                    string targetModel = geminiModels[i];
                    providerAttempts++;
                    // When jumping down to flash-lite after a quota error, keep full context unless quota emergency was triggered.
                    PreparedChatPayload stepPayload = (i > 0 && sawQuotaEmergency && !geminiPayload.UsedEmergencyQuotaMode)
                        ? PreparePayloadForProvider(conversation.Id, "gemini", classification, savedUserMessage.Content, priorMessages,
                            availableTools, _routingOptions.GeminiInputTokenBudget, isEscalated, emergencyQuotaMode: true, runState)
                        : geminiPayload;
                    lastPayload = stepPayload;

                    var executedTools = new List<string>();
                    var (geminiResult, executedToolRounds) = await RunGeminiModelLoopAsync(
                        conversation.Id, stepPayload, geminiResolution.ApiKey, targetModel,
                        previousInteractionId: null, executedTools, runState, cancellationToken).ConfigureAwait(false);

                    if (geminiResult.IsSuccess)
                    {
                        string? fallbackReason = BuildFallbackReason(failures, anyRealFailure || i > 0);
                        string message = fallbackReason is not null
                            ? $"Risposta ricevuta da {geminiResult.Model} ({fallbackReason})."
                            : $"Risposta ricevuta da {geminiResult.Model}.";
                        return new TurnExecutionOutcome(
                            geminiResult with { Message = message, FallbackReason = fallbackReason },
                            executedToolRounds, stepPayload.EstimatedTokens, stepPayload.Tools.Count, stepPayload.IncludedHistory.Count,
                            isEscalated, fallbackReason is not null, fallbackReason is not null ? "FallbackSuccess" : "OK",
                            stepPayload.UsedEmergencyQuotaMode, executedTools);
                    }

                    lastFailure = geminiResult;
                    anyRealFailure = true;
                    if (geminiResult.ErrorKind == GeminiConnectionErrorKind.RateLimited) sawQuotaEmergency = true;
                    failures.Add(new ModelAttemptFailure(targetModel, FormatShortFailureReason(geminiResult), false));

                    if (executedToolRounds > 0 || geminiResult.ErrorKind == GeminiConnectionErrorKind.InvalidRequest)
                    {
                        string summary = executedToolRounds > 0 ? "StoppedAfterToolExecution" : nameof(GeminiConnectionErrorKind.InvalidRequest);
                        return new TurnExecutionOutcome(
                            geminiResult, executedToolRounds, stepPayload.EstimatedTokens, stepPayload.Tools.Count, stepPayload.IncludedHistory.Count,
                            isEscalated, failures.Count > 1, summary, stepPayload.UsedEmergencyQuotaMode, executedTools);
                    }

                    if (!ShouldFallback(geminiResult, switchingProvider: false))
                    {
                        break;
                    }
                }
            }
            else if (providerKey == "groq" && _groqKeyStore is not null && _groqClient is not null)
            {
                ApiKeyResolution? groqResolution = null;
                bool unreadable = false;
                try { groqResolution = _groqKeyStore.ResolveApiKey(); }
                catch (InvalidOperationException) { unreadable = true; }

                if (groqResolution is not { IsConfigured: true })
                {
                    failures.Add(new ModelAttemptFailure("Groq", unreadable ? "chiave non leggibile" : "chiave assente", !unreadable));
                    if (unreadable) anyRealFailure = true;
                    continue;
                }

                string groqModel = (!string.IsNullOrWhiteSpace(brainSettings.SelectedModelOverride) && brainSettings.ActiveProviderMode == AiProviderMode.Groq)
                    ? brainSettings.SelectedModelOverride!.Trim()
                    : _groqKeyStore.ResolveModel();
                bool emergencyMode = sawQuotaEmergency;
                PreparedChatPayload groqPayload = PreparePayloadForProvider(
                    conversation.Id, "groq", classification, savedUserMessage.Content, priorMessages,
                    availableTools, _routingOptions.FreeTierInputTokenBudget, isEscalated, emergencyMode, runState);
                lastPayload = groqPayload;
                providerAttempts++;

                var executedTools = new List<string>();
                var (groqResult, executedToolRounds) = await RunGroqModelLoopAsync(
                    conversation.Id, groqPayload, groqResolution.ApiKey!, groqModel, executedTools, runState, cancellationToken).ConfigureAwait(false);

                if (groqResult.IsSuccess)
                {
                    string displayModel = $"Groq · {groqResult.Model}";
                    string? fallbackReason = BuildFallbackReason(failures, anyRealFailure);
                    string msg = fallbackReason is not null
                        ? $"Risposta ricevuta da {displayModel} ({fallbackReason})."
                        : $"Risposta ricevuta da {displayModel}.";
                    return new TurnExecutionOutcome(
                        groqResult with { Model = displayModel, Message = msg, FallbackReason = fallbackReason },
                        executedToolRounds, groqPayload.EstimatedTokens, groqPayload.Tools.Count, groqPayload.IncludedHistory.Count,
                        isEscalated, fallbackReason is not null, fallbackReason is not null ? "FallbackSuccess" : "OK",
                        emergencyMode, executedTools);
                }

                lastFailure = groqResult;
                anyRealFailure = true;
                if (groqResult.ErrorKind == GeminiConnectionErrorKind.RateLimited) sawQuotaEmergency = true;
                failures.Add(new ModelAttemptFailure($"Groq ({groqModel})", FormatShortFailureReason(groqResult), false));

                if (executedToolRounds > 0 || !ShouldFallback(groqResult, switchingProvider: true) || !isAutoCascade)
                {
                    string summary = executedToolRounds > 0 ? "StoppedAfterToolExecution" : groqResult.ErrorKind.ToString();
                    return new TurnExecutionOutcome(
                        groqResult, executedToolRounds, groqPayload.EstimatedTokens, groqPayload.Tools.Count, groqPayload.IncludedHistory.Count,
                        isEscalated, failures.Count > 1, summary, emergencyMode, executedTools);
                }
            }
            else if (providerKey == "openrouter" && _brainConfigStore is not null && _openAiClient is not null)
            {
                ApiKeyResolution? orResolution = null;
                bool unreadable = false;
                try { orResolution = _brainConfigStore.ResolveOpenRouterApiKey(); }
                catch (InvalidOperationException) { unreadable = true; }

                if (orResolution is not { IsConfigured: true })
                {
                    failures.Add(new ModelAttemptFailure("OpenRouter", unreadable ? "chiave non leggibile" : "chiave assente", !unreadable));
                    if (unreadable) anyRealFailure = true;
                    continue;
                }

                string orModel = (!string.IsNullOrWhiteSpace(brainSettings.SelectedModelOverride) && brainSettings.ActiveProviderMode == AiProviderMode.OpenRouter)
                    ? brainSettings.SelectedModelOverride!.Trim()
                    : _brainConfigStore.ResolveOpenRouterModel();
                bool emergencyMode = sawQuotaEmergency;
                PreparedChatPayload orPayload = PreparePayloadForProvider(
                    conversation.Id, "openrouter", classification, savedUserMessage.Content, priorMessages,
                    availableTools, _routingOptions.OpenRouterInputTokenBudget, isEscalated, emergencyMode, runState);
                lastPayload = orPayload;
                providerAttempts++;

                var endpoint = new Uri(BrainDefaults.OpenRouterBaseUrl + "/chat/completions");
                var executedTools = new List<string>();
                var (orResult, executedToolRounds) = await RunOpenAiCompatibleLoopAsync(
                    conversation.Id, orPayload, endpoint, "OpenRouter", "openrouter",
                    orResolution.ApiKey, orModel, requireApiKey: true, OpenRouterHeaders, executedTools, runState, cancellationToken).ConfigureAwait(false);

                if (orResult.IsSuccess)
                {
                    string displayModel = $"OpenRouter · {orResult.Model}";
                    string? fallbackReason = BuildFallbackReason(failures, anyRealFailure);
                    string msg = fallbackReason is not null
                        ? $"Risposta ricevuta da {displayModel} ({fallbackReason})."
                        : $"Risposta ricevuta da {displayModel}.";
                    return new TurnExecutionOutcome(
                        orResult with { Model = displayModel, Message = msg, FallbackReason = fallbackReason },
                        executedToolRounds, orPayload.EstimatedTokens, orPayload.Tools.Count, orPayload.IncludedHistory.Count,
                        isEscalated, fallbackReason is not null, fallbackReason is not null ? "FallbackSuccess" : "OK",
                        emergencyMode, executedTools);
                }

                lastFailure = orResult;
                anyRealFailure = true;
                if (orResult.ErrorKind == GeminiConnectionErrorKind.RateLimited) sawQuotaEmergency = true;
                failures.Add(new ModelAttemptFailure($"OpenRouter ({orModel})", FormatShortFailureReason(orResult), false));

                if (executedToolRounds > 0 || !ShouldFallback(orResult, switchingProvider: true) || !isAutoCascade)
                {
                    string summary = executedToolRounds > 0 ? "StoppedAfterToolExecution" : orResult.ErrorKind.ToString();
                    return new TurnExecutionOutcome(
                        orResult, executedToolRounds, orPayload.EstimatedTokens, orPayload.Tools.Count, orPayload.IncludedHistory.Count,
                        isEscalated, failures.Count > 1, summary, emergencyMode, executedTools);
                }
            }
            else if (providerKey == "custom" && _brainConfigStore is not null && _openAiClient is not null)
            {
                CustomProviderSettings custom = brainSettings.CustomProvider ?? new CustomProviderSettings();
                if (!custom.Enabled)
                {
                    failures.Add(new ModelAttemptFailure(custom.Name, "disattivato", IsMissingKey: true));
                    continue;
                }

                if (!BrainUrlValidator.TryNormalizeChatCompletionsEndpoint(custom.BaseUrl, out Uri? endpoint, out bool isLoopback, out string? urlError))
                {
                    failures.Add(new ModelAttemptFailure(custom.Name, urlError ?? "URL non valido", IsMissingKey: false));
                    anyRealFailure = true;
                    continue;
                }

                ApiKeyResolution? customKey = null;
                bool unreadable = false;
                try { customKey = _brainConfigStore.ResolveCustomApiKey(); }
                catch (InvalidOperationException) { unreadable = true; }

                if (unreadable || (!isLoopback && customKey is not { IsConfigured: true }))
                {
                    failures.Add(new ModelAttemptFailure(custom.Name, unreadable ? "chiave non leggibile" : "chiave assente", !unreadable));
                    if (unreadable) anyRealFailure = true;
                    continue;
                }

                string customModel = (!string.IsNullOrWhiteSpace(brainSettings.SelectedModelOverride) && brainSettings.ActiveProviderMode == AiProviderMode.Custom)
                    ? brainSettings.SelectedModelOverride!.Trim()
                    : custom.Model;
                bool emergencyMode = sawQuotaEmergency;
                PreparedChatPayload customPayload = PreparePayloadForProvider(
                    conversation.Id, "custom", classification, savedUserMessage.Content, priorMessages,
                    availableTools, _routingOptions.CustomInputTokenBudget, isEscalated, emergencyMode, runState);
                lastPayload = customPayload;
                providerAttempts++;

                var executedTools = new List<string>();
                var (customResult, executedToolRounds) = await RunOpenAiCompatibleLoopAsync(
                    conversation.Id, customPayload, endpoint!, custom.Name, "custom",
                    customKey?.ApiKey, customModel, requireApiKey: !isLoopback, extraHeaders: null, executedTools, runState, cancellationToken).ConfigureAwait(false);

                if (customResult.IsSuccess)
                {
                    string displayModel = $"{custom.Name} · {customResult.Model}";
                    string? fallbackReason = BuildFallbackReason(failures, anyRealFailure);
                    string msg = fallbackReason is not null
                        ? $"Risposta ricevuta da {displayModel} ({fallbackReason})."
                        : $"Risposta ricevuta da {displayModel}.";
                    return new TurnExecutionOutcome(
                        customResult with { Model = displayModel, Message = msg, FallbackReason = fallbackReason },
                        executedToolRounds, customPayload.EstimatedTokens, customPayload.Tools.Count, customPayload.IncludedHistory.Count,
                        isEscalated, fallbackReason is not null, fallbackReason is not null ? "FallbackSuccess" : "OK",
                        emergencyMode, executedTools);
                }

                lastFailure = customResult;
                anyRealFailure = true;
                if (customResult.ErrorKind == GeminiConnectionErrorKind.RateLimited) sawQuotaEmergency = true;
                failures.Add(new ModelAttemptFailure($"{custom.Name} ({customModel})", FormatShortFailureReason(customResult), false));

                if (executedToolRounds > 0 || !ShouldFallback(customResult, switchingProvider: true) || !isAutoCascade)
                {
                    string summary = executedToolRounds > 0 ? "StoppedAfterToolExecution" : customResult.ErrorKind.ToString();
                    return new TurnExecutionOutcome(
                        customResult, executedToolRounds, customPayload.EstimatedTokens, customPayload.Tools.Count, customPayload.IncludedHistory.Count,
                        isEscalated, failures.Count > 1, summary, emergencyMode, executedTools);
                }
            }
        }

        if (!anyRealFailure && lastFailure is null)
        {
            var missing = new GeminiChatResult(
                IsSuccess: false,
                Model: GeminiApiKeyStore.DefaultPrimaryChatModel,
                Message: "Nessun modello AI configurato: inserisci una chiave Gemini (consigliato), Groq, OpenRouter oppure attiva un provider locale nelle Impostazioni guidate.",
                ErrorKind: GeminiConnectionErrorKind.MissingApiKey);
            return new TurnExecutionOutcome(
                missing, 0, lastPayload?.EstimatedTokens ?? 0, lastPayload?.Tools.Count ?? 0, lastPayload?.IncludedHistory.Count ?? 0,
                isEscalated, false, "MissingApiKey", sawQuotaEmergency, null);
        }

        string allFailedMessage = BuildAllFailedMessage(failures);
        GeminiChatResult finalFailure = (lastFailure ?? new GeminiChatResult(
            IsSuccess: false,
            Model: GeminiApiKeyStore.DefaultPrimaryChatModel,
            Message: allFailedMessage,
            ErrorKind: GeminiConnectionErrorKind.ApiError)) with
        {
            Message = allFailedMessage
        };

        return new TurnExecutionOutcome(
            finalFailure, 0, lastPayload?.EstimatedTokens ?? 0, lastPayload?.Tools.Count ?? 0, lastPayload?.IncludedHistory.Count ?? 0,
            isEscalated, anyRealFailure, "AllFailed", sawQuotaEmergency, null);
    }

    private static List<string> BuildProviderOrder(BrainSettings settings) =>
        settings.ActiveProviderMode switch
        {
            AiProviderMode.Gemini => ["gemini"],
            AiProviderMode.Groq => ["groq"],
            AiProviderMode.OpenRouter => ["openrouter"],
            AiProviderMode.Custom => ["custom"],
            _ => settings.AllowCustomInAutoCascade && settings.CustomProvider?.Enabled == true
                ? ["gemini", "groq", "openrouter", "custom"]
                : ["gemini", "groq", "openrouter"]
        };

    private async Task<(GeminiChatResult Result, int ExecutedToolRounds)> RunOpenAiCompatibleLoopAsync(
        string conversationId,
        PreparedChatPayload payload,
        Uri endpoint,
        string providerDisplayName,
        string auditPrefix,
        string? apiKey,
        string model,
        bool requireApiKey,
        IReadOnlyDictionary<string, string>? extraHeaders,
        List<string> executedTools,
        AgentRunState runState,
        CancellationToken cancellationToken)
    {
        List<object> messages = BuildGroqMessages(payload);
        IReadOnlyList<ToolDefinition>? tools = payload.Tools.Count > 0 ? payload.Tools : null;

        GeminiChatResult apiResult = await InvokeWithAttemptTimeoutAsync(
            model,
            ct => _openAiClient!.SendChatCompletionsAsync(endpoint, providerDisplayName, apiKey, messages, model, tools, maxTokens: null, requireApiKey, extraHeaders, ct),
            cancellationToken).ConfigureAwait(false);

        _store.AppendAuditEntry("chat", $"{auditPrefix}/{apiResult.Model}", apiResult.IsSuccess, apiResult.HttpStatusCode, apiResult.ErrorKind);

        int rounds = 0;
        while (apiResult.IsSuccess && apiResult.FunctionCalls is { Count: > 0 })
        {
            if (rounds >= runState.MaxSteps)
            {
                runState.HitMaxSteps = true;
                apiResult = new GeminiChatResult(
                    IsSuccess: false,
                    Model: apiResult.Model,
                    Message: $"Limite massimo di chiamate agli strumenti ({runState.MaxSteps}) raggiunto per questo turno.",
                    ErrorKind: GeminiConnectionErrorKind.ApiError,
                    HttpStatusCode: apiResult.HttpStatusCode);
                break;
            }

            messages.Add(new
            {
                role = "assistant",
                content = apiResult.ReplyText,
                tool_calls = apiResult.FunctionCalls.Select(fc => new
                {
                    id = fc.CallId,
                    type = "function",
                    function = new
                    {
                        name = fc.Name,
                        arguments = fc.Arguments.GetRawText()
                    }
                }).ToArray()
            });

            List<GeminiFunctionResult> toolResults = await ExecuteToolCallsAsync(
                conversationId, apiResult.FunctionCalls, apiKey, executedTools, runState, cancellationToken).ConfigureAwait(false);
            rounds++;
            tools = runState.GetCurrentTools(tools);

            foreach (GeminiFunctionResult tr in toolResults)
            {
                messages.Add(new { role = "tool", tool_call_id = tr.CallId, name = tr.Name, content = tr.Result });
            }

            apiResult = await InvokeWithAttemptTimeoutAsync(
                model,
                ct => _openAiClient!.SendChatCompletionsAsync(endpoint, providerDisplayName, apiKey, messages, model, tools, maxTokens: null, requireApiKey, extraHeaders, ct),
                cancellationToken).ConfigureAwait(false);

            _store.AppendAuditEntry("chat_tool_followup", $"{auditPrefix}/{apiResult.Model}", apiResult.IsSuccess, apiResult.HttpStatusCode, apiResult.ErrorKind);
        }

        return (apiResult, rounds);
    }

    private async Task<(GeminiChatResult Result, int ExecutedToolRounds)> RunGroqModelLoopAsync(
        string conversationId,
        PreparedChatPayload payload,
        string groqApiKey,
        string groqModel,
        List<string> executedTools,
        AgentRunState runState,
        CancellationToken cancellationToken)
    {
        List<object> messages = BuildGroqMessages(payload);
        IReadOnlyList<ToolDefinition>? tools = payload.Tools.Count > 0 ? payload.Tools : null;

        GeminiChatResult apiResult = await InvokeWithAttemptTimeoutAsync(
            groqModel,
            ct => _groqClient!.SendChatCompletionsAsync(groqApiKey, messages, groqModel, tools, maxTokens: null, ct),
            cancellationToken).ConfigureAwait(false);

        _store.AppendAuditEntry("chat", $"groq/{apiResult.Model}", apiResult.IsSuccess, apiResult.HttpStatusCode, apiResult.ErrorKind);

        int rounds = 0;
        while (apiResult.IsSuccess && apiResult.FunctionCalls is { Count: > 0 })
        {
            if (rounds >= runState.MaxSteps)
            {
                runState.HitMaxSteps = true;
                apiResult = new GeminiChatResult(
                    IsSuccess: false,
                    Model: apiResult.Model,
                    Message: $"Limite massimo di chiamate agli strumenti ({runState.MaxSteps}) raggiunto per questo turno.",
                    ErrorKind: GeminiConnectionErrorKind.ApiError,
                    HttpStatusCode: apiResult.HttpStatusCode);
                break;
            }

            messages.Add(new
            {
                role = "assistant",
                content = apiResult.ReplyText,
                tool_calls = apiResult.FunctionCalls.Select(fc => new
                {
                    id = fc.CallId,
                    type = "function",
                    function = new
                    {
                        name = fc.Name,
                        arguments = fc.Arguments.GetRawText()
                    }
                }).ToArray()
            });

            List<GeminiFunctionResult> toolResults = await ExecuteToolCallsAsync(
                conversationId,
                apiResult.FunctionCalls,
                groqApiKey,
                executedTools,
                runState,
                cancellationToken).ConfigureAwait(false);
            rounds++;
            tools = runState.GetCurrentTools(tools);

            foreach (GeminiFunctionResult tr in toolResults)
            {
                messages.Add(new
                {
                    role = "tool",
                    tool_call_id = tr.CallId,
                    name = tr.Name,
                    content = tr.Result
                });
            }

            apiResult = await InvokeWithAttemptTimeoutAsync(
                groqModel,
                ct => _groqClient!.SendChatCompletionsAsync(groqApiKey, messages, groqModel, tools, maxTokens: null, ct),
                cancellationToken).ConfigureAwait(false);

            _store.AppendAuditEntry("chat_tool_followup", $"groq/{apiResult.Model}", apiResult.IsSuccess, apiResult.HttpStatusCode, apiResult.ErrorKind);
        }

        return (apiResult, rounds);
    }

    private async Task<(GeminiChatResult Result, int ExecutedToolRounds)> RunGeminiModelLoopAsync(
        string conversationId,
        PreparedChatPayload payload,
        string? geminiApiKey,
        string model,
        string? previousInteractionId,
        List<string> executedTools,
        AgentRunState runState,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ToolDefinition>? tools = payload.Tools.Count > 0 ? payload.Tools : null;
        string inputText = BuildGeminiInput(payload, previousInteractionId);
        string? systemInstruction = string.IsNullOrWhiteSpace(previousInteractionId) ? payload.SystemPrompt : null;

        GeminiChatResult apiResult = await InvokeWithAttemptTimeoutAsync(
            model,
            ct => _geminiClient.SendChatMessageAsync(
                geminiApiKey,
                inputText,
                model,
                previousInteractionId,
                tools,
                ct,
                systemInstruction),
            cancellationToken).ConfigureAwait(false);

        _store.AppendAuditEntry("chat", apiResult.Model, apiResult.IsSuccess, apiResult.HttpStatusCode, apiResult.ErrorKind);

        int rounds = 0;
        while (apiResult.IsSuccess && apiResult.FunctionCalls is { Count: > 0 })
        {
            if (rounds >= runState.MaxSteps)
            {
                runState.HitMaxSteps = true;
                apiResult = new GeminiChatResult(
                    IsSuccess: false,
                    Model: apiResult.Model,
                    Message: $"Limite massimo di chiamate agli strumenti ({runState.MaxSteps}) raggiunto per questo turno.",
                    ErrorKind: GeminiConnectionErrorKind.ApiError,
                    HttpStatusCode: apiResult.HttpStatusCode);
                break;
            }

            if (string.IsNullOrWhiteSpace(apiResult.InteractionId))
            {
                apiResult = new GeminiChatResult(
                    IsSuccess: false,
                    Model: apiResult.Model,
                    Message: "Risposta Gemini incompleta: Interaction ID mancante per proseguire il tool calling.",
                    ErrorKind: GeminiConnectionErrorKind.EmptyOrMalformedResponse,
                    HttpStatusCode: apiResult.HttpStatusCode);
                break;
            }

            List<GeminiFunctionResult> toolResults = await ExecuteToolCallsAsync(
                conversationId,
                apiResult.FunctionCalls,
                geminiApiKey,
                executedTools,
                runState,
                cancellationToken).ConfigureAwait(false);
            rounds++;
            tools = runState.GetCurrentTools(tools);

            string interactionId = apiResult.InteractionId;
            apiResult = await InvokeWithAttemptTimeoutAsync(
                model,
                ct => _geminiClient.SendToolResultsAsync(
                    geminiApiKey,
                    toolResults,
                    interactionId,
                    model,
                    tools,
                    ct),
                cancellationToken).ConfigureAwait(false);

            _store.AppendAuditEntry("chat_tool_followup", apiResult.Model, apiResult.IsSuccess, apiResult.HttpStatusCode, apiResult.ErrorKind);
        }

        return (apiResult, rounds);
    }

    private async Task<GeminiChatResult> InvokeWithAttemptTimeoutAsync(
        string model,
        Func<CancellationToken, Task<GeminiChatResult>> call,
        CancellationToken outerCancellationToken)
    {
        using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(outerCancellationToken);
        attemptCts.CancelAfter(_perAttemptTimeout);
        try
        {
            return await call(attemptCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!outerCancellationToken.IsCancellationRequested)
        {
            int seconds = Math.Max(1, (int)Math.Ceiling(_perAttemptTimeout.TotalSeconds));
            return new GeminiChatResult(
                IsSuccess: false,
                Model: model,
                Message: $"Timeout dopo {seconds}s durante la richiesta a {model}.",
                ErrorKind: GeminiConnectionErrorKind.NetworkOrTimeout);
        }
    }

    private static List<object> BuildGroqMessages(PreparedChatPayload payload)
    {
        var list = new List<object>(3 + payload.IncludedHistory.Count)
        {
            new { role = "system", content = payload.SystemPrompt }
        };

        if (!string.IsNullOrWhiteSpace(payload.EpisodicSummary))
        {
            list.Add(new { role = "system", content = "[Riassunto della conversazione precedente]\n" + payload.EpisodicSummary });
        }

        foreach (ChatHistoryItem item in payload.IncludedHistory)
        {
            list.Add(new { role = item.Role, content = item.Content });
        }

        list.Add(new { role = "user", content = payload.CurrentUserMessage });
        return list;
    }

    private static string BuildGeminiInput(PreparedChatPayload payload, string? previousInteractionId)
    {
        if (!string.IsNullOrWhiteSpace(previousInteractionId) ||
            (payload.IncludedHistory.Count == 0 && string.IsNullOrWhiteSpace(payload.EpisodicSummary)))
        {
            return payload.CurrentUserMessage;
        }

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(payload.EpisodicSummary))
        {
            sb.AppendLine("[Riassunto della conversazione precedente]");
            sb.AppendLine(payload.EpisodicSummary);
            sb.AppendLine();
        }

        if (payload.IncludedHistory.Count > 0)
        {
            sb.AppendLine("Contesto recente:");
            foreach (ChatHistoryItem item in payload.IncludedHistory)
            {
                string speaker = string.Equals(item.Role, "user", StringComparison.OrdinalIgnoreCase)
                    ? "Utente"
                    : "Assistente";
                sb.Append(speaker).Append(": ").AppendLine(item.Content);
            }

            sb.AppendLine();
        }

        sb.AppendLine("Messaggio attuale:");
        sb.Append(payload.CurrentUserMessage);
        return sb.ToString();
    }

    private static bool ShouldFallback(GeminiChatResult result, bool switchingProvider) =>
        result.ErrorKind switch
        {
            GeminiConnectionErrorKind.InvalidRequest => false,
            GeminiConnectionErrorKind.Unauthorized => switchingProvider,
            GeminiConnectionErrorKind.RateLimited => true,
            GeminiConnectionErrorKind.ServerError => true,
            GeminiConnectionErrorKind.NetworkOrTimeout => true,
            GeminiConnectionErrorKind.EmptyOrMalformedResponse => true,
            GeminiConnectionErrorKind.MissingApiKey => true,
            GeminiConnectionErrorKind.ApiError => true,
            _ => false
        };

    private static string FormatShortFailureReason(GeminiChatResult result) =>
        result.ErrorKind switch
        {
            GeminiConnectionErrorKind.RateLimited => "quota esaurita",
            GeminiConnectionErrorKind.ServerError => result.HttpStatusCode is int s ? $"errore server ({s})" : "errore server",
            GeminiConnectionErrorKind.NetworkOrTimeout => "timeout o rete",
            GeminiConnectionErrorKind.EmptyOrMalformedResponse => "risposta vuota o non valida",
            GeminiConnectionErrorKind.MissingApiKey => "chiave assente",
            GeminiConnectionErrorKind.Unauthorized => "chiave non valida",
            GeminiConnectionErrorKind.InvalidRequest => "richiesta non valida",
            _ => result.HttpStatusCode is int c ? $"errore ({c})" : "errore"
        };

    private static string? BuildFallbackReason(IReadOnlyList<ModelAttemptFailure> failures, bool includeFallback)
    {
        if (!includeFallback)
        {
            return null;
        }

        var relevant = failures.Where(f => !f.IsMissingKey).ToList();
        if (relevant.Count == 0)
        {
            return null;
        }

        string details = string.Join("; ", relevant.Select(f => $"{f.Label}: {f.Reason}"));
        return $"passaggio automatico — {details}";
    }

    private static string BuildAllFailedMessage(IReadOnlyList<ModelAttemptFailure> failures)
    {
        if (failures.Count == 0)
        {
            return "Nessun modello della scala AI è riuscito a rispondere.";
        }

        string details = string.Join(" • ", failures.Select(f => $"{f.Label}: {f.Reason}"));
        return $"Nessun modello AI è riuscito a rispondere. {details}.";
    }

    private async Task<List<GeminiFunctionResult>> ExecuteToolCallsAsync(
        string conversationId,
        IReadOnlyList<GeminiFunctionCall> calls,
        string? activeApiKey,
        List<string> executedTools,
        AgentRunState runState,
        CancellationToken cancellationToken)
    {
        var results = new List<GeminiFunctionResult>(calls.Count);
        foreach (GeminiFunctionCall call in calls)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsAnyKillSwitchEngaged())
            {
                _store.AppendPolicyAuditEntry(conversationId, call.Name, ToolRiskLevel.DestructiveOrAdmin, nameof(PolicyDecision.DeniedKillSwitch), "KillSwitchActive");
                runState.RecordStep(call.Name, AgentPlanDetector.RedactToolTarget(call.Name, call.Arguments, activeApiKey), AgentStepStatus.BlockedKillSwitch, 0, "Stop emergenza attivo");
                PublishRunProgress(runState, "Bloccato dallo Stop emergenza.", call.Name);
                results.Add(new GeminiFunctionResult(call.CallId, call.Name, JsonSerializer.Serialize(new { error = "Azione bloccata dal kill switch globale." })));
                continue;
            }

            IAgentTool? tool = ResolveToolForRun(call.Name, runState);

            string redactedTarget = AgentPlanDetector.RedactToolTarget(call.Name, call.Arguments, activeApiKey);

            // Fail-closed Plan mode enforcement: never execute or prompt for non-ReadOnly tools while planning.
            if (runState.Mode == AgentRunMode.PlanModeReadOnly && (tool is null || tool.Definition.RiskLevel != ToolRiskLevel.ReadOnly))
            {
                const string planBlockMsg = "Plan mode attivo (sola lettura): includi questa azione nel piano da far approvare all'utente.";
                _store.AppendPolicyAuditEntry(
                    conversationId,
                    call.Name,
                    tool?.Definition.RiskLevel ?? ToolRiskLevel.DestructiveOrAdmin,
                    "BlockedPlanMode",
                    "PlanModeReadOnly");
                runState.RecordStep(call.Name, redactedTarget, AgentStepStatus.BlockedPlanMode, 0, "Bloccato (solo lettura in Plan mode)");
                PublishRunProgress(runState, "Azione di scrittura rimandata al piano.", call.Name);
                results.Add(new GeminiFunctionResult(call.CallId, call.Name, JsonSerializer.Serialize(new { error = planBlockMsg })));
                continue;
            }

            int stepIdx = runState.StartStep(call.Name, redactedTarget);
            PublishRunProgress(
                runState,
                $"Passo {stepIdx}: {AgentPlanDetector.FormatReadableToolName(call.Name)} ({redactedTarget})...",
                call.Name);

            var stepSw = Stopwatch.StartNew();

            PolicyEvaluation evaluation = await _policyEngine
                .EvaluateAsync(call.Name, tool, call.Arguments, activeApiKey, cancellationToken,
                    isAwayExecution: runState.IsAwayExecution,
                    isRemoteExecution: runState.IsRemoteExecution)
                .ConfigureAwait(false);

            _store.AppendPolicyAuditEntry(
                conversationId,
                call.Name,
                evaluation.RiskLevel,
                evaluation.Decision.ToString(),
                evaluation.ReasonCode);

            if (!evaluation.IsPermitted || tool is null)
            {
                stepSw.Stop();
                if (evaluation.Decision == PolicyDecision.DeniedToolNotAllowed)
                {
                    _store.AppendToolAuditEntry(
                        conversationId,
                        call.Name,
                        ToolRiskLevel.DestructiveOrAdmin,
                        isSuccess: false,
                        wasTruncated: false,
                        outputLength: 0,
                        summary: "ToolNotAllowed");
                }

                AgentStepStatus denyStatus = evaluation.Decision == PolicyDecision.DeniedKillSwitch
                    ? AgentStepStatus.BlockedKillSwitch
                    : AgentStepStatus.Denied;
                runState.CompleteStep(stepIdx, denyStatus, stepSw.ElapsedMilliseconds, evaluation.ReasonCode);
                PublishRunProgress(runState, null, call.Name);

                string refusalJson = JsonSerializer.Serialize(new { error = evaluation.UserFacingMessage });
                results.Add(new GeminiFunctionResult(call.CallId, call.Name, refusalJson));
                continue;
            }

            // Capture pre-write file snapshots for typed file-modifying tools (scoped to parent UndoRunId so subagent edits are undoable too).
            var fileUndoCaptures = new List<(string EntryId, string TargetPath)>();
            if (tool is IFileModifyingTool fileModTool && _undoService is not null)
            {
                foreach (string targetPath in fileModTool.GetTargetFilePaths(call.Arguments))
                {
                    if (!string.IsNullOrWhiteSpace(targetPath) && !Directory.Exists(targetPath))
                    {
                        string? entryId = _undoService.CaptureFileBeforeWrite(runState.UndoRunId, tool.Definition.Name, targetPath);
                        if (entryId is not null)
                        {
                            fileUndoCaptures.Add((entryId, targetPath));
                        }
                    }
                }
            }

            ToolExecutionResult execResult;
            try
            {
                execResult = await tool.ExecuteAsync(call.Arguments, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                stepSw.Stop();
                throw;
            }
            catch (Exception ex)
            {
                execResult = new ToolExecutionResult(false, string.Empty, ex.Message);
            }

            stepSw.Stop();

            bool isUndoable = false;
            if (execResult.IsSuccess && _undoService is not null)
            {
                if (fileUndoCaptures.Count > 0)
                {
                    foreach ((string entryId, string targetPath) in fileUndoCaptures)
                    {
                        _undoService.RecordFileAfterWrite(runState.UndoRunId, entryId, targetPath);
                    }

                    runState.AddUndoCount(fileUndoCaptures.Count);
                    isUndoable = true;
                }
                else if (string.Equals(tool.Definition.Name, ReversibleSettingsService.SetToolName, StringComparison.Ordinal) &&
                         TryExtractAppliedSettingChange(execResult.Output, out string settingId, out string changeId))
                {
                    _undoService.RecordSettingChange(runState.UndoRunId, tool.Definition.Name, settingId, changeId);
                    runState.AddUndoCount(1);
                    isUndoable = true;
                }
            }

            string rawPayload = execResult.IsSuccess
                ? execResult.Output
                : JsonSerializer.Serialize(new { error = execResult.ErrorMessage ?? "Errore esecuzione strumento." });

            SanitizedToolOutput sanitized = ToolOutputSanitizer.Sanitize(rawPayload, activeApiKey);
            string auditSummary = execResult.IsSuccess
                ? (sanitized.WasTruncated ? "OK (Truncated)" : "OK")
                : "ExecutionError";

            _store.AppendToolAuditEntry(
                conversationId,
                tool.Definition.Name,
                tool.Definition.RiskLevel,
                execResult.IsSuccess,
                sanitized.WasTruncated,
                sanitized.OriginalLength,
                auditSummary);

            if (execResult.IsSuccess)
            {
                executedTools.Add(tool.Definition.Name);
            }

            runState.CompleteStep(
                stepIdx,
                execResult.IsSuccess ? AgentStepStatus.Succeeded : AgentStepStatus.Failed,
                stepSw.ElapsedMilliseconds,
                execResult.IsSuccess ? (isUndoable ? "Completato (annullabile)" : "Completato") : "Errore esecuzione",
                isUndoable);
            PublishRunProgress(runState, null, call.Name);

            results.Add(new GeminiFunctionResult(call.CallId, call.Name, sanitized.Text));
        }

        return results;
    }

    private IReadOnlyList<ToolDefinition>? BuildEffectiveToolDefinitions(
        bool includeLoadSkill,
        LoadSkillTool? loadSkillTool,
        RunSubagentsTool? runSubagentsTool,
        IReadOnlyList<ToolDefinition> mcpTools)
    {
        var list = new List<ToolDefinition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (_toolRegistry is not null)
        {
            foreach (ToolDefinition def in _toolRegistry.Definitions)
            {
                if (seen.Add(def.Name))
                {
                    list.Add(def);
                }
            }
        }

        foreach (ToolDefinition def in mcpTools)
        {
            if (seen.Add(def.Name))
            {
                list.Add(def);
            }
        }

        if (includeLoadSkill && loadSkillTool is not null && seen.Add(loadSkillTool.Definition.Name))
        {
            list.Add(loadSkillTool.Definition);
        }

        if (runSubagentsTool is not null && seen.Add(runSubagentsTool.Definition.Name))
        {
            list.Add(runSubagentsTool.Definition);
        }

        return list.Count > 0 ? list : null;
    }

    private IAgentTool? ResolveToolForRun(string toolName, AgentRunState runState)
    {
        if (string.Equals(toolName, AgentDefaults.DiscoverToolsName, StringComparison.Ordinal) && runState.DiscoverTool is not null)
        {
            return runState.DiscoverTool;
        }

        if (!runState.IsSubagent &&
            string.Equals(toolName, SkillDefaults.LoadSkillToolName, StringComparison.Ordinal) &&
            runState.LoadSkillTool is not null)
        {
            return runState.LoadSkillTool;
        }

        // Fail-closed: subagents can never spawn nested subagents.
        if (!runState.IsSubagent &&
            string.Equals(toolName, AgentDefaults.RunSubagentsToolName, StringComparison.Ordinal) &&
            runState.RunSubagentsTool is not null)
        {
            return runState.RunSubagentsTool;
        }

        if (_mcpClientService is not null && _mcpClientService.TryGetTool(toolName, out IAgentTool? mcpTool) && mcpTool is not null)
        {
            return mcpTool;
        }

        IAgentTool? tool = null;
        _toolRegistry?.TryGetTool(toolName, out tool);
        return tool;
    }

    private void PublishRunProgress(AgentRunState runState, string? statusMessage, string? lastToolName)
    {
        if (runState.IsSubagent)
        {
            runState.NotifySubagentProgress(lastToolName);
            return;
        }

        PublishAgentSnapshot(runState.BuildSnapshot(AgentRunStatus.Running, statusMessage: statusMessage));
    }

    private async Task<ToolExecutionResult> ExecuteSubagentsAsync(
        AgentRunState parentRun,
        ChatConversation parentConversation,
        BrainSettings brainSettings,
        bool useBrainCascade,
        IReadOnlyList<SubagentTaskSpec> tasks,
        CancellationToken parentToken)
    {
        if (parentRun.IsSubagent)
        {
            return new ToolExecutionResult(false, string.Empty, "I subagenti non possono creare altri subagenti.");
        }

        if (!parentRun.AgentSettings.SubagentsEnabled)
        {
            return new ToolExecutionResult(false, string.Empty, "I subagenti paralleli sono disattivati nelle impostazioni.");
        }

        if (IsAnyKillSwitchEngaged())
        {
            return new ToolExecutionResult(false, string.Empty, "Subagenti bloccati dallo Stop emergenza.");
        }

        AgentSettings settings = parentRun.AgentSettings.Normalize();
        int maxParallel = settings.MaxParallelSubagents;
        int defaultSubMaxSteps = settings.SubagentMaxSteps;
        TimeSpan subTimeout = TimeSpan.FromSeconds(settings.SubagentTimeoutSeconds);

        // Subagents share base + active MCP tools (never run_subagents, never load_skill).
        IReadOnlyList<ToolDefinition> mcpTools = _mcpClientService?.GetActiveToolDefinitions() ?? [];
        IReadOnlyList<ToolDefinition>? subTools = BuildEffectiveToolDefinitions(
            includeLoadSkill: false,
            loadSkillTool: null,
            runSubagentsTool: null,
            mcpTools: mcpTools);

        var items = new List<(string SubId, SubagentTaskSpec Spec, int MaxSteps)>(tasks.Count);
        for (int i = 0; i < tasks.Count; i++)
        {
            string subId = $"sub-{parentRun.RunId[..Math.Min(6, parentRun.RunId.Length)]}-{i + 1}-{Guid.NewGuid().ToString("N")[..4]}";
            int subMaxSteps = Math.Clamp(tasks[i].MaxSteps ?? defaultSubMaxSteps, AgentDefaults.MinSubagentMaxSteps, defaultSubMaxSteps);
            items.Add((subId, tasks[i], subMaxSteps));

            parentRun.UpsertSubagent(new SubagentCardRecord(
                SubagentId: subId,
                Title: tasks[i].Title,
                Status: SubagentStatus.Queued,
                StepCount: 0,
                MaxSteps: subMaxSteps,
                ElapsedMs: 0,
                Summary: "In coda…"));
        }

        PublishAgentSnapshot(parentRun.BuildSnapshot(
            AgentRunStatus.Running,
            statusMessage: $"Avviati {items.Count} subagenti (max {maxParallel} in parallelo)…"));

        using var semaphore = new SemaphoreSlim(maxParallel, maxParallel);
        var results = new object[items.Count];

        Task[] workerTasks = new Task[items.Count];
        for (int idx = 0; idx < items.Count; idx++)
        {
            int capturedIdx = idx;
            (string subId, SubagentTaskSpec spec, int subMaxSteps) = items[capturedIdx];

            workerTasks[capturedIdx] = Task.Run(async () =>
            {
                var sw = Stopwatch.StartNew();
                using var singleStopCts = new CancellationTokenSource();
                _activeSubagentCts[subId] = singleStopCts;
                using var timeoutCts = new CancellationTokenSource(subTimeout);
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                    parentToken,
                    _policyEngine.KillSwitch.Token,
                    singleStopCts.Token,
                    timeoutCts.Token);

                bool acquired = false;
                SubagentStatus finalStatus = SubagentStatus.Failed;
                string summary = string.Empty;
                string? resultText = null;
                string? errorText = null;
                int executedSteps = 0;

                try
                {
                    await semaphore.WaitAsync(linkedCts.Token).ConfigureAwait(false);
                    acquired = true;

                    if (IsAnyKillSwitchEngaged())
                    {
                        finalStatus = SubagentStatus.BlockedKillSwitch;
                        summary = "Bloccato dallo Stop emergenza";
                        errorText = "Kill switch attivo.";
                    }
                    else
                    {
                        AgentRunState? childRunRef = null;
                        void UpdateCard(string? lastTool)
                        {
                            int steps = childRunRef?.StepCount ?? 0;
                            parentRun.UpsertSubagent(new SubagentCardRecord(
                                SubagentId: subId,
                                Title: spec.Title,
                                Status: SubagentStatus.Running,
                                StepCount: steps,
                                MaxSteps: subMaxSteps,
                                ElapsedMs: sw.ElapsedMilliseconds,
                                Summary: string.IsNullOrWhiteSpace(lastTool)
                                    ? "In esecuzione…"
                                    : $"Usa: {AgentPlanDetector.FormatReadableToolName(lastTool)}",
                                LastToolName: lastTool));
                            PublishAgentSnapshot(parentRun.BuildSnapshot(AgentRunStatus.Running));
                        }

                        var childRun = new AgentRunState(
                            RunId: subId,
                            ConversationId: parentConversation.Id,
                            Mode: parentRun.Mode == AgentRunMode.PlanModeReadOnly ? AgentRunMode.PlanModeReadOnly : AgentRunMode.Normal,
                            MaxSteps: subMaxSteps,
                            TotalTimeout: subTimeout,
                            AgentSettings: settings,
                            PlanReason: string.Empty,
                            isSubagent: true,
                            undoRunId: parentRun.UndoRunId,
                            onParentUndoIncrement: parentRun.AddUndoCount,
                            onSubagentProgress: UpdateCard)
                        {
                            IsRemoteExecution = parentRun.IsRemoteExecution,
                            IsAwayExecution = parentRun.IsAwayExecution
                        };
                        childRunRef = childRun;

                        UpdateCard(null);

                        ChatConversation isolatedConv = parentConversation with { LastInteractionId = null };
                        var syntheticUserMsg = new ChatMessage(
                            Id: 0,
                            ConversationId: parentConversation.Id,
                            Role: "user",
                            Content: $"Sotto-compito: {spec.Title}\n\n{spec.Instruction}",
                            Model: null,
                            CreatedUtc: DateTimeOffset.UtcNow);

                        ChatIntentClassification subClassification = new(ChatIntent.PcAction, ChatIntentRouter.Classify(spec.Instruction).Categories, false);
                        TurnExecutionOutcome subOutcome = await ExecuteWithOptionalEscalationAsync(
                            isolatedConv,
                            syntheticUserMsg,
                            priorMessages: [],
                            subClassification,
                            subTools,
                            brainSettings,
                            useBrainCascade,
                            childRun,
                            linkedCts.Token).ConfigureAwait(false);

                        executedSteps = childRun.StepCount;
                        if (childRun.HitMaxSteps)
                        {
                            finalStatus = SubagentStatus.MaxStepsReached;
                            summary = $"Limite passi ({subMaxSteps}) raggiunto";
                            errorText = subOutcome.Result.Message;
                        }
                        else if (subOutcome.Result.IsSuccess)
                        {
                            finalStatus = SubagentStatus.Completed;
                            summary = executedSteps > 0 ? $"Completato ({executedSteps} passi)" : "Completato";
                            resultText = ToolOutputSanitizer.Sanitize(subOutcome.Result.ReplyText ?? string.Empty, null, maxChars: 4000).Text;
                        }
                        else
                        {
                            finalStatus = SubagentStatus.Failed;
                            summary = "Errore esecuzione";
                            errorText = ToolOutputSanitizer.Sanitize(subOutcome.Result.Message ?? "Errore subagente.", null, maxChars: 400).Text;
                        }
                    }
                }
                catch (OperationCanceledException) when (IsAnyKillSwitchEngaged())
                {
                    finalStatus = SubagentStatus.BlockedKillSwitch;
                    summary = "Stop emergenza";
                    errorText = "Interrotto dallo Stop emergenza.";
                }
                catch (OperationCanceledException) when (singleStopCts.IsCancellationRequested)
                {
                    finalStatus = SubagentStatus.Cancelled;
                    summary = "Fermato dall'utente";
                    errorText = "Subagente fermato manualmente dall'utente.";
                }
                catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
                {
                    finalStatus = SubagentStatus.TimedOut;
                    summary = $"Timeout ({settings.SubagentTimeoutSeconds}s)";
                    errorText = $"Tempo massimo del subagente superato ({settings.SubagentTimeoutSeconds}s).";
                }
                catch (OperationCanceledException)
                {
                    finalStatus = SubagentStatus.Cancelled;
                    summary = "Annullato";
                    errorText = "Annullato con il lavoro principale.";
                }
                catch (Exception ex)
                {
                    finalStatus = SubagentStatus.Failed;
                    summary = "Errore";
                    errorText = SecretRedactor.Redact(ex.Message, null);
                }
                finally
                {
                    sw.Stop();
                    _activeSubagentCts.TryRemove(subId, out _);
                    if (acquired)
                    {
                        semaphore.Release();
                    }

                    parentRun.UpsertSubagent(new SubagentCardRecord(
                        SubagentId: subId,
                        Title: spec.Title,
                        Status: finalStatus,
                        StepCount: executedSteps,
                        MaxSteps: subMaxSteps,
                        ElapsedMs: sw.ElapsedMilliseconds,
                        Summary: summary));
                    PublishAgentSnapshot(parentRun.BuildSnapshot(AgentRunStatus.Running));

                    _store.RecordAgentAudit(
                        parentRun.RunId,
                        "subagent_run",
                        finalStatus.ToString(),
                        executedSteps,
                        sw.ElapsedMilliseconds,
                        $"sub={subId},maxSteps={subMaxSteps}");
                }

                results[capturedIdx] = new
                {
                    id = subId,
                    title = spec.Title,
                    status = finalStatus.ToString(),
                    steps = executedSteps,
                    duration_ms = sw.ElapsedMilliseconds,
                    result = resultText,
                    error = errorText
                };
            }, CancellationToken.None);
        }

        await Task.WhenAll(workerTasks).ConfigureAwait(false);

        string payload = JsonSerializer.Serialize(new
        {
            max_parallel = maxParallel,
            total = items.Count,
            notice = "Verifica sempre i risultati dei subagenti prima di rispondere all'utente.",
            subagents = results
        });

        return new ToolExecutionResult(true, payload);
    }

    private static bool TryExtractAppliedSettingChange(string jsonOutput, out string settingId, out string changeId)
    {
        settingId = string.Empty;
        changeId = string.Empty;
        if (string.IsNullOrWhiteSpace(jsonOutput))
        {
            return false;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(jsonOutput);
            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("outcome", out JsonElement outEl) &&
                string.Equals(outEl.GetString(), "Applied", StringComparison.OrdinalIgnoreCase) &&
                root.TryGetProperty("change_id", out JsonElement idEl) &&
                idEl.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(idEl.GetString()))
            {
                changeId = idEl.GetString()!;
                settingId = root.TryGetProperty("setting", out JsonElement setEl) && setEl.ValueKind == JsonValueKind.String
                    ? setEl.GetString() ?? string.Empty
                    : string.Empty;
                return true;
            }
        }
        catch (JsonException)
        {
            // Ignore malformed tool output.
        }

        return false;
    }

    internal static string BuildConversationTitle(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "Nuova chat";
        }

        string singleLine = string.Join(
            ' ',
            message.Split(['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        if (string.IsNullOrWhiteSpace(singleLine))
        {
            return "Nuova chat";
        }

        // Map known slash commands to friendly titles.
        if (singleLine.StartsWith('/'))
        {
            string lower = singleLine.ToLowerInvariant();
            if (lower == "/health") return "Stato salute PC";
            if (lower.StartsWith("/disk", StringComparison.Ordinal)) return "Analisi spazio disco";
            if (lower == "/clean") return "Pulizia file temporanei";
            if (lower == "/report") return "Report stato PC";
            if (lower == "/diagnosi") return "Autodiagnosi Grail";
            singleLine = singleLine.TrimStart('/').Trim();
        }

        // Strip common conversational filler prefixes so the title reflects the topic.
        string[] fillers =
        [
            "hey grail,", "hey grail", "ciao grail,", "ciao grail", "ehi grail,", "ehi grail",
            "grail,", "grail ", "ciao,", "ciao ", "buongiorno,", "buongiorno ", "buonasera,", "buonasera ",
            "salve,", "salve ", "per favore,", "per favore ", "per piacere ",
            "mi puoi ", "potresti ", "puoi ", "mi dici ", "dimmi ", "vorrei ", "voglio ", "riesci a "
        ];

        string cleaned = singleLine;
        bool stripped;
        do
        {
            stripped = false;
            foreach (string filler in fillers)
            {
                if (cleaned.StartsWith(filler, StringComparison.OrdinalIgnoreCase) && cleaned.Length > filler.Length + 3)
                {
                    cleaned = cleaned[filler.Length..].TrimStart(' ', ',', ':', '-', '–');
                    stripped = true;
                    break;
                }
            }
        }
        while (stripped);

        // Strip basic markdown markers and extra whitespace.
        cleaned = cleaned.Replace("**", string.Empty, StringComparison.Ordinal)
                         .Replace("__", string.Empty, StringComparison.Ordinal)
                         .Replace('`', ' ')
                         .Trim();
        cleaned = string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            cleaned = singleLine;
        }

        cleaned = char.ToUpper(cleaned[0], System.Globalization.CultureInfo.CurrentCulture) + cleaned[1..];
        if (cleaned.Length <= 44)
        {
            return cleaned;
        }

        int cut = cleaned.LastIndexOf(' ', 43);
        if (cut < 20)
        {
            cut = 43;
        }

        return cleaned[..cut].TrimEnd(' ', ',', ';', ':') + "…";
    }

    private sealed record ModelAttemptFailure(string Label, string Reason, bool IsMissingKey);

    private sealed record TurnExecutionOutcome(
        GeminiChatResult Result,
        int ExecutedToolRounds,
        int EstimatedTokens,
        int ToolsCount,
        int HistoryCount,
        bool WasEscalated,
        bool HadFallback,
        string AuditSummary,
        bool UsedEmergencyQuotaMode = false,
        IReadOnlyList<string>? ExecutedToolNames = null);

    private sealed class AgentRunState(
        string RunId,
        string ConversationId,
        AgentRunMode Mode,
        int MaxSteps,
        TimeSpan TotalTimeout,
        AgentSettings AgentSettings,
        string PlanReason,
        bool isSubagent = false,
        string? undoRunId = null,
        Action<int>? onParentUndoIncrement = null,
        Action<string?>? onSubagentProgress = null)
    {
        private readonly Lock _lock = new();
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly List<AgentStepRecord> _steps = [];
        private readonly List<SubagentCardRecord> _subagents = [];
        private readonly List<ToolDefinition> _activeTools = [];
        private readonly HashSet<string> _activeToolNames = new(StringComparer.Ordinal);
        private readonly Action<int>? _onParentUndoIncrement = onParentUndoIncrement;
        private readonly Action<string?>? _onSubagentProgress = onSubagentProgress;
        private bool _toolsChanged;
        private int _undoCount;

        public string RunId { get; } = RunId;
        public string UndoRunId { get; } = string.IsNullOrWhiteSpace(undoRunId) ? RunId : undoRunId;
        public bool IsSubagent { get; } = isSubagent;
        public string ConversationId { get; } = ConversationId;
        public AgentRunMode Mode { get; } = Mode;
        public int MaxSteps { get; } = MaxSteps;
        public TimeSpan TotalTimeout { get; } = TotalTimeout;
        public AgentSettings AgentSettings { get; } = AgentSettings;
        public string PlanReason { get; } = PlanReason;
        public DiscoverToolsTool? DiscoverTool { get; private set; }
        public LoadSkillTool? LoadSkillTool { get; set; }
        public RunSubagentsTool? RunSubagentsTool { get; set; }
        public string? ScreenContextPromptBlock { get; set; }
        public string? ExplicitSkillPromptBlock { get; set; }
        public string? ExplicitSkillSlug { get; set; }
        public bool IsRemoteExecution { get; set; }
        public bool IsAwayExecution { get; set; }
        public bool UsedProgressiveDiscovery { get; private set; }
        public bool HitMaxSteps { get; set; }
        public int UndoCount => Volatile.Read(ref _undoCount);

        public void AddUndoCount(int delta)
        {
            if (delta <= 0) return;
            Interlocked.Add(ref _undoCount, delta);
            _onParentUndoIncrement?.Invoke(delta);
        }

        public void NotifySubagentProgress(string? lastToolName) =>
            _onSubagentProgress?.Invoke(lastToolName);

        public int StepCount { get { lock (_lock) { return _steps.Count; } } }
        public IReadOnlyList<AgentStepRecord> Steps { get { lock (_lock) { return _steps.ToList(); } } }
        public IReadOnlyList<SubagentCardRecord> Subagents { get { lock (_lock) { return _subagents.ToList(); } } }

        public void UpsertSubagent(SubagentCardRecord card)
        {
            lock (_lock)
            {
                int idx = _subagents.FindIndex(s => string.Equals(s.SubagentId, card.SubagentId, StringComparison.Ordinal));
                if (idx >= 0)
                {
                    _subagents[idx] = card;
                }
                else
                {
                    _subagents.Add(card);
                }
            }
        }

        public void ConfigureTools(IReadOnlyList<ToolDefinition> initialTools, DiscoverToolsTool? discoverTool, bool usedProgressiveDiscovery)
        {
            lock (_lock)
            {
                DiscoverTool = discoverTool;
                UsedProgressiveDiscovery = usedProgressiveDiscovery;
                _activeTools.Clear();
                _activeToolNames.Clear();
                foreach (ToolDefinition t in initialTools)
                {
                    if (_activeToolNames.Add(t.Name))
                    {
                        _activeTools.Add(ChatIntentRouter.CompactTool(t));
                    }
                }

                _toolsChanged = false;
            }
        }

        public void AddDiscoveredTools(IReadOnlyList<ToolDefinition> discovered)
        {
            lock (_lock)
            {
                foreach (ToolDefinition t in discovered)
                {
                    if (_activeToolNames.Add(t.Name))
                    {
                        _activeTools.Add(ChatIntentRouter.CompactTool(t));
                        _toolsChanged = true;
                    }
                }
            }
        }

        public IReadOnlyList<ToolDefinition>? GetCurrentTools(IReadOnlyList<ToolDefinition>? fallback)
        {
            lock (_lock)
            {
                if (!UsedProgressiveDiscovery || !_toolsChanged)
                {
                    return fallback;
                }

                _toolsChanged = false;
                return _activeTools.Count > 0 ? _activeTools.ToList() : null;
            }
        }

        public int StartStep(string toolName, string redactedTarget)
        {
            lock (_lock)
            {
                int idx = _steps.Count + 1;
                _steps.Add(new AgentStepRecord(idx, toolName, redactedTarget, AgentStepStatus.Running, 0, "In corso…"));
                return idx;
            }
        }

        public void RecordStep(string toolName, string redactedTarget, AgentStepStatus status, long durationMs, string summary)
        {
            lock (_lock)
            {
                int idx = _steps.Count + 1;
                _steps.Add(new AgentStepRecord(idx, toolName, redactedTarget, status, durationMs, summary));
            }
        }

        public void CompleteStep(int stepIndex, AgentStepStatus status, long durationMs, string summary, bool isUndoable = false)
        {
            lock (_lock)
            {
                int pos = stepIndex - 1;
                if (pos >= 0 && pos < _steps.Count)
                {
                    _steps[pos] = _steps[pos] with
                    {
                        Status = status,
                        DurationMs = Math.Max(0, durationMs),
                        OutcomeSummary = summary,
                        IsUndoable = isUndoable
                    };
                }
            }
        }

        public void MarkRunningStep(AgentStepStatus status, string summary)
        {
            lock (_lock)
            {
                for (int i = 0; i < _steps.Count; i++)
                {
                    if (_steps[i].Status == AgentStepStatus.Running)
                    {
                        _steps[i] = _steps[i] with { Status = status, OutcomeSummary = summary };
                    }
                }
            }
        }

        public AgentRunSummary BuildSummary(AgentRunStatus status)
        {
            lock (_lock)
            {
                var done = new List<string>();
                var notDone = new List<string>();

                foreach (AgentStepRecord step in _steps)
                {
                    string label = $"{AgentPlanDetector.FormatReadableToolName(step.ToolName)} ({step.RedactedTarget})";
                    if (step.Status == AgentStepStatus.Succeeded)
                    {
                        done.Add(label);
                    }
                    else if (step.Status != AgentStepStatus.Running)
                    {
                        notDone.Add($"{label}: {step.OutcomeSummary}");
                    }
                }

                string headline = status switch
                {
                    AgentRunStatus.AwaitingPlanApproval => "Piano pronto in sola lettura",
                    AgentRunStatus.Completed => done.Count > 0 ? $"Lavoro completato ({done.Count} passi)" : "Completato",
                    AgentRunStatus.MaxStepsReached => $"Fermato al limite di {MaxSteps} passi",
                    AgentRunStatus.TimedOut => "Tempo massimo superato",
                    AgentRunStatus.CancelledByUser => "Annullato dall'utente",
                    AgentRunStatus.BlockedKillSwitch => "Bloccato dallo Stop emergenza",
                    _ => "Lavoro interrotto con errori"
                };

                return new AgentRunSummary(done, notDone, headline);
            }
        }

        public AgentRunSnapshot BuildSnapshot(
            AgentRunStatus status,
            AgentRunSummary? summary = null,
            AgentPendingPlan? pendingPlan = null,
            string? undoGroupId = null,
            bool canUndo = false,
            string? statusMessage = null)
        {
            lock (_lock)
            {
                return new AgentRunSnapshot(
                    RunId: RunId,
                    ConversationId: ConversationId,
                    Mode: Mode,
                    Status: status,
                    StepCount: _steps.Count,
                    MaxSteps: MaxSteps,
                    ElapsedMs: _stopwatch.ElapsedMilliseconds,
                    Steps: _steps.ToList(),
                    Summary: summary,
                    PendingPlan: pendingPlan,
                    UndoGroupId: undoGroupId,
                    CanUndo: canUndo,
                    StatusMessage: statusMessage,
                    Subagents: _subagents.Count > 0 ? _subagents.ToList() : null);
            }
        }
    }
}
