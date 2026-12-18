using System.Text.Json;
using Grail.Core.Power;
using Grail.Core.Tools;
using Grail.Tools.System;

namespace Grail.Tools.Actions;

/// <summary>
/// Closed-list Windows power tool: suspend (standby), lock (screen lock), hibernate.
/// Task 71: 'suspend' and 'lock' run with no confirmation, also remotely;
/// only true Windows 'hibernate' asks locally and is denied from remote channels.
/// Maintainer terminology: 'ibernazione' means suspend (PC sleeps), 'standby/sospensione' means lock (lock screen).
/// KillSwitch and metadata-only audit remain mandatory for all actions.
/// </summary>
public sealed class SuspendPcTool : IAgentTool, IConditionalConfirmationTool
{
    public const string SuspendBypassReasonCode = "ApprovedExceptionSuspendNoConfirmation";

    private readonly SystemPowerService _powerService;

    public ToolDefinition Definition { get; }

    public SuspendPcTool(SystemPowerService powerService)
    {
        _powerService = powerService ?? throw new ArgumentNullException(nameof(powerService));

        Definition = new ToolDefinition(
            Name: SystemPowerService.ToolName,
            Description: "Esegue un'azione di alimentazione Windows da lista chiusa: 'suspend' (ibernazione nella terminologia del maintainer: il PC dorme, nessuna conferma, anche da remoto), 'lock' (standby/sospensione: schermata di blocco, nessuna conferma) o 'hibernate' (ibernazione Windows vera: conferma locale obbligatoria e mai da remoto). Rispetta sempre kill switch e audit.",
            RiskLevel: ToolRiskLevel.ReversibleWrite,
            ParametersSchema: ToolArgumentParser.ParseSchema("""
                {
                  "type": "object",
                  "properties": {
                    "action": {
                      "type": "string",
                      "enum": ["suspend", "lock", "hibernate"],
                      "description": "Azione da eseguire: 'suspend' (Sospendi), 'lock' (blocca schermo) o 'hibernate' (ibernazione)."
                    },
                    "reason": {
                      "type": "string",
                      "description": "Breve motivo opzionale (non sensibile, max 160 caratteri)."
                    }
                  },
                  "required": ["action"]
                }
                """));
    }

    public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
    {
        bypassReasonCode = SuspendBypassReasonCode;
        return arguments.ValueKind == JsonValueKind.Object &&
               arguments.TryGetProperty("action", out JsonElement actionProp) &&
               actionProp.ValueKind == JsonValueKind.String &&
               string.Equals(actionProp.GetString()?.Trim(), "hibernate", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "action", 32, out string rawAction, out string? actionErr))
        {
            return new ToolExecutionResult(false, string.Empty, actionErr);
        }

        if (!SystemPowerService.TryParseAction(rawAction, out PowerAction action))
        {
            return new ToolExecutionResult(
                false,
                string.Empty,
                "Azione di alimentazione non consentita. Valori ammessi: 'suspend', 'lock', 'hibernate'.");
        }

        PowerActionResult result = await _powerService
            .ExecuteAsync(action, triggerSource: "tool", cancellationToken)
            .ConfigureAwait(false);

        string payload = JsonSerializer.Serialize(new
        {
            ok = result.IsSuccess,
            action = SystemPowerService.ToActionName(action),
            outcome = result.Outcome.ToString(),
            message = result.Message,
            snapshot_saved = result.SnapshotSaved,
            report_synced = result.ReportSynced,
            backend_notified = result.BackendNotified,
            warning = result.Warning
        });

        return new ToolExecutionResult(
            IsSuccess: result.IsSuccess,
            Output: payload,
            ErrorMessage: result.IsSuccess ? null : result.Message);
    }
}

