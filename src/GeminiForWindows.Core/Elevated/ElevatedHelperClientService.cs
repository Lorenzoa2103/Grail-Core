using System.Text.Json;
using GeminiForWindows.Core.Policy;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;

namespace GeminiForWindows.Core.Elevated;

/// <summary>Transport to the elevated helper process. Implemented over an ACL-restricted named pipe.</summary>
public interface IElevatedHelperTransport
{
    Task<ElevatedHelperResponse> SendAsync(ElevatedHelperRequest request, TimeSpan timeout, CancellationToken cancellationToken = default);
}

/// <summary>
/// Client side of the elevated helper: the app itself never runs as admin. Mutating operations
/// require local confirmation through PolicyEngine (DestructiveOrAdmin) before the helper is
/// even launched; the helper then re-validates everything as untrusted input. Kill switch is
/// checked before and after confirmation. Audit is metadata-only.
/// </summary>
public sealed class ElevatedHelperClientService
{
    public const string ToolName = "elevated_helper";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    private readonly IElevatedHelperTransport _transport;
    private readonly PolicyEngine _policyEngine;
    private readonly SqliteChatStore _store;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly TimeSpan _timeout;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ElevatedHelperClientService(
        IElevatedHelperTransport transport,
        PolicyEngine policyEngine,
        SqliteChatStore store,
        SharedKillSwitchState? sharedKillSwitch = null,
        TimeSpan? timeout = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _sharedKillSwitch = sharedKillSwitch;
        _timeout = timeout is { } t && t > TimeSpan.Zero ? t : DefaultTimeout;
    }

    /// <summary>UI / direct callers: mutating operations ask local confirmation through PolicyEngine.</summary>
    public Task<ElevatedOperationResult> ExecuteAsync(string operation, string? serviceId, string triggerSource = "ui", CancellationToken cancellationToken = default) =>
        ExecuteCoreAsync(operation, serviceId, triggerSource, requireConfirmation: true, cancellationToken);

    /// <summary>Tool path: the registry/policy pipeline already obtained confirmation (DestructiveOrAdmin).</summary>
    public Task<ElevatedOperationResult> ExecuteAfterPolicyApprovalAsync(string operation, string? serviceId, string triggerSource = "agent_tool", CancellationToken cancellationToken = default) =>
        ExecuteCoreAsync(operation, serviceId, triggerSource, requireConfirmation: false, cancellationToken);

    private async Task<ElevatedOperationResult> ExecuteCoreAsync(
        string operation, string? serviceId, string trigger, bool requireConfirmation, CancellationToken cancellationToken)
    {
        if (!ElevatedHelperCatalog.TryParseOperation(operation, out ElevatedOperation parsed))
        {
            return Record("unknown", trigger, null, ElevatedOperationOutcome.BlockedUnknownOperation,
                "Operazione non presente nella lista chiusa dell'helper elevato.");
        }

        string opName = parsed.ToString();
        ElevatedServiceDefinition? service = null;
        if (ElevatedHelperCatalog.RequiresService(parsed) &&
            !ElevatedHelperCatalog.TryGetService(serviceId, out service))
        {
            return Record(opName, trigger, null, ElevatedOperationOutcome.BlockedUnknownService,
                "Servizio non presente nella lista chiusa dell'helper elevato.");
        }

        if (IsKillSwitchEngaged())
        {
            return Record(opName, trigger, service?.Id, ElevatedOperationOutcome.BlockedKillSwitch,
                "Operazione bloccata dal kill switch globale.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (requireConfirmation && ElevatedHelperCatalog.IsMutating(parsed))
            {
                ElevatedOperationResult? denied = await ConfirmAsync(parsed, service, trigger, cancellationToken).ConfigureAwait(false);
                if (denied is not null)
                {
                    return denied;
                }
            }

            if (IsKillSwitchEngaged())
            {
                return Record(opName, trigger, service?.Id, ElevatedOperationOutcome.BlockedKillSwitch,
                    "Operazione bloccata dal kill switch globale.");
            }

            var request = new ElevatedHelperRequest(Guid.NewGuid().ToString("N"), opName, service?.Id);
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(_timeout);
                ElevatedHelperResponse response = await _transport
                    .SendAsync(request, _timeout, timeoutCts.Token)
                    .ConfigureAwait(false);
                ElevatedOperationOutcome outcome = response.IsSuccess
                    ? ElevatedOperationOutcome.Succeeded
                    : ElevatedOperationOutcome.Failed;
                return Record(opName, trigger, service?.Id, outcome, response.Message,
                    isSuccess: response.IsSuccess, serviceStatus: response.ServiceStatus);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Record(opName, trigger, service?.Id, ElevatedOperationOutcome.FailedTimeout,
                    "Helper elevato non ha risposto entro il tempo limite; processo terminato.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Record(opName, trigger, service?.Id, ElevatedOperationOutcome.FailedHelperUnavailable,
                    $"Helper elevato non disponibile ({ex.GetType().Name}). Verifica che l'eseguibile helper sia presente accanto all'app e approva la richiesta di elevazione Windows.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ElevatedOperationResult?> ConfirmAsync(
        ElevatedOperation operation, ElevatedServiceDefinition? service, string trigger, CancellationToken cancellationToken)
    {
        string description = operation switch
        {
            ElevatedOperation.RestartService => $"Riavvia il servizio Windows '{service?.DisplayName}' tramite helper elevato separato.",
            ElevatedOperation.FlushDnsCache => "Svuota la cache DNS tramite helper elevato separato.",
            _ => "Operazione helper elevato."
        };
        using JsonDocument preview = JsonDocument.Parse(
            JsonSerializer.Serialize(new { operation = operation.ToString(), service = service?.Id }));
        PolicyEvaluation evaluation = await _policyEngine
            .EvaluateAsync(ToolName, new ConfirmationDescriptor(description), preview.RootElement, null, cancellationToken)
            .ConfigureAwait(false);
        _store.AppendPolicyAuditEntry(null, ToolName, ToolRiskLevel.DestructiveOrAdmin,
            evaluation.Decision.ToString(), evaluation.ReasonCode);
        if (evaluation.IsPermitted)
        {
            return null;
        }

        ElevatedOperationOutcome outcome = evaluation.Decision switch
        {
            PolicyDecision.DeniedKillSwitch => ElevatedOperationOutcome.BlockedKillSwitch,
            PolicyDecision.DeniedNoConfirmationHandler => ElevatedOperationOutcome.BlockedNoConfirmationHandler,
            _ => ElevatedOperationOutcome.BlockedConfirmationDenied
        };
        return Record(operation.ToString(), trigger, service?.Id, outcome, evaluation.UserFacingMessage);
    }

    private ElevatedOperationResult Record(
        string operation, string trigger, string? serviceId, ElevatedOperationOutcome outcome,
        string message, bool isSuccess = false, string? serviceStatus = null)
    {
        _store.AppendElevatedAuditEntry(operation, trigger, serviceId, outcome.ToString(), $"{operation}:{outcome}");
        return new ElevatedOperationResult(isSuccess, outcome, operation, serviceId, serviceStatus, message);
    }

    private bool IsKillSwitchEngaged() =>
        _policyEngine.KillSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private sealed class ConfirmationDescriptor(string description) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(
            Name: ToolName,
            Description: description,
            RiskLevel: ToolRiskLevel.DestructiveOrAdmin,
            ParametersSchema: JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone());

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Synthetic descriptor only.");
    }
}
