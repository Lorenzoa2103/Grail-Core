using System.Text.Json;
using GeminiForWindows.Core.Snapshot;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools.System;

namespace GeminiForWindows.Tools.Snapshot;

/// <summary>
/// Read-only agent tool that verifies the SHA-256 hash chain integrity of local PC snapshots.
/// Returns metadata and structured integrity issues only.
/// </summary>
public sealed class VerifySnapshotChainTool : IAgentTool
{
    private readonly SystemSnapshotService _snapshotService;

    public VerifySnapshotChainTool(SystemSnapshotService snapshotService)
    {
        _snapshotService = snapshotService ?? throw new ArgumentNullException(nameof(snapshotService));
    }

    public ToolDefinition Definition { get; } = new(
        Name: "verify_snapshot_chain",
        Description: "Verifica l'integrità della catena hash SHA-256 dei report snapshot locali per rilevare modifiche, cancellazioni o corruzioni. Restituisce solo metadati ed eventuali anomalie.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""{"type":"object","properties":{}}"""));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        SnapshotChainVerificationResult result = await _snapshotService
            .VerifyChainAsync(triggerSource: "agent_tool", cancellationToken)
            .ConfigureAwait(false);

        string json = JsonSerializer.Serialize(result);
        return new ToolExecutionResult(IsSuccess: true, Output: json);
    }
}
