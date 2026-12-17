using System.Text;
using System.Text.Json;
using Grail.Core.Brain;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Groq;
using Grail.Core.Memory;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;

namespace Grail.Core.Chat;

public sealed record ChatTurnResult(
    ChatMessage UserMessage,
    ChatMessage? AssistantMessage,
    GeminiChatResult ApiResult,
    string? MemoryNotice = null);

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
    int maxToolRounds = 4,
    PolicyEngine? policyEngine = null,
    GroqApiKeyStore? groqKeyStore = null,
    GroqClient? groqClient = null,
    ChatRoutingOptions? routingOptions = null,
    TimeSpan? perAttemptTimeout = null,
    BrainConfigStore? brainConfigStore = null,
    OpenAiCompatibleClient? openAiClient = null,
    MemoryService? memoryService = null)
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
    private readonly ChatRoutingOptions _routingOptions = routingOptions ?? new ChatRoutingOptions();
    private readonly TimeSpan _perAttemptTimeout = perAttemptTimeout is { TotalMilliseconds: > 0 } t
        ? t
        : DefaultPerAttemptTimeout;
    private readonly int _maxToolRounds = maxToolRounds > 0
        ? maxToolRounds
        : throw new ArgumentOutOfRangeException(nameof(maxToolRounds), "maxToolRounds deve essere positivo.");

    public KillSwitch KillSwitch => _policyEngine.KillSwitch;
    public MemoryService? MemoryService => _memoryService;
    public event EventHandler<BrainSettings>? BrainSelectionChanged;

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

    public async Task<ChatTurnResult> SendMessageAsync(
        string conversationId,
        string userMessage,
        CancellationToken cancellationToken = default)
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

        IReadOnlyList<ChatMessage> priorMessages = _store.GetMessages(conversation.Id);
        ChatMessage savedUserMessage = _store.AddMessage(conversation.Id, "user", userMessage);
        if (string.Equals(conversation.Title, "Nuova chat", StringComparison.OrdinalIgnoreCase))
        {
            string autoTitle = BuildConversationTitle(savedUserMessage.Content);
            if (!string.IsNullOrWhiteSpace(autoTitle))
            {
                _store.UpdateConversationTitle(conversation.Id, autoTitle);
            }
        }

        string defaultModelLabel = _keyStore.ResolveModel();

        if (_policyEngine.KillSwitch.IsEngaged)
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

        ChatIntentClassification classification = ChatIntentRouter.Classify(savedUserMessage.Content);

        // Layer 2 memory: handle explicit "ricordati..." requests before calling any AI provider.
        MemoryRememberResult? rememberResult = _memoryService?.TryHandleRememberInChat(savedUserMessage.Content);
        if (rememberResult is { RefusedForSecret: true })
        {
            string refusalText = rememberResult.UserNotice
                ?? "Per sicurezza non salvo password, chiavi API, token o dati sensibili nella memoria.";
            ChatMessage refusalMsg = _store.AddMessage(conversation.Id, "model", refusalText, "Grail · Memoria");
            var refusalApi = new GeminiChatResult(true, "Grail · Memoria", refusalText, GeminiConnectionErrorKind.None, ReplyText: refusalText);
            return new ChatTurnResult(savedUserMessage, refusalMsg, refusalApi, rememberResult.UserNotice);
        }

        BrainSettings brainSettings = GetBrainSettings();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _policyEngine.KillSwitch.Token);
        IReadOnlyList<ToolDefinition>? availableTools = _toolRegistry?.Definitions;
        bool useBrainCascade = _groqClient is not null || _openAiClient is not null || _brainConfigStore is not null;

        TurnExecutionOutcome outcome;
        try
        {
            outcome = await ExecuteWithOptionalEscalationAsync(
                conversation,
                savedUserMessage,
                priorMessages,
                classification,
                availableTools,
                brainSettings,
                useBrainCascade,
                linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_policyEngine.KillSwitch.IsEngaged && !cancellationToken.IsCancellationRequested)
        {
            _store.AppendPolicyAuditEntry(
                conversation.Id,
                "chat_turn",
                ToolRiskLevel.ReadOnly,
                nameof(PolicyDecision.DeniedKillSwitch),
                "KillSwitchCancelledInFlight");
            var cancelled = new GeminiChatResult(
                false,
                defaultModelLabel,
                "Operazione interrotta immediatamente dal kill switch globale.",
                GeminiConnectionErrorKind.ApiError);
            return new ChatTurnResult(savedUserMessage, null, cancelled);
        }

        GeminiChatResult apiResult = outcome.Result;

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
            summary: outcome.AuditSummary);

        ChatMessage? savedAssistantMessage = null;
        if (apiResult.IsSuccess)
        {
            if (!string.IsNullOrWhiteSpace(apiResult.InteractionId))
            {
                _store.UpdateLastInteractionId(conversation.Id, apiResult.InteractionId);
            }

            if (!string.IsNullOrWhiteSpace(apiResult.ReplyText))
            {
                savedAssistantMessage = _store.AddMessage(
                    conversation.Id,
                    "model",
                    apiResult.ReplyText,
                    apiResult.Model,
                    apiResult.FallbackReason);
            }

            // Layer 3 memory: prudent aggregate habit observation (counts only, never raw content).
            _memoryService?.ObserveTurn(
                classification.Intent.ToString(),
                savedUserMessage.Content,
                outcome.ExecutedToolNames);
        }

        return new ChatTurnResult(savedUserMessage, savedAssistantMessage, apiResult, rememberResult?.UserNotice);
    }

    private async Task<TurnExecutionOutcome> ExecuteWithOptionalEscalationAsync(
        ChatConversation conversation,
        ChatMessage savedUserMessage,
        IReadOnlyList<ChatMessage> priorMessages,
        ChatIntentClassification classification,
        IReadOnlyList<ToolDefinition>? availableTools,
        BrainSettings brainSettings,
        bool useBrainCascade,
        CancellationToken cancellationToken)
    {
        TurnExecutionOutcome first = useBrainCascade
            ? await ExecuteBrainTurnAsync(conversation, savedUserMessage, priorMessages, classification, availableTools, brainSettings, isEscalated: false, cancellationToken).ConfigureAwait(false)
            : await ExecuteSingleGeminiTurnAsync(conversation, savedUserMessage, priorMessages, classification, availableTools, brainSettings, isEscalated: false, cancellationToken).ConfigureAwait(false);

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
            ? await ExecuteBrainTurnAsync(conversation, savedUserMessage, priorMessages, classification, availableTools, brainSettings, isEscalated: true, cancellationToken).ConfigureAwait(false)
            : await ExecuteSingleGeminiTurnAsync(conversation, savedUserMessage, priorMessages, classification, availableTools, brainSettings, isEscalated: true, cancellationToken).ConfigureAwait(false);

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
        bool emergencyQuotaMode)
    {
        int effectiveBudget = emergencyQuotaMode
            ? Math.Min(baseBudget, _routingOptions.EmergencyInputTokenBudget)
            : baseBudget;

        string? memoryContext = _memoryService?.BuildPromptContextIfAllowed(providerKey, currentUserMessage, compactOnly: emergencyQuotaMode);
        string? existingSummary = _memoryService?.GetEpisodicSummary(conversationId)?.SummaryText;

        PreparedChatPayload payload = ChatIntentRouter.PreparePayload(
            classification,
            currentUserMessage,
            priorMessages,
            availableTools,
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
                        availableTools,
                        effectiveBudget,
                        isEscalated,
                        _routingOptions,
                        emergencyQuotaMode,
                        memoryContext,
                        updated.SummaryText);
                }
            }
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
            emergencyMode);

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

        // Reuse server-side interaction ID only when there is no local memory/summary override and no emergency starvation.
        string? previousInteractionId = (_memoryService is null && !emergencyMode)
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
                    availableTools, _routingOptions.GeminiInputTokenBudget, isEscalated, emergencyMode);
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
                            availableTools, _routingOptions.GeminiInputTokenBudget, isEscalated, emergencyQuotaMode: true)
                        : geminiPayload;
                    lastPayload = stepPayload;

                    var executedTools = new List<string>();
                    var (geminiResult, executedToolRounds) = await RunGeminiModelLoopAsync(
                        conversation.Id, stepPayload, geminiResolution.ApiKey, targetModel,
                        previousInteractionId: null, executedTools, cancellationToken).ConfigureAwait(false);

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
                    availableTools, _routingOptions.FreeTierInputTokenBudget, isEscalated, emergencyMode);
                lastPayload = groqPayload;
                providerAttempts++;

                var executedTools = new List<string>();
                var (groqResult, executedToolRounds) = await RunGroqModelLoopAsync(
                    conversation.Id, groqPayload, groqResolution.ApiKey!, groqModel, executedTools, cancellationToken).ConfigureAwait(false);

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
                    availableTools, _routingOptions.OpenRouterInputTokenBudget, isEscalated, emergencyMode);
                lastPayload = orPayload;
                providerAttempts++;

                var endpoint = new Uri(BrainDefaults.OpenRouterBaseUrl + "/chat/completions");
                var executedTools = new List<string>();
                var (orResult, executedToolRounds) = await RunOpenAiCompatibleLoopAsync(
                    conversation.Id, orPayload, endpoint, "OpenRouter", "openrouter",
                    orResolution.ApiKey, orModel, requireApiKey: true, OpenRouterHeaders, executedTools, cancellationToken).ConfigureAwait(false);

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
                    availableTools, _routingOptions.CustomInputTokenBudget, isEscalated, emergencyMode);
                lastPayload = customPayload;
                providerAttempts++;

                var executedTools = new List<string>();
                var (customResult, executedToolRounds) = await RunOpenAiCompatibleLoopAsync(
                    conversation.Id, customPayload, endpoint!, custom.Name, "custom",
                    customKey?.ApiKey, customModel, requireApiKey: !isLoopback, extraHeaders: null, executedTools, cancellationToken).ConfigureAwait(false);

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
            if (rounds >= _maxToolRounds)
            {
                apiResult = new GeminiChatResult(
                    IsSuccess: false,
                    Model: apiResult.Model,
                    Message: $"Limite massimo di chiamate agli strumenti ({_maxToolRounds}) raggiunto per questo turno.",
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
                conversationId, apiResult.FunctionCalls, apiKey, executedTools, cancellationToken).ConfigureAwait(false);
            rounds++;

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
            if (rounds >= _maxToolRounds)
            {
                apiResult = new GeminiChatResult(
                    IsSuccess: false,
                    Model: apiResult.Model,
                    Message: $"Limite massimo di chiamate agli strumenti ({_maxToolRounds}) raggiunto per questo turno.",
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
                cancellationToken).ConfigureAwait(false);
            rounds++;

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
            if (rounds >= _maxToolRounds)
            {
                apiResult = new GeminiChatResult(
                    IsSuccess: false,
                    Model: apiResult.Model,
                    Message: $"Limite massimo di chiamate agli strumenti ({_maxToolRounds}) raggiunto per questo turno.",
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
                cancellationToken).ConfigureAwait(false);
            rounds++;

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
        CancellationToken cancellationToken)
    {
        var results = new List<GeminiFunctionResult>(calls.Count);
        foreach (GeminiFunctionCall call in calls)
        {
            IAgentTool? tool = null;
            _toolRegistry?.TryGetTool(call.Name, out tool);

            PolicyEvaluation evaluation = await _policyEngine
                .EvaluateAsync(call.Name, tool, call.Arguments, activeApiKey, cancellationToken)
                .ConfigureAwait(false);

            _store.AppendPolicyAuditEntry(
                conversationId,
                call.Name,
                evaluation.RiskLevel,
                evaluation.Decision.ToString(),
                evaluation.ReasonCode);

            if (!evaluation.IsPermitted || tool is null)
            {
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

                string refusalJson = JsonSerializer.Serialize(new { error = evaluation.UserFacingMessage });
                results.Add(new GeminiFunctionResult(call.CallId, call.Name, refusalJson));
                continue;
            }

            ToolExecutionResult execResult;
            try
            {
                execResult = await tool.ExecuteAsync(call.Arguments, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                execResult = new ToolExecutionResult(false, string.Empty, ex.Message);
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

            results.Add(new GeminiFunctionResult(call.CallId, call.Name, sanitized.Text));
        }

        return results;
    }

    private static string BuildConversationTitle(string message)
    {
        string singleLine = string.Join(
            ' ',
            message.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (singleLine.Length <= 48)
        {
            return singleLine;
        }

        return singleLine[..47].TrimEnd() + "…";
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
}
