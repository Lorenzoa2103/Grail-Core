using System.Globalization;
using System.Text.Json;
using GeminiForWindows.Core.Snapshot;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools.System;

namespace GeminiForWindows.Tools.Snapshot;

/// <summary>
/// Read-only agent tool that captures a redacted versioned JSON snapshot of the PC state
/// in %LOCALAPPDATA%\GeminiForWindows\snapshots and returns metadata only.
/// </summary>
public sealed class CaptureSystemSnapshotTool : IAgentTool
{
    private readonly SystemSnapshotService _snapshotService;

    public CaptureSystemSnapshotTool(SystemSnapshotService snapshotService)
    {
        _snapshotService = snapshotService ?? throw new ArgumentNullException(nameof(snapshotService));
    }

    public ToolDefinition Definition { get; } = new(
        Name: "capture_system_snapshot",
        Description: "Genera uno snapshot di stato del PC in sola lettura (hardware, build Windows, driver, app, servizi, rete, dischi, errori recenti), redatto dai dati sensibili e salvato localmente in JSON fuori dal repo. Restituisce solo i metadati.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""{"type":"object","properties":{}}"""));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        SnapshotGenerationResult result = await _snapshotService
            .CaptureAndSaveAsync(triggerSource: "agent_tool", cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return new ToolExecutionResult(
                IsSuccess: false,
                Output: string.Empty,
                ErrorMessage: result.ErrorMessage ?? "Errore generazione snapshot.");
        }

        // Return metadata only (never full local path containing username, never raw snapshot body).
        string json = JsonSerializer.Serialize(new
        {
            snapshot_id = result.SnapshotId,
            schema_version = result.SchemaVersion,
            captured_utc = result.CapturedUtc.ToString("O", CultureInfo.InvariantCulture),
            file_name = result.FileName,
            file_size_bytes = result.FileSizeBytes,
            drivers_count = result.DriversCount,
            installed_apps_count = result.AppsCount,
            services_count = result.ServicesCount,
            network_interfaces_count = result.NetworkInterfacesCount,
            disks_count = result.DisksCount,
            recent_errors_count = result.RecentErrorsCount,
            redactions_applied = result.RedactionsApplied,
            chain_sequence = result.ChainSequence,
            chain_hash = result.ChainHash
        });

        return new ToolExecutionResult(IsSuccess: true, Output: json);
    }
}

