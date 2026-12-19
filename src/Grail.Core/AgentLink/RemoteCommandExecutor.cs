using System.Diagnostics;
using System.Text.Json;
using Grail.Core.Antigravity;
using Grail.Core.Autonomy;
using Grail.Core.Policy;
using Grail.Core.Remote;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;

namespace Grail.Core.AgentLink;

/// <summary>
/// Executes typed remote tool commands received from Muse via AgentLink long polling.
/// Enforces:
/// - Global KillSwitch (before verification, before execution, and during execution)
/// - Constant-time HMAC-SHA256 signature verification
/// - Strict device_id binding, expiration, and clock-skew checks
/// - Anti-replay protection (in-memory + persistent SQLite nonces)
/// - Zero secrets in arguments or returned results
/// - Fail-closed ToolRegistry lookup and 3-tier confirmation model (maintainer decision 2026-12-17):
///   1) SafeNoConfirmation (ReadOnly + explicitly safe conditional actions like suspend/lock/media)
///   2) RiskyWhatsAppConfirmation (ReversibleWrite -> requires whatsapp_confirmed=true via Muse)
///   3) IrreversibleLocalOnlyConfirmation (DestructiveOrAdmin / unknown -> ALWAYS requires local PC confirmation)
/// - Concise WhatsApp summary + rich sanitized Dashboard detail + metadata-only SQLite audit.
/// </summary>
public sealed class RemoteCommandExecutor
{
    public const int MaxWhatsAppSummaryChars = 420;
    public const int MaxDashboardDetailChars = 3500;
    public const string Pc2ChatCommandName = "pc2_chat";
    public const string Pc2KillSwitchCommandName = "pc2_kill_switch";

