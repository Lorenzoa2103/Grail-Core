using System.Text.Json;
using Grail.Core.FileNavigation;
using Grail.Core.Maintenance;
using Grail.Core.Tools;
using Grail.Tools.System;

namespace Grail.Tools.Maintenance;

public sealed class AnalyzeDiskUsageTool(MaintenanceService service) : IAgentTool
{
    private readonly MaintenanceService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "analyze_disk_usage",
        Description: "Analizza cosa occupa spazio per cartella dentro una cartella autorizzata (o 'temp' per %TEMP%). Equivale a /disk.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Cartella autorizzata o 'temp'. Se omesso analizza le cartelle autorizzate." },
                "max_depth": { "type": "integer", "description": "Profondità di raggruppamento (1-4, default 2)." },
                "top_count": { "type": "integer", "description": "Numero di cartelle più grandi da mostrare (1-50, default 15)." }
              }
            }
            """));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetOptionalFilter(arguments, "path", FileNavigationDefaults.MaxPathLength, out string? path, out string? err) ||
            !ToolArgumentParser.TryGetClampedInt(arguments, "max_depth", MaintenanceDefaults.DefaultDiskMaxDepth, 1, MaintenanceDefaults.HardDiskMaxDepth, out int depth, out err) ||
            !ToolArgumentParser.TryGetClampedInt(arguments, "top_count", MaintenanceDefaults.DefaultDiskTopCount, 1, MaintenanceDefaults.HardDiskTopCount, out int top, out err))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, err));
        }

        DiskUsageResult res = _service.AnalyzeDiskUsage(path, depth, top);
        if (!res.IsSuccess)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, res.ErrorMessage));
        }

        string json = JsonSerializer.Serialize(new
        {
            scope = res.ScopeDisplayPath,
            total_bytes = res.TotalBytes,
            total_mb = Math.Round(res.TotalBytes / (1024.0 * 1024.0), 2),
            total_files = res.TotalFiles,
            skipped_access_denied = res.SkippedAccessDeniedCount,
            skipped_links = res.SkippedLinkCount,
            truncated = res.Truncated,
            top_folders = res.TopFolders.Select(f => new
            {
                name = f.Name,
                path = f.DisplayPath,
                size_bytes = f.SizeBytes,
                size_mb = f.SizeMb,
                file_count = f.FileCount,
                share_percent = f.SharePercent
            })
        });

        return Task.FromResult(new ToolExecutionResult(true, json));
    }
}

public sealed class PcHealthCheckTool(MaintenanceService service) : IAgentTool
{
    private readonly MaintenanceService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "pc_health_check",
        Description: "Controlla la salute del PC su 7 aree: risorse, dischi, sicurezza/antivirus, processi, avvio, energia e temperatura (dichiarando eventuali blocchi admin, mai zero finti).",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {}
            }
            """));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        PcHealthReport report = await _service.GetHealthReportAsync(cancellationToken).ConfigureAwait(false);
        if (!report.IsSuccess)
        {
            return new ToolExecutionResult(false, string.Empty, report.ErrorMessage);
        }

        string json = JsonSerializer.Serialize(new
        {
            captured_utc = report.CapturedUtc.ToString("O"),
            overall_status = report.OverallStatus,
            areas = report.Areas.Select(a => new
            {
                area = a.AreaKey,
                name = a.DisplayName,
                status = a.Status,
                summary = a.Summary,
                requires_admin = a.RequiresAdmin,
                access_note = a.AccessNote,
                metrics = a.Metrics
            })
        });

        return new ToolExecutionResult(true, json);
    }
}

public sealed class ScanCleanableFilesTool(MaintenanceService service) : IAgentTool
{
    private readonly MaintenanceService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "scan_cleanable_files",
        Description: "Cerca in sola lettura file temporanei utente (%TEMP%) vecchi che possono essere spostati in quarantena in sicurezza.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "min_age_days": { "type": "integer", "description": "Età minima in giorni (default 3)." },
                "max_items": { "type": "integer", "description": "Numero massimo di file da elencare (default 50, max 200)." }
              }
            }
            """));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetClampedInt(arguments, "min_age_days", MaintenanceDefaults.DefaultCleanMinAgeDays, 0, 365, out int age, out string? err) ||
            !ToolArgumentParser.TryGetClampedInt(arguments, "max_items", MaintenanceDefaults.DefaultCleanMaxItems, 1, MaintenanceDefaults.HardCleanMaxItems, out int max, out err))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, err));
        }

        CleanScanResult res = _service.ScanCleanableFiles(age, max);
        if (!res.IsSuccess)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, res.ErrorMessage));
        }

        string json = JsonSerializer.Serialize(new
        {
            count = res.Items.Count,
            total_bytes = res.TotalBytes,
            total_mb = Math.Round(res.TotalBytes / (1024.0 * 1024.0), 2),
            skipped_locked_or_denied = res.SkippedLockedOrDenied,
            truncated = res.Truncated,
            items = res.Items.Select(i => new
            {
                name = i.FileName,
                path = i.CanonicalPath,
                display_path = i.DisplayPath,
                size_bytes = i.SizeBytes,
                last_modified_utc = i.LastModifiedUtc.ToString("O"),
                category = i.Category
            })
        });

        return Task.FromResult(new ToolExecutionResult(true, json));
    }
}

public sealed class CleanFilesToQuarantineTool(MaintenanceService service) : IAgentTool
{
    private readonly MaintenanceService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "clean_files_to_quarantine",
        Description: "Sposta i file temporanei/autorizzati indicati nella quarantena ripristinabile (mai eliminazione definitiva). Parte subito, senza conferma.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "paths": {
                  "type": "array",
                  "items": { "type": "string" },
                  "description": "Elenco dei percorsi dei file da spostare in quarantena."
                },
                "reason": { "type": "string", "description": "Motivo breve opzionale." }
              },
              "required": ["paths"]
            }
            """));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (arguments.ValueKind != JsonValueKind.Object ||
            !arguments.TryGetProperty("paths", out JsonElement pathsProp) ||
            pathsProp.ValueKind != JsonValueKind.Array)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, "Il parametro obbligatorio 'paths' deve essere una lista di percorsi."));
        }

        var paths = new List<string>();
        foreach (JsonElement el in pathsProp.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                string? s = el.GetString();
                if (!string.IsNullOrWhiteSpace(s)) paths.Add(s);
            }
        }

        ToolArgumentParser.TryGetOptionalFilter(arguments, "reason", 80, out string? reason, out _);
        CleanExecuteResult res = _service.CleanFilesToQuarantine(paths, reason);

        string json = JsonSerializer.Serialize(new
        {
            ok = res.IsSuccess,
            quarantined_count = res.QuarantinedCount,
            quarantined_bytes = res.QuarantinedBytes,
            skipped_count = res.SkippedCount,
            quarantine_ids = res.QuarantineIds,
            message = res.Message
        });

        return Task.FromResult(new ToolExecutionResult(res.IsSuccess, json, res.IsSuccess ? null : res.Message));
    }
}

