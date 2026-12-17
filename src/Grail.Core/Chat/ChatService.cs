using System.Text;
using System.Text.Json;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Groq;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;

namespace Grail.Core.Chat;

public sealed record ChatTurnResult(
    ChatMessage UserMessage,
    ChatMessage? AssistantMessage,
    GeminiChatResult ApiResult);

/// <summary>
/// Coordinates Grail Chat across the AI ladder (Groq free tier -> Gemini 3.8 Flash -> Gemini 3.5 Flash-Lite),
/// deterministic intent routing, token-budget trimming, policy-checked function calling, global kill switch,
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
    TimeSpan? perAttemptTimeout = null)
{
    public static readonly TimeSpan DefaultPerAttemptTimeout = TimeSpan.FromSeconds(30);

    private readonly GeminiApiKeyStore _keyStore = keyStore ?? throw new ArgumentNullException(nameof(keyStore));
    private readonly GeminiClient _geminiClient = geminiClient ?? throw new ArgumentNullException(nameof(geminiClient));
    private readonly SqliteChatStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly ToolRegistry? _toolRegistry = toolRegistry;
    private readonly PolicyEngine _policyEngine = policyEngine ?? new PolicyEngine(new KillSwitch());
    private readonly GroqApiKeyStore? _groqKeyStore = groqKeyStore;
    private readonly GroqClient? _groqClient = groqClient;
    private readonly ChatRoutingOptions _routingOptions = routingOptions ?? new ChatRoutingOptions();
    private readonly TimeSpan _perAttemptTimeout = perAttemptTimeout is { TotalMilliseconds: > 0 } t
        ? t
        : DefaultPerAttemptTimeout;
    private readonly int _maxToolRounds = maxToolRounds > 0
        ? maxToolRounds
        : throw new ArgumentOutOfRangeException(nameof(maxToolRounds), "maxToolRounds deve essere positivo.");

    public KillSwitch KillSwitch => _policyEngine.KillSwitch;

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
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _policyEngine.KillSwitch.Token);
        IReadOnlyList<ToolDefinition>? availableTools = _toolRegistry?.Definitions;
        bool useLadder = _groqClient is not null;

        TurnExecutionOutcome outcome;
        try
        {
            outcome = await ExecuteWithOptionalEscalationAsync(
                conversation,
                savedUserMessage,
                priorMessages,
                classification,
                availableTools,
                useLadder,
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
        }

        return new ChatTurnResult(savedUserMessage, savedAssistantMessage, apiResult);
    }

    private async Task<TurnExecutionOutcome> ExecuteWithOptionalEscalationAsync(
        ChatConversation conversation,
        ChatMessage savedUserMessage,
        IReadOnlyList<ChatMessage> priorMessages,
        ChatIntentClassification classification,
        IReadOnlyList<ToolDefinition>? availableTools,
        bool useLadder,
        CancellationToken cancellationToken)
    {
        TurnExecutionOutcome first = useLadder
            ? await ExecuteAiLadderTurnAsync(conversation, savedUserMessage, priorMessages, classification, availableTools, isEscalated: false, cancellationToken).ConfigureAwait(false)
            : await ExecuteSingleGeminiTurnAsync(conversation, savedUserMessage, priorMessages, classification, availableTools, isEscalated: false, cancellationToken).ConfigureAwait(false);

        bool canEscalate = classification.Intent != ChatIntent.PcAction
            && availableTools is { Count: > 0 }
            && first.Result.IsSuccess
            && first.ExecutedToolRounds == 0
            && ChatIntentRouter.ModelRequestsTools(first.Result.ReplyText);

        if (!canEscalate)
        {
            return first;
        }

        // Retry strictly once in full mode when the lightweight path replies that tools are needed.
        TurnExecutionOutcome escalated = useLadder
            ? await ExecuteAiLadderTurnAsync(conversation, savedUserMessage, priorMessages, classification, availableTools, isEscalated: true, cancellationToken).ConfigureAwait(false)
            : await ExecuteSingleGeminiTurnAsync(conversation, savedUserMessage, priorMessages, classification, availableTools, isEscalated: true, cancellationToken).ConfigureAwait(false);

        string summary = escalated.HadFallback ? "EscalatedFallbackSuccess" : (escalated.Result.IsSuccess ? "EscalatedOK" : "EscalatedFailed");
        return escalated with { WasEscalated = true, AuditSummary = summary };
    }

    private async Task<TurnExecutionOutcome> ExecuteSingleGeminiTurnAsync(
        ChatConversation conversation,
        ChatMessage savedUserMessage,
        IReadOnlyList<ChatMessage> priorMessages,
        ChatIntentClassification classification,
        IReadOnlyList<ToolDefinition>? availableTools,
        bool isEscalated,
        CancellationToken cancellationToken)
    {
        string model = _keyStore.ResolveModel();
        PreparedChatPayload payload = ChatIntentRouter.PreparePayload(
            classification,
            savedUserMessage.Content,
            priorMessages,
            availableTools,
            _routingOptions.GeminiInputTokenBudget,
            isEscalated,
            _routingOptions);

        ApiKeyResolution resolution;
        try
        {
            resolution = _keyStore.ResolveApiKey();
        }
        catch (InvalidOperationException ex)
        {
            _store.AppendAuditEntry("chat", model, isSuccess: false, httpStatusCode: null, GeminiConnectionErrorKind.ApiError);
            var err = new GeminiChatResult(false, model, ex.Message, GeminiConnectionErrorKind.ApiError);
            return new TurnExecutionOutcome(err, 0, payload.EstimatedTokens, payload.Tools.Count, payload.IncludedHistory.Count, isEscalated, false, "KeyUnreadable");
        }

        string? previousInteractionId = (classification.Intent == ChatIntent.GeneralQuestion && !isEscalated)
            ? null
            : conversation.LastInteractionId;

        var (result, rounds) = await RunGeminiModelLoopAsync(
            conversation.Id,
            payload,
            resolution.ApiKey,
            model,
            previousInteractionId,
            cancellationToken).ConfigureAwait(false);

        return new TurnExecutionOutcome(
            result,
            rounds,
            payload.EstimatedTokens,
            payload.Tools.Count,
            payload.IncludedHistory.Count,
            isEscalated,
            HadFallback: false,
            AuditSummary: result.IsSuccess ? "OK" : result.ErrorKind.ToString());
    }

    private async Task<TurnExecutionOutcome> ExecuteAiLadderTurnAsync(
        ChatConversation conversation,
        ChatMessage savedUserMessage,
        IReadOnlyList<ChatMessage> priorMessages,
        ChatIntentClassification classification,
        IReadOnlyList<ToolDefinition>? availableTools,
        bool isEscalated,
        CancellationToken cancellationToken)
    {
        var failures = new List<ModelAttemptFailure>();
        bool anyRealFailure = false;
        bool groqAttempted = false;
        GeminiChatResult? lastFailure = null;
        PreparedChatPayload? lastPayload = null;

        // 1) Step 1: Groq free tier (default openai/gpt-oss-120b) when Groq key is configured.
        if (_groqKeyStore is not null && _groqClient is not null)
        {
            ApiKeyResolution? groqResolution = null;
            bool groqKeyUnreadable = false;
            try
            {
                groqResolution = _groqKeyStore.ResolveApiKey();
            }
            catch (InvalidOperationException)
            {
                groqKeyUnreadable = true;
            }

            if (groqResolution is { IsConfigured: true })
            {
                groqAttempted = true;
                string groqModel = _groqKeyStore.ResolveModel();
                PreparedChatPayload groqPayload = ChatIntentRouter.PreparePayload(
                    classification,
                    savedUserMessage.Content,
                    priorMessages,
                    availableTools,
                    _routingOptions.FreeTierInputTokenBudget,
                    isEscalated,
                    _routingOptions);
                lastPayload = groqPayload;

                var (groqResult, executedToolRounds) = await RunGroqModelLoopAsync(
                    conversation.Id,
                    groqPayload,
                    groqResolution.ApiKey!,
                    groqModel,
                    cancellationToken).ConfigureAwait(false);

                if (groqResult.IsSuccess)
                {
                    string displayModel = $"Groq · {groqResult.Model}";
                    var success = groqResult with
                    {
                        Model = displayModel,
                        Message = $"Risposta ricevuta da {displayModel}."
                    };
                    return new TurnExecutionOutcome(
                        success,
                        executedToolRounds,
                        groqPayload.EstimatedTokens,
                        groqPayload.Tools.Count,
                        groqPayload.IncludedHistory.Count,
                        isEscalated,
                        HadFallback: false,
                        AuditSummary: "OK");
                }

                lastFailure = groqResult;
                anyRealFailure = true;
                failures.Add(new ModelAttemptFailure($"Groq ({groqModel})", FormatShortFailureReason(groqResult), IsMissingKey: false));

                // Never re-execute tools on another provider if tools already ran, and never swallow invalid requests.
                if (executedToolRounds > 0 || !ShouldFallback(groqResult, switchingProvider: true))
                {
                    string summary = executedToolRounds > 0 ? "StoppedAfterToolExecution" : groqResult.ErrorKind.ToString();
                    return new TurnExecutionOutcome(
                        groqResult,
                        executedToolRounds,
                        groqPayload.EstimatedTokens,
                        groqPayload.Tools.Count,
                        groqPayload.IncludedHistory.Count,
                        isEscalated,
                        HadFallback: false,
                        AuditSummary: summary);
                }
            }
            else
            {
                failures.Add(new ModelAttemptFailure(
                    "Groq",
                    groqKeyUnreadable ? "chiave non leggibile" : "chiave assente",
                    IsMissingKey: !groqKeyUnreadable));
                if (groqKeyUnreadable)
                {
                    anyRealFailure = true;
                }
            }
        }

        // 2) Step 2 & 3: Gemini ladder (gemini-3.8-flash -> gemini-3.5-flash-lite).
        PreparedChatPayload geminiPayload = ChatIntentRouter.PreparePayload(
            classification,
            savedUserMessage.Content,
            priorMessages,
            availableTools,
            _routingOptions.GeminiInputTokenBudget,
            isEscalated,
            _routingOptions);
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
            _store.AppendAuditEntry("chat", GeminiApiKeyStore.DefaultPrimaryChatModel, isSuccess: false, httpStatusCode: null, GeminiConnectionErrorKind.ApiError);
        }

        if (geminiResolution is not { IsConfigured: true })
        {
            failures.Add(new ModelAttemptFailure(
                "Gemini",
                geminiKeyUnreadable ? "chiave non leggibile" : "chiave assente",
                IsMissingKey: !geminiKeyUnreadable));

            if (lastFailure is not null)
            {
                var combined = lastFailure with { Message = BuildAllFailedMessage(failures) };
                return new TurnExecutionOutcome(
                    combined,
                    0,
                    geminiPayload.EstimatedTokens,
                    geminiPayload.Tools.Count,
                    geminiPayload.IncludedHistory.Count,
                    isEscalated,
                    HadFallback: anyRealFailure,
                    AuditSummary: "AllFailed");
            }

            var missing = new GeminiChatResult(
                IsSuccess: false,
                Model: GeminiApiKeyStore.DefaultPrimaryChatModel,
                Message: "Nessun modello AI configurato: inserisci una chiave Groq o Gemini nelle Impostazioni guidate.",
                ErrorKind: GeminiConnectionErrorKind.MissingApiKey);
            return new TurnExecutionOutcome(
                missing,
                0,
                geminiPayload.EstimatedTokens,
                geminiPayload.Tools.Count,
                geminiPayload.IncludedHistory.Count,
                isEscalated,
                HadFallback: false,
                AuditSummary: "MissingApiKey");
        }

        IReadOnlyList<string> geminiModels = _keyStore.ResolveChatFallbackModels();
        for (int i = 0; i < geminiModels.Count; i++)
        {
            string targetModel = geminiModels[i];
            bool canReuseInteraction = i == 0
                && !groqAttempted
                && !anyRealFailure
                && (classification.Intent != ChatIntent.GeneralQuestion || isEscalated);
            string? previousInteractionId = canReuseInteraction ? conversation.LastInteractionId : null;

            var (geminiResult, executedToolRounds) = await RunGeminiModelLoopAsync(
                conversation.Id,
                geminiPayload,
                geminiResolution.ApiKey,
                targetModel,
                previousInteractionId,
                cancellationToken).ConfigureAwait(false);

            if (geminiResult.IsSuccess)
            {
                string? fallbackReason = BuildFallbackReason(failures, anyRealFailure || i > 0);
                string message = fallbackReason is not null
                    ? $"Risposta ricevuta da {geminiResult.Model} ({fallbackReason})."
                    : $"Risposta ricevuta da {geminiResult.Model}.";
                var success = geminiResult with { Message = message, FallbackReason = fallbackReason };
                return new TurnExecutionOutcome(
                    success,
                    executedToolRounds,
                    geminiPayload.EstimatedTokens,
                    geminiPayload.Tools.Count,
                    geminiPayload.IncludedHistory.Count,
                    isEscalated,
                    HadFallback: fallbackReason is not null,
                    AuditSummary: fallbackReason is not null ? "FallbackSuccess" : "OK");
            }

            lastFailure = geminiResult;
            anyRealFailure = true;
            failures.Add(new ModelAttemptFailure(targetModel, FormatShortFailureReason(geminiResult), IsMissingKey: false));

            if (executedToolRounds > 0)
            {
                return new TurnExecutionOutcome(
                    geminiResult,
                    executedToolRounds,
                    geminiPayload.EstimatedTokens,
                    geminiPayload.Tools.Count,
                    geminiPayload.IncludedHistory.Count,
                    isEscalated,
                    HadFallback: failures.Count > 1,
                    AuditSummary: "StoppedAfterToolExecution");
            }

            if (geminiResult.ErrorKind == GeminiConnectionErrorKind.InvalidRequest)
            {
                return new TurnExecutionOutcome(
                    geminiResult,
                    0,
                    geminiPayload.EstimatedTokens,
                    geminiPayload.Tools.Count,
                    geminiPayload.IncludedHistory.Count,
                    isEscalated,
                    HadFallback: failures.Count > 1,
                    AuditSummary: nameof(GeminiConnectionErrorKind.InvalidRequest));
            }

            if (!ShouldFallback(geminiResult, switchingProvider: false))
            {
                // Shared Gemini key failed auth: no point trying the remaining Gemini models.
                break;
            }
        }

        string allFailedMessage = BuildAllFailedMessage(failures);
        GeminiChatResult finalFailure = (lastFailure ?? new GeminiChatResult(
            IsSuccess: false,
            Model: GeminiApiKeyStore.DefaultFreeTierModel,
            Message: allFailedMessage,
            ErrorKind: GeminiConnectionErrorKind.ApiError)) with
        {
            Message = allFailedMessage
        };

        return new TurnExecutionOutcome(
            finalFailure,
            0,
            lastPayload?.EstimatedTokens ?? 0,
            lastPayload?.Tools.Count ?? 0,
            lastPayload?.IncludedHistory.Count ?? 0,
            isEscalated,
            HadFallback: anyRealFailure,
            AuditSummary: "AllFailed");
    }

    private async Task<(GeminiChatResult Result, int ExecutedToolRounds)> RunGroqModelLoopAsync(
        string conversationId,
        PreparedChatPayload payload,
        string groqApiKey,
        string groqModel,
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
        var list = new List<object>(2 + payload.IncludedHistory.Count)
        {
            new { role = "system", content = payload.SystemPrompt }
        };

        foreach (ChatHistoryItem item in payload.IncludedHistory)
        {
            list.Add(new { role = item.Role, content = item.Content });
        }

        list.Add(new { role = "user", content = payload.CurrentUserMessage });
        return list;
    }

    private static string BuildGeminiInput(PreparedChatPayload payload, string? previousInteractionId)
    {
        if (!string.IsNullOrWhiteSpace(previousInteractionId) || payload.IncludedHistory.Count == 0)
        {
            return payload.CurrentUserMessage;
        }

        var sb = new StringBuilder();
        sb.AppendLine("Contesto recente:");
        foreach (ChatHistoryItem item in payload.IncludedHistory)
        {
            string speaker = string.Equals(item.Role, "user", StringComparison.OrdinalIgnoreCase)
                ? "Utente"
                : "Assistente";
            sb.Append(speaker).Append(": ").AppendLine(item.Content);
        }

        sb.AppendLine();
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
        string AuditSummary);
}