    /// <summary>Task 70: comandi ponte Antigravity, solo remoti tipizzati (mai in chat).</summary>
    public static readonly IReadOnlySet<string> AntigravityBridgeCommands =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AntigravityBridgeService.PromptCommandName,
            AntigravityBridgeService.ContinueCommandName,
            AntigravityBridgeService.StatusCommandName,
            AntigravityBridgeService.EventsCommandName,
            AntigravityBridgeService.StopCommandName
        };
    private static readonly TimeSpan MaxFutureClockSkew = TimeSpan.FromMinutes(2);

    private readonly ToolRegistry _toolRegistry;
    private readonly PolicyEngine _policyEngine;
    private readonly SqliteChatStore? _auditStore;
    private readonly ISafeAutonomyPolicyHook? _autonomyHook;
    private readonly Func<IEnumerable<string?>>? _activeSecretsProvider;
    private readonly TimeProvider _timeProvider;
    private readonly Func<string, CancellationToken, Task<Pc2RemoteChatReply>>? _remoteChatHandler;
    private readonly AntigravityBridgeService? _antigravityBridge;
    private readonly Lock _nonceLock = new();
    private readonly Dictionary<string, DateTimeOffset> _memoryNonces = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _memoryCommandIds = new(StringComparer.Ordinal);

    public RemoteCommandExecutor(
        ToolRegistry toolRegistry,
        PolicyEngine policyEngine,
        SqliteChatStore? auditStore = null,
        ISafeAutonomyPolicyHook? autonomyHook = null,
        Func<IEnumerable<string?>>? activeSecretsProvider = null,
        TimeProvider? timeProvider = null,
        Func<string, CancellationToken, Task<Pc2RemoteChatReply>>? remoteChatHandler = null,
        AntigravityBridgeService? antigravityBridge = null)
    {
        _toolRegistry = toolRegistry ?? throw new ArgumentNullException(nameof(toolRegistry));
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _auditStore = auditStore;
        _autonomyHook = autonomyHook;
        _activeSecretsProvider = activeSecretsProvider;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _remoteChatHandler = remoteChatHandler;
        _antigravityBridge = antigravityBridge;
    }

    public static RemoteConfirmationTier ClassifyConfirmationTier(IAgentTool? resolvedTool, JsonElement arguments)
    {
        if (resolvedTool is null)
        {
            return RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation;
        }

        if (resolvedTool.Definition.RiskLevel == ToolRiskLevel.ReadOnly)
        {
            return RemoteConfirmationTier.SafeNoConfirmation;
        }

        if (resolvedTool.Definition.RiskLevel == ToolRiskLevel.DestructiveOrAdmin)
        {
            return RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation;
        }

        // ReversibleWrite: check explicit safe conditional tools (e.g. suspend_pc:suspend/lock, os_media_control)
        if (resolvedTool is IConditionalConfirmationTool conditionalTool &&
            !conditionalTool.RequiresConfirmation(arguments, out _))
        {
            return RemoteConfirmationTier.SafeNoConfirmation;
        }

        return RemoteConfirmationTier.RiskyWhatsAppConfirmation;
    }

    public async Task<(RemoteCommandResultPayload Result, RemoteCommandExecutionEvent Event)> ExecuteAsync(
        RemoteCommandEnvelope command,
        string expectedDeviceId,
        byte[] signingKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var stopwatch = Stopwatch.StartNew();
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        string safeToolName = string.IsNullOrWhiteSpace(command.ToolName) ? "unknown" : command.ToolName.Trim();

        // 1. Kill switch check FIRST (always immediate).
        if (_policyEngine.KillSwitch.IsEngaged)
        {
            return BuildDenied(
                command.Id,
                safeToolName,
                RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation,
                PolicyDecision.DeniedKillSwitch,
                "KillSwitchActive",
                "Comando bloccato: il Kill Switch di Grail è attivo sul PC.",
                "Esecuzione remota negata perché il Kill Switch globale è attivo.",
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }

        // 2. HMAC-SHA256 signature verification (constant-time).
        if (!RemoteCommandSigner.VerifyEnvelope(command, signingKey))
        {
            return BuildDenied(
                command.Id,
                safeToolName,
                RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation,
                PolicyDecision.DeniedByPolicy,
                "InvalidSignature",
                "Comando remoto rifiutato: firma di sicurezza non valida.",
                "La firma HMAC-SHA256 del comando remoto non corrisponde: comando scartato senza esecuzione.",
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }

        // 3. Device ID binding check.
        if (!string.Equals(command.DeviceId?.Trim(), expectedDeviceId?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return BuildDenied(
                command.Id,
                safeToolName,
                RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation,
                PolicyDecision.DeniedByPolicy,
                "DeviceMismatch",
                "Comando remoto rifiutato: destinato a un altro PC.",
                "Il device_id del comando non corrisponde a questo computer.",
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }

        // 4. Expiration & clock skew check.
        if (command.IsExpiredAt(nowUtc))
        {
            return BuildDenied(
                command.Id,
                safeToolName,
                RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation,
                PolicyDecision.DeniedByPolicy,
                "CommandExpired",
                "Comando remoto scaduto prima dell'esecuzione.",
                $"Comando scaduto alle {command.ExpiresUtc:O}. Ripeti la richiesta se serve ancora.",
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }

        if (command.IssuedUtc.ToUniversalTime() > nowUtc.ToUniversalTime() + MaxFutureClockSkew)
        {
            return BuildDenied(
                command.Id,
                safeToolName,
                RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation,
                PolicyDecision.DeniedByPolicy,
                "InvalidTimestamp",
                "Comando remoto rifiutato: timestamp non valido.",
                "Timestamp issued_utc del comando troppo avanti nel futuro.",
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }

        // 5. Anti-replay protection (atomic consume BEFORE any execution).
        if (!TryConsumeAntiReplayNonce(command.Nonce, command.Id, command.ExpiresUtc, nowUtc))
        {
            return BuildDenied(
                command.Id,
                safeToolName,
                RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation,
                PolicyDecision.DeniedByPolicy,
                "ReplayDetected",
                "Comando remoto rifiutato: già ricevuto in precedenza (anti-replay).",
                "Nonce o ID comando già consumato: tentativo di replay bloccato.",
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }

        // 6. Validate arguments JSON & secret guard.
        string rawArgsJson = string.IsNullOrWhiteSpace(command.ArgumentsJson) ? "{}" : command.ArgumentsJson.Trim();
        OutboundGuardResult argSecretCheck = AgentLinkOutboundGuard.ValidateNoSecretsOrCleartext(
            [safeToolName, rawArgsJson, command.WhatsAppConfirmationRef],
            CollectActiveSecrets());
        if (!argSecretCheck.IsAllowed)
        {
            return BuildDenied(
                command.Id,
                safeToolName,
                RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation,
                PolicyDecision.DeniedByPolicy,
                argSecretCheck.ReasonCode ?? "SecretBlocked",
                "Comando remoto bloccato: rilevati dati sensibili negli argomenti.",
                argSecretCheck.ErrorMessage ?? "Argomenti rifiutati dalla guardia segreti.",
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }

        JsonDocument argsDoc;
        try
        {
            argsDoc = JsonDocument.Parse(rawArgsJson);
        }
        catch (JsonException)
        {
            return BuildDenied(
                command.Id,
                safeToolName,
                RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation,
                PolicyDecision.DeniedByPolicy,
                "InvalidArgumentsJson",
                "Comando remoto rifiutato: argomenti JSON non validi.",
                "Gli argomenti del comando non sono un oggetto JSON valido.",
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }

        using (argsDoc)
        {
            if (argsDoc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return BuildDenied(
                    command.Id,
                    safeToolName,
                    RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation,
                    PolicyDecision.DeniedByPolicy,
                    "ArgumentsMustBeObject",
                    "Comando remoto rifiutato: gli argomenti devono essere un oggetto JSON.",
                    "Payload argomenti non di tipo oggetto JSON.",
                    stopwatch.ElapsedMilliseconds,
                    nowUtc);
            }

            // 6b. Built-in Dashboard PC2 control commands (after full KillSwitch/HMAC/device/expiry/anti-replay/secret verification).
            if (string.Equals(safeToolName, Pc2KillSwitchCommandName, StringComparison.OrdinalIgnoreCase))
            {
                return ExecutePc2KillSwitch(command.Id, argsDoc.RootElement, stopwatch.ElapsedMilliseconds, nowUtc);
            }

            if (string.Equals(safeToolName, Pc2ChatCommandName, StringComparison.OrdinalIgnoreCase))
            {
                return await ExecutePc2ChatAsync(command.Id, argsDoc.RootElement, stopwatch, nowUtc, cancellationToken)
                    .ConfigureAwait(false);
            }

            // 6c. Task 70 — Ponte Antigravity per Muse coordinatore (AgentLink e Tailscale
            // diretto passano entrambi da qui). Comandi tipizzati fuori dal ToolRegistry:
            // la chat/voce Grail non può richiamare AGY, solo Muse da remoto coordina.
            if (AntigravityBridgeCommands.Contains(safeToolName))
            {
                return await ExecuteAntigravityBridgeAsync(
                        command.Id, safeToolName, argsDoc.RootElement, stopwatch, nowUtc, cancellationToken)
                    .ConfigureAwait(false);
            }

            // 7. Resolve tool in fail-closed ToolRegistry.
            _toolRegistry.TryGetTool(safeToolName, out IAgentTool? resolvedTool);
            RemoteConfirmationTier tier = ClassifyConfirmationTier(resolvedTool, argsDoc.RootElement);

            if (resolvedTool is null)
            {
                return BuildDenied(
                    command.Id,
                    safeToolName,
                    RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation,
                    PolicyDecision.DeniedToolNotAllowed,
                    "ToolNotInRegistry",
                    $"Strumento '{safeToolName}' non disponibile su questo PC.",
                    $"Il tool '{safeToolName}' non è registrato nel ToolRegistry locale (fail-closed).",
                    stopwatch.ElapsedMilliseconds,
                    nowUtc);
            }

            // 8. Policy & 3-tier confirmation enforcement.
            PolicyDecision finalDecision;
            string policyReasonCode;

            if (tier == RemoteConfirmationTier.SafeNoConfirmation)
            {
                PolicyEvaluation eval = await _policyEngine
                    .EvaluateAsync(safeToolName, resolvedTool, argsDoc.RootElement, activeApiKey: null, cancellationToken)
                    .ConfigureAwait(false);

                finalDecision = eval.Decision;
                policyReasonCode = eval.ReasonCode;

                if (!eval.IsPermitted)
                {
                    return BuildDenied(
                        command.Id,
                        safeToolName,
                        tier,
                        eval.Decision,
                        eval.ReasonCode,
                        eval.UserFacingMessage,
                        $"Policy locale ha negato '{safeToolName}' ({eval.Decision}: {eval.ReasonCode}).",
                        stopwatch.ElapsedMilliseconds,
                        nowUtc);
                }
            }
            else if (tier == RemoteConfirmationTier.RiskyWhatsAppConfirmation)
            {
                // Autonomy hook still applies (can Deny, never weakens irreversible).
                if (_autonomyHook is not null)
                {
                    AutonomyDecisionResult autonomyDecision = _autonomyHook.EvaluateTool(
                        safeToolName,
                        resolvedTool,
                        argsDoc.RootElement,
                        isAwayExecution: false);
                    if (autonomyDecision.Action == AutonomyPolicyAction.Deny)
                    {
                        return BuildDenied(
                            command.Id,
                            safeToolName,
                            tier,
                            PolicyDecision.DeniedByPolicy,
                            autonomyDecision.ReasonCode,
                            autonomyDecision.UserFacingMessage ?? $"Azione '{safeToolName}' bloccata dalle regole locali.",
                            $"Regola autonomia locale ha bloccato '{safeToolName}' ({autonomyDecision.ReasonCode}).",
                            stopwatch.ElapsedMilliseconds,
                            nowUtc);
                    }
                }

                if (!command.WhatsAppConfirmed)
                {
                    string safePreview = ToolOutputSanitizer.Sanitize(rawArgsJson, activeApiKey: null, maxChars: 160).Text;
                    string waPrompt =
                        $"Conferma richiesta su WhatsApp per eseguire '{safeToolName}' ({resolvedTool.Definition.Description}). " +
                        $"Parametri: {safePreview}. Rispondi a Muse per confermare.";
                    string dashPrompt =
                        $"Azione rischiosa '{safeToolName}' in attesa di conferma del maintainer su WhatsApp tramite Muse.\n" +
                        $"Livello: RiskyWhatsAppConfirmation\nParametri: {safePreview}";

                    return BuildOutcome(
                        command.Id,
                        safeToolName,
                        status: "awaiting_whatsapp_confirmation",
                        tier,
                        PolicyDecision.DeniedByUser,
                        reasonCode: "WhatsAppConfirmationRequired",
                        whatsAppSummary: waPrompt,
                        dashboardDetail: dashPrompt,
                        errorCode: "whatsapp_confirmation_required",
                        durationMs: stopwatch.ElapsedMilliseconds,
                        nowUtc: nowUtc);
                }

                // Re-check KillSwitch right before running WhatsApp-confirmed risky action.
                if (_policyEngine.KillSwitch.IsEngaged)
                {
                    return BuildDenied(
                        command.Id,
                        safeToolName,
                        tier,
                        PolicyDecision.DeniedKillSwitch,
                        "KillSwitchActive",
                        "Comando bloccato: il Kill Switch è attivo sul PC.",
                        "Kill Switch attivo prima dell'esecuzione confermata via WhatsApp.",
                        stopwatch.ElapsedMilliseconds,
                        nowUtc);
                }

                finalDecision = PolicyDecision.ApprovedByUser;
                policyReasonCode = "ApprovedByWhatsAppRemote";
            }
            else
            {
                // IrreversibleLocalOnlyConfirmation: NEVER bypass local PC confirmation, even if whatsapp_confirmed == true!
                PolicyEvaluation eval = await _policyEngine
                    .EvaluateAsync(safeToolName, resolvedTool, argsDoc.RootElement, activeApiKey: null, cancellationToken)
                    .ConfigureAwait(false);

                finalDecision = eval.Decision;
                policyReasonCode = eval.ReasonCode;

                if (!eval.IsPermitted)
                {
                    string waMsg = eval.Decision == PolicyDecision.DeniedNoConfirmationHandler
                        ? $"Azione irreversibile '{safeToolName}' bloccata: richiede conferma diretta sullo schermo del PC."
                        : $"Azione irreversibile '{safeToolName}' rifiutata sul PC ({eval.ReasonCode}).";
                    string dashMsg =
                        $"Azione irreversibile '{safeToolName}' richiede conferma locale sul PC (WhatsApp non sufficiente). " +
                        $"Esito policy: {eval.Decision} ({eval.ReasonCode}).";

                    return BuildDenied(
                        command.Id,
                        safeToolName,
                        tier,
                        eval.Decision,
                        eval.ReasonCode,
                        waMsg,
                        dashMsg,
                        stopwatch.ElapsedMilliseconds,
                        nowUtc);
                }
            }

            // 9. Execute registered typed tool with KillSwitch-linked cancellation token.
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _policyEngine.KillSwitch.Token);
            ToolExecutionResult toolResult;
            try
            {
                toolResult = await resolvedTool.ExecuteAsync(argsDoc.RootElement, linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_policyEngine.KillSwitch.IsEngaged)
            {
                return BuildDenied(
                    command.Id,
                    safeToolName,
                    tier,
                    PolicyDecision.DeniedKillSwitch,
                    "KillSwitchEngagedDuringExecution",
                    $"Esecuzione di '{safeToolName}' interrotta dal Kill Switch sul PC.",
                    "Il Kill Switch globale ha interrotto lo strumento durante l'esecuzione.",
                    stopwatch.ElapsedMilliseconds,
                    nowUtc);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                string safeErr = RedactAllSecrets(ex.Message);
                return BuildOutcome(
                    command.Id,
                    safeToolName,
                    status: "failed",
                    tier,
                    finalDecision,
                    reasonCode: policyReasonCode,
                    whatsAppSummary: $"Errore eseguendo '{safeToolName}': {Truncate(safeErr, 260)}",
                    dashboardDetail: $"Tool: {safeToolName}\nEsito: errore\nDettaglio: {Truncate(safeErr, 1200)}",
                    errorCode: "tool_execution_exception",
                    durationMs: stopwatch.ElapsedMilliseconds,
                    nowUtc: nowUtc);
            }

            // 10. Sanitize tool output and ensure ZERO secrets leak outbound.
            string sanitizedDetail = RedactAllSecrets(toolResult.Output);
            OutboundGuardResult outboundCheck = AgentLinkOutboundGuard.ValidateNoSecretsOrCleartext(
                [sanitizedDetail],
                CollectActiveSecrets());
            if (!outboundCheck.IsAllowed)
            {
                sanitizedDetail = "[Contenuto oscurato per sicurezza: rilevato formato potenzialmente sensibile]";
            }

            string cleanDetail = Truncate(sanitizedDetail, MaxDashboardDetailChars);
            string waSummary = BuildWhatsAppSummary(safeToolName, toolResult.IsSuccess, cleanDetail);

            return BuildOutcome(
                command.Id,
                safeToolName,
                status: toolResult.IsSuccess ? "completed" : "failed",
                tier,
                finalDecision,
                reasonCode: policyReasonCode,
                whatsAppSummary: waSummary,
                dashboardDetail: cleanDetail,
                errorCode: toolResult.IsSuccess ? null : "tool_returned_failure",
                durationMs: stopwatch.ElapsedMilliseconds,
                nowUtc: nowUtc);
        }
    }

    private bool TryConsumeAntiReplayNonce(string nonce, string commandId, DateTimeOffset expiresUtc, DateTimeOffset nowUtc)
    {
        string normNonce = nonce.Trim();
        string normId = commandId.Trim();

        lock (_nonceLock)
        {
            PruneMemoryLocked(nowUtc);
            if (_memoryNonces.ContainsKey(normNonce) || _memoryCommandIds.ContainsKey(normId))
            {
                return false;
            }

            if (_auditStore is not null && !_auditStore.TryConsumeRemoteCommandNonce(normNonce, normId, expiresUtc, nowUtc))
            {
                return false;
            }

            _memoryNonces[normNonce] = expiresUtc;
            _memoryCommandIds[normId] = expiresUtc;
            return true;
        }
    }

    private void PruneMemoryLocked(DateTimeOffset nowUtc)
    {
        DateTimeOffset cutoff = nowUtc.ToUniversalTime().AddMinutes(-5);
        foreach (string key in _memoryNonces.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList())
        {
            _memoryNonces.Remove(key);
        }

        foreach (string key in _memoryCommandIds.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList())
        {
            _memoryCommandIds.Remove(key);
        }
    }

    private (RemoteCommandResultPayload Result, RemoteCommandExecutionEvent Event) BuildDenied(
        string commandId,
        string toolName,
        RemoteConfirmationTier tier,
        PolicyDecision decision,
        string reasonCode,
        string whatsAppSummary,
        string dashboardDetail,
        long durationMs,
        DateTimeOffset nowUtc) =>
        BuildOutcome(
            commandId,
            toolName,
            status: "denied",
            tier,
            decision,
            reasonCode,
            whatsAppSummary,
            dashboardDetail,
            errorCode: reasonCode,
            durationMs,
            nowUtc);

    private (RemoteCommandResultPayload Result, RemoteCommandExecutionEvent Event) BuildOutcome(
        string commandId,
        string toolName,
        string status,
        RemoteConfirmationTier tier,
        PolicyDecision decision,
        string reasonCode,
        string whatsAppSummary,
        string dashboardDetail,
        string? errorCode,
        long durationMs,
        DateTimeOffset nowUtc)
    {
        string safeWa = Truncate(RedactAllSecrets(whatsAppSummary), MaxWhatsAppSummaryChars);
        string safeDash = Truncate(RedactAllSecrets(dashboardDetail), MaxDashboardDetailChars);

        ToolRiskLevel auditRisk = tier switch
        {
            RemoteConfirmationTier.SafeNoConfirmation => ToolRiskLevel.ReadOnly,
            RemoteConfirmationTier.RiskyWhatsAppConfirmation => ToolRiskLevel.ReversibleWrite,
            _ => ToolRiskLevel.DestructiveOrAdmin
        };

        _auditStore?.AppendPolicyAuditEntry(
            conversationId: null,
            toolName: toolName,
            riskLevel: auditRisk,
            decision: decision.ToString(),
            reasonCode: $"Remote:{reasonCode}");

        _auditStore?.RecordAgentLinkAudit(
            operation: "remote_command",
            triggerSource: "long_poll",
            isSuccess: string.Equals(status, "completed", StringComparison.OrdinalIgnoreCase),
            httpStatusCode: null,
            messageId: commandId,
            outcome: status,
            itemsCount: 1,
            summary: $"Tool={toolName} Tier={tier} Decision={decision} Reason={reasonCode}");

        var payload = new RemoteCommandResultPayload(
            Status: status,
            ConfirmationTier: tier.ToString(),
            PolicyDecision: decision.ToString(),
            WhatsAppSummary: safeWa,
            DashboardDetail: safeDash,
            ErrorCode: errorCode,
            DurationMs: Math.Max(0, durationMs));

        var evt = new RemoteCommandExecutionEvent(
            CommandId: commandId,
            ToolName: toolName,
            Status: status,
            ConfirmationTier: tier,
            PolicyDecision: decision,
            WhatsAppSummary: safeWa,
            DashboardDetail: safeDash,
            ErrorCode: errorCode,
            DurationMs: Math.Max(0, durationMs),
            TimestampUtc: nowUtc);

        return (payload, evt);
    }

    private (RemoteCommandResultPayload Result, RemoteCommandExecutionEvent Event) ExecutePc2KillSwitch(
        string commandId,
        JsonElement arguments,
        long durationMs,
        DateTimeOffset nowUtc)
    {
        bool engage = true;
        if (arguments.TryGetProperty("engage", out JsonElement engageEl) &&
            engageEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            engage = engageEl.GetBoolean();
        }

        if (!engage)
        {
            return BuildDenied(
                commandId,
                Pc2KillSwitchCommandName,
                RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation,
                PolicyDecision.DeniedByPolicy,
                "RemoteDisengageForbidden",
                "Lo Stop emergenza può essere disattivato solo localmente sul PC.",
                "Per sicurezza il Kill Switch può essere attivato da remoto, ma può essere disattivato solo fisicamente sul computer.",
                durationMs,
                nowUtc);
        }

        string reason = "Stop emergenza attivato dalla Dashboard PC2.";
        if (arguments.TryGetProperty("reason", out JsonElement reasonEl) &&
            reasonEl.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(reasonEl.GetString()))
        {
            reason = Truncate(reasonEl.GetString()!.Trim(), 120);
        }

        _policyEngine.KillSwitch.Engage();
        return BuildOutcome(
            commandId,
            Pc2KillSwitchCommandName,
            status: "completed",
            RemoteConfirmationTier.SafeNoConfirmation,
            PolicyDecision.Allowed,
            "Pc2KillSwitchEngaged",
            "Stop emergenza attivato sul PC: tutte le azioni e proiezioni sono state fermate.",
            $"Kill Switch attivato con successo dalla Dashboard PC2 ({reason}). Per riattivare Grail, sblocca lo Stop emergenza localmente sul PC.",
            errorCode: null,
            durationMs,
            nowUtc);
    }

    private async Task<(RemoteCommandResultPayload Result, RemoteCommandExecutionEvent Event)> ExecutePc2ChatAsync(
        string commandId,
        JsonElement arguments,
        Stopwatch stopwatch,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        if (!arguments.TryGetProperty("message", out JsonElement msgEl) ||
            msgEl.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(msgEl.GetString()))
        {
            return BuildDenied(
                commandId,
                Pc2ChatCommandName,
                RemoteConfirmationTier.SafeNoConfirmation,
                PolicyDecision.DeniedByPolicy,
                "MissingChatMessage",
                "Messaggio chat vuoto.",
                "Inserisci un messaggio da inviare a Grail.",
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }

        string message = msgEl.GetString()!.Trim();
        if (message.Length > 2000)
        {
            return BuildDenied(
                commandId,
                Pc2ChatCommandName,
                RemoteConfirmationTier.SafeNoConfirmation,
                PolicyDecision.DeniedByPolicy,
                "ChatMessageTooLong",
                "Messaggio troppo lungo (massimo 2000 caratteri).",
                "Il messaggio per Grail Chat supera il limite di 2000 caratteri.",
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }

        if (_remoteChatHandler is null)
        {
            return BuildOutcome(
                commandId,
                Pc2ChatCommandName,
                status: "failed",
                RemoteConfirmationTier.SafeNoConfirmation,
                PolicyDecision.Allowed,
                "ChatHandlerUnavailable",
                "Grail Chat remota non è collegata in questa sessione.",
                "Il gestore di Grail Chat non è attivo sul PC in questo momento.",
                errorCode: "ChatHandlerUnavailable",
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }

        try
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _policyEngine.KillSwitch.Token);
            Pc2RemoteChatReply reply = await _remoteChatHandler(message, linkedCts.Token).ConfigureAwait(false);
            string modelSuffix = string.IsNullOrWhiteSpace(reply.ModelUsed) ? string.Empty : $" [{reply.ModelUsed.Trim()}]";
            string toolsNote = reply.ToolsExecutedCount > 0 ? $" · {reply.ToolsExecutedCount} strumenti eseguiti" : string.Empty;
            string detail = $"{reply.ReplyText.Trim()}{(string.IsNullOrEmpty(modelSuffix) && string.IsNullOrEmpty(toolsNote) ? string.Empty : $"\n— Grail{modelSuffix}{toolsNote}")}";

            return BuildOutcome(
                commandId,
                Pc2ChatCommandName,
                status: reply.IsSuccess ? "completed" : "failed",
                RemoteConfirmationTier.SafeNoConfirmation,
                PolicyDecision.Allowed,
                reply.IsSuccess ? "Pc2ChatCompleted" : (reply.ErrorCode ?? "Pc2ChatFailed"),
                BuildWhatsAppSummary("Grail Chat", reply.IsSuccess, reply.ReplyText),
                detail,
                errorCode: reply.IsSuccess ? null : (reply.ErrorCode ?? "Pc2ChatFailed"),
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }
        catch (OperationCanceledException) when (_policyEngine.KillSwitch.IsEngaged)
        {
            return BuildDenied(
                commandId,
                Pc2ChatCommandName,
                RemoteConfirmationTier.SafeNoConfirmation,
                PolicyDecision.DeniedKillSwitch,
                "KillSwitchActive",
                "Chat remota interrotta dallo Stop emergenza.",
                "Esecuzione Grail Chat interrotta dal Kill Switch globale.",
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }
        catch (Exception ex)
        {
            return BuildOutcome(
                commandId,
                Pc2ChatCommandName,
                status: "failed",
                RemoteConfirmationTier.SafeNoConfirmation,
                PolicyDecision.Allowed,
                "Pc2ChatException",
                "Errore durante la risposta di Grail Chat.",
                $"Errore Grail Chat: {ex.Message}",
                errorCode: "Pc2ChatException",
                stopwatch.ElapsedMilliseconds,
                nowUtc);
        }
    }

    /// <summary>
    /// Task 70 — comandi ponte Antigravity con stessa policy/audit esistenti:
    /// prompt/continuazione DestructiveOrAdmin (PolicyEngine decide, conferme incluse
    /// finché vigenti), stato/eventi ReadOnly, stop immediato senza conferma.
    /// Output a blocchi dichiarati (seq/has_more) entro i limiti del canale remoto.
    /// </summary>
    private async Task<(RemoteCommandResultPayload Result, RemoteCommandExecutionEvent Event)> ExecuteAntigravityBridgeAsync(
        string commandId,
        string toolName,
        JsonElement arguments,
        Stopwatch stopwatch,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        bool isPrompt = string.Equals(toolName, AntigravityBridgeService.PromptCommandName, StringComparison.OrdinalIgnoreCase);
        bool isContinue = string.Equals(toolName, AntigravityBridgeService.ContinueCommandName, StringComparison.OrdinalIgnoreCase);
        bool isStop = string.Equals(toolName, AntigravityBridgeService.StopCommandName, StringComparison.OrdinalIgnoreCase);
        ToolRiskLevel risk = isPrompt || isContinue
            ? ToolRiskLevel.DestructiveOrAdmin
            : isStop
                ? ToolRiskLevel.ReversibleWrite
                : ToolRiskLevel.ReadOnly;
        RemoteConfirmationTier tier = risk switch
        {
            ToolRiskLevel.DestructiveOrAdmin => RemoteConfirmationTier.IrreversibleLocalOnlyConfirmation,
            ToolRiskLevel.ReversibleWrite => RemoteConfirmationTier.RiskyWhatsAppConfirmation,
            _ => RemoteConfirmationTier.SafeNoConfirmation
        };

        if (_antigravityBridge is null)
        {
            return BuildOutcome(
                commandId, toolName, status: "failed", tier, PolicyDecision.DeniedToolNotAllowed,
                "AntigravityBridgeUnavailable",
                "Ponte Antigravity non collegato in questa sessione Grail.",
                "Il ponte Antigravity non è attivo sul PC: apri Grail aggiornato e riprova.",
                errorCode: "AntigravityBridgeUnavailable",
                stopwatch.ElapsedMilliseconds, nowUtc);
        }

        var descriptor = new AntigravityBridgeDescriptorTool(toolName, risk, bypassConfirmation: isStop);
        PolicyEvaluation eval = await _policyEngine
            .EvaluateAsync(toolName, descriptor, arguments, activeApiKey: null, cancellationToken)
            .ConfigureAwait(false);
        if (!eval.IsPermitted)
        {
            return BuildDenied(
                commandId, toolName, tier, eval.Decision, eval.ReasonCode,
                eval.UserFacingMessage,
                $"Policy locale ha negato '{toolName}' ({eval.Decision}: {eval.ReasonCode}).",
                stopwatch.ElapsedMilliseconds, nowUtc);
        }

        try
        {
            if (isPrompt || isContinue)
            {
                if (!TryParseBridgePrompt(arguments, out AntigravityBridgePromptRequest? bridgeRequest, out int waitSeconds, out string? parseError))
                {
                    return BuildDenied(
                        commandId, toolName, tier, PolicyDecision.DeniedByPolicy,
                        "InvalidBridgeArguments",
                        parseError ?? "Argomenti ponte Antigravity non validi.",
                        parseError ?? "Argomenti ponte Antigravity non validi.",
                        stopwatch.ElapsedMilliseconds, nowUtc);
                }

                long sinceSeq = _antigravityBridge.GetStatus().LastEventSeq;
                AntigravityBridgeStartResult start = isContinue
                    ? _antigravityBridge.ContinuePrompt(bridgeRequest!)
                    : _antigravityBridge.StartPrompt(bridgeRequest!);
                if (!start.IsSuccess)
                {
                    return BuildOutcome(
                        commandId, toolName, status: "failed", tier, eval.Decision,
                        start.ErrorKind.ToString(),
                        start.Message,
                        SerializeBridgePayload(start.Status, events: null, message: start.Message),
                        errorCode: start.ErrorKind.ToString(),
                        stopwatch.ElapsedMilliseconds, nowUtc);
                }

                if (waitSeconds > 0)
                {
                    await _antigravityBridge
                        .WaitForIdleAsync(TimeSpan.FromSeconds(waitSeconds), cancellationToken)
                        .ConfigureAwait(false);
                }

                AntigravityBridgeEventsPage page = _antigravityBridge.GetEvents(sinceSeq, maxEvents: 50);
                bool sessionFailed = page.Status.State is AntigravityBridgeState.Failed or AntigravityBridgeState.TimedOut;
                string summary = page.Status.IsRunning
                    ? $"Antigravity sta lavorando ({page.Status.WorkspaceName}): leggi {AntigravityBridgeService.EventsCommandName} da seq {page.NextSeq}."
                    : sessionFailed
                        ? page.Status.LastError ?? "Sessione Antigravity non riuscita."
                        : $"Antigravity completata ({page.Status.WorkspaceName}), conversation_id {page.Status.ConversationId ?? "n/d"}.";
                return BuildOutcome(
                    commandId, toolName,
                    status: sessionFailed ? "failed" : "completed",
                    tier, eval.Decision,
                    sessionFailed ? page.Status.LastErrorKind.ToString() : "AntigravityBridgeStarted",
                    summary,
                    SerializeBridgePayload(page.Status, page, message: start.Message),
                    errorCode: sessionFailed ? page.Status.LastErrorKind.ToString() : null,
                    stopwatch.ElapsedMilliseconds, nowUtc);
            }

            if (isStop)
            {
                bool stopped = _antigravityBridge.Stop();
                AntigravityBridgeStatus status = _antigravityBridge.GetStatus();
                return BuildOutcome(
                    commandId, toolName, status: "completed", tier, eval.Decision,
                    stopped ? "AntigravityBridgeStopped" : "AntigravityBridgeNotRunning",
                    stopped
                        ? "Generazione Antigravity fermata: processo terminato."
                        : "Nessuna sessione Antigravity in corso da fermare.",
                    SerializeBridgePayload(status, events: null, message: stopped ? "Stop inviato." : "Nessuna sessione attiva."),
                    errorCode: null,
                    stopwatch.ElapsedMilliseconds, nowUtc);
            }

            if (string.Equals(toolName, AntigravityBridgeService.EventsCommandName, StringComparison.OrdinalIgnoreCase))
            {
                long sinceSeq = GetOptionalLong(arguments, "since_seq", 0);
                int maxEvents = (int)Math.Clamp(GetOptionalLong(arguments, "max_events", 20), 1, 50);
                AntigravityBridgeEventsPage page = _antigravityBridge.GetEvents(sinceSeq, maxEvents);
                return BuildOutcome(
                    commandId, toolName, status: "completed", tier, eval.Decision,
                    "AntigravityBridgeEvents",
                    $"Eventi Antigravity: {page.Events.Count} (seq fino a {page.NextSeq}{(page.HasMore ? ", altri disponibili" : string.Empty)}), stato {page.Status.State}.",
                    SerializeBridgePayload(page.Status, page, message: null),
                    errorCode: null,
                    stopwatch.ElapsedMilliseconds, nowUtc);
            }

            AntigravityBridgeStatus bridgeStatus = _antigravityBridge.GetStatus();
            return BuildOutcome(
                commandId, toolName, status: "completed", tier, eval.Decision,
                "AntigravityBridgeStatus",
                $"Ponte Antigravity: {(bridgeStatus.Installed ? "agy installata" : "agy non trovata")}, {bridgeStatus.AuthMessage} Stato {bridgeStatus.State}.",
                SerializeBridgePayload(bridgeStatus, events: null, message: null),
                errorCode: null,
                stopwatch.ElapsedMilliseconds, nowUtc);
        }
        catch (OperationCanceledException) when (_policyEngine.KillSwitch.IsEngaged)
        {
            return BuildDenied(
                commandId, toolName, tier, PolicyDecision.DeniedKillSwitch,
                "KillSwitchActive",
                "Ponte Antigravity interrotto dallo Stop emergenza.",
                "Esecuzione ponte Antigravity interrotta dal Kill Switch globale.",
                stopwatch.ElapsedMilliseconds, nowUtc);
        }
    }

    private static bool TryParseBridgePrompt(
        JsonElement arguments,
        out AntigravityBridgePromptRequest? request,
        out int waitSeconds,
        out string? error)
    {
        request = null;
        waitSeconds = 0;
        error = null;

        if (!arguments.TryGetProperty("prompt", out JsonElement promptEl) ||
            promptEl.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(promptEl.GetString()))
        {
            error = "Prompt Antigravity mancante o vuoto.";
            return false;
        }

        string prompt = promptEl.GetString()!.Trim();
        if (prompt.Length > AntigravityCliDefaults.MaxPromptLength)
        {
            error = $"Prompt troppo lungo (massimo {AntigravityCliDefaults.MaxPromptLength} caratteri).";
            return false;
        }

        string? workspace = GetOptionalString(arguments, "workspace", 512);
        string? subdirectory = GetOptionalString(arguments, "subdirectory", AntigravityCliDefaults.MaxSubdirectoryLength);
        string? conversationId = GetOptionalString(arguments, "conversation_id", 128);
        string modeRaw = GetOptionalString(arguments, "mode", 16) ?? "code";
        if (!string.Equals(modeRaw, "ask", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(modeRaw, "code", StringComparison.OrdinalIgnoreCase))
        {
            error = "mode non valida: usa 'ask' (plan, sola lettura) o 'code' (accept-edits).";
            return false;
        }

        int? timeoutSeconds = null;
        if (arguments.TryGetProperty("timeout_seconds", out JsonElement timeoutEl) &&
            timeoutEl.ValueKind == JsonValueKind.Number &&
            timeoutEl.TryGetInt32(out int parsedTimeout))
        {
            timeoutSeconds = Math.Clamp(
                parsedTimeout,
                AntigravityCliDefaults.MinTimeoutSeconds,
                AntigravityCliDefaults.MaxTimeoutSeconds);
        }

        if (arguments.TryGetProperty("wait_seconds", out JsonElement waitEl) &&
            waitEl.ValueKind == JsonValueKind.Number &&
            waitEl.TryGetInt32(out int parsedWait))
        {
            waitSeconds = Math.Clamp(parsedWait, 0, 55);
        }

        request = new AntigravityBridgePromptRequest(
            Prompt: prompt,
            WorkspacePath: workspace,
            WorkingSubdirectory: subdirectory,
            Mode: string.Equals(modeRaw, "ask", StringComparison.OrdinalIgnoreCase)
                ? AntigravityTaskMode.Ask
                : AntigravityTaskMode.Code,
            TimeoutSeconds: timeoutSeconds,
            ConversationId: conversationId,
            ContinueLatest: false,
            TriggerSource: "muse");
        return true;
    }

    private static string? GetOptionalString(JsonElement arguments, string name, int maxChars)
    {
        if (arguments.TryGetProperty(name, out JsonElement el) &&
            el.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(el.GetString()))
        {
            string value = el.GetString()!.Trim();
            return value.Length <= maxChars ? value : value[..maxChars];
        }

        return null;
    }

    private static long GetOptionalLong(JsonElement arguments, string name, long fallback)
    {
        if (arguments.TryGetProperty(name, out JsonElement el) &&
            el.ValueKind == JsonValueKind.Number &&
            el.TryGetInt64(out long value))
        {
            return Math.Max(0, value);
        }

        return fallback;
    }

    /// <summary>Payload JSON compatto: eventi a blocchi entro il limite dettaglio del canale.</summary>
    private static string SerializeBridgePayload(
        AntigravityBridgeStatus status,
        AntigravityBridgeEventsPage? events,
        string? message)
    {
        var included = new List<object>();
        long nextSeq = events?.NextSeq ?? status.LastEventSeq;
        bool hasMore = events?.HasMore ?? false;
        if (events is not null)
        {
            int budget = 2400;
            foreach (AntigravityBridgeEvent evt in events.Events)
            {
                string text = evt.Text.Length <= 600 ? evt.Text : evt.Text[..600] + "…";
                var item = new
                {
                    seq = evt.Seq,
                    type = evt.Type,
                    conversation_id = evt.ConversationId,
                    is_error = evt.IsError,
                    text
                };
                int cost = JsonSerializer.Serialize(item).Length;
                if (included.Count > 0 && cost > budget)
                {
                    hasMore = true;
                    nextSeq = included.Count > 0
                        ? events.Events[included.Count - 1].Seq
                        : nextSeq;
                    break;
                }

                budget -= cost;
                included.Add(item);
                nextSeq = evt.Seq;
            }

            if (included.Count < events.Events.Count)
            {
                hasMore = true;
            }
        }

        return JsonSerializer.Serialize(new
        {
            bridge = "antigravity",
            message,
            enabled = status.Enabled,
            installed = status.Installed,
            executable = status.ExecutableName,
            auth_state = status.AuthState.ToString(),
            auth_message = status.AuthMessage,
            state = status.State.ToString(),
            is_running = status.IsRunning,
            conversation_id = status.ConversationId,
            workspace = status.WorkspaceName,
            allowed_workspaces = status.AllowedWorkspaceNames,
            exit_code = status.ExitCode,
            last_error_kind = status.LastErrorKind.ToString(),
            last_error = status.LastError,
            last_event_seq = status.LastEventSeq,
            next_seq = nextSeq,
            has_more = hasMore,
            events = included
        });
    }

    private sealed class AntigravityBridgeDescriptorTool(string name, ToolRiskLevel risk, bool bypassConfirmation)
        : IAgentTool, IConditionalConfirmationTool
    {
        public ToolDefinition Definition { get; } = new(
            Name: name,
            Description: "Ponte Antigravity coordinato da Muse da remoto (prompt, continuazione, stato, eventi, stop).",
            RiskLevel: risk,
            ParametersSchema: JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone());

        public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
        {
            bypassReasonCode = bypassConfirmation ? "AntigravityBridgeStopImmediate" : string.Empty;
            return !bypassConfirmation;
        }

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Descriptor only: esecuzione nel RemoteCommandExecutor.");
    }

    private string RedactAllSecrets(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string current = ToolOutputSanitizer.Sanitize(text, activeApiKey: null, maxChars: MaxDashboardDetailChars).Text;
        foreach (string? secret in CollectActiveSecrets())
        {
            if (!string.IsNullOrWhiteSpace(secret))
            {
                current = SecretRedactor.Redact(current, secret);
            }
        }

        return current;
    }

    private IEnumerable<string?> CollectActiveSecrets()
    {
        if (_activeSecretsProvider is null)
        {
            return [];
        }

        try
        {
            return _activeSecretsProvider().ToArray();
        }
        catch
        {
            return [];
        }
    }

    private static string BuildWhatsAppSummary(string toolName, bool isSuccess, string detail)
    {
        string prefix = isSuccess ? $"OK ({toolName}): " : $"Non riuscito ({toolName}): ";
        string singleLine = string.Join(
            ' ',
            detail
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Take(3));

        if (string.IsNullOrWhiteSpace(singleLine))
        {
            return isSuccess
                ? $"Comando '{toolName}' completato."
                : $"Comando '{toolName}' non riuscito.";
        }

        return Truncate(prefix + singleLine, MaxWhatsAppSummaryChars);
    }

    private static string Truncate(string text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxChars)
        {
            return text;
        }

        return text[..Math.Max(1, maxChars - 3)] + "...";
    }
}
