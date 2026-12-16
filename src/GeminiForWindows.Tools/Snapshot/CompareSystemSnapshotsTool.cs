using System.Text.Json;
using GeminiForWindows.Core.Snapshot;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools.System;

namespace GeminiForWindows.Tools.Snapshot;

/// <summary>
/// Read-only agent tool that computes a redacted diff between two local PC snapshots
/// (defaults to the latest two snapshots in the local hash chain).
/// </summary>
public sealed class CompareSystemSnapshotsTool : IAgentTool
{
    private readonly SystemSnapshotService _snapshotService;

    public CompareSystemSnapshotsTool(SystemSnapshotService snapshotService)
    {
        _snapshotService = snapshotService ?? throw new ArgumentNullException(nameof(snapshotService));
    }

    public ToolDefinition Definition { get; } = new(
        Name: "compare_system_snapshots",
        Description: "Confronta due snapshot di stato del PC (di default gli ultimi due nella catena locale) evidenziando i cambiamenti rilevanti su app, servizi, driver, dischi, errori recenti, build Windows, hardware e rete. Tutti i dati sensibili sono redatti.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "from_snapshot_id": {
                  "type": "string",
                  "description": "ID (o prefisso >= 8 caratteri) dello snapshot precedente; opzionale (default: penultimo)."
                },
                "to_snapshot_id": {
                  "type": "string",
                  "description": "ID (o prefisso >= 8 caratteri) dello snapshot successivo; opzionale (default: ultimo)."
                }
              }
            }
            """));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetOptionalFilter(arguments, "from_snapshot_id", 64, out string? fromId, out string? fromErr))
        {
            return new ToolExecutionResult(IsSuccess: false, Output: string.Empty, ErrorMessage: fromErr);
        }

        if (!ToolArgumentParser.TryGetOptionalFilter(arguments, "to_snapshot_id", 64, out string? toId, out string? toErr))
        {
            return new ToolExecutionResult(IsSuccess: false, Output: string.Empty, ErrorMessage: toErr);
        }

        SnapshotDiffOperationResult result = await _snapshotService
            .CompareSnapshotsAsync(fromId, toId, triggerSource: "agent_tool", cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess || result.Diff is null)
        {
            return new ToolExecutionResult(
                IsSuccess: false,
                Output: string.Empty,
                ErrorMessage: result.ErrorMessage ?? "Errore confronto snapshot.");
        }

        string json = JsonSerializer.Serialize(result.Diff);
        return new ToolExecutionResult(IsSuccess: true, Output: json);
    }
}
