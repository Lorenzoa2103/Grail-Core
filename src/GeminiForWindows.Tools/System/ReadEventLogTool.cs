using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using GeminiForWindows.Core.Tools;

namespace GeminiForWindows.Tools.System;

/// <summary>
/// Read-only tool reading recent Windows Event Log entries from Application or System logs.
/// </summary>
public sealed class ReadEventLogTool : IAgentTool
{
    public const int DefaultLimit = 15;
    public const int MaxLimit = 30;
    private const int MaxScanEntries = 500;

    private static readonly HashSet<string> AllowedLogs = new(StringComparer.Ordinal)
    {
        "application",
        "system"
    };

    private static readonly HashSet<string> AllowedLevels = new(StringComparer.Ordinal)
    {
        "all",
        "error",
        "warning"
    };

    public ToolDefinition Definition { get; } = new(
        Name: "read_event_log",
        Description: "Legge gli eventi recenti del Registro Eventi di Windows (solo Application o System) in sola lettura.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "log_name": { "type": "string", "enum": ["Application", "System"], "description": "Nome registro: Application (default) o System." },
                "level": { "type": "string", "enum": ["all", "error", "warning"], "description": "Filtro gravità: error (default), warning o all." },
                "limit": { "type": "integer", "description": "Numero massimo di eventi (1-30, default 15)." }
              }
            }
            """));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetAllowedString(arguments, "log_name", "application", AllowedLogs, out string logNameLower, out string? logErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, logErr));
        }

        if (!ToolArgumentParser.TryGetAllowedString(arguments, "level", "error", AllowedLevels, out string levelFilter, out string? levelErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, levelErr));
        }

        if (!ToolArgumentParser.TryGetClampedInt(arguments, "limit", DefaultLimit, 1, MaxLimit, out int limit, out string? limitErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, limitErr));
        }

        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, "Strumento disponibile solo su Windows."));
        }

        string canonicalLog = logNameLower == "system" ? "System" : "Application";
        var items = new List<object>();

        try
        {
            using var eventLog = new EventLog(canonicalLog);
            int totalCount = eventLog.Entries.Count;
            int minIndex = Math.Max(0, totalCount - MaxScanEntries);

            for (int i = totalCount - 1; i >= minIndex && items.Count < limit; i--)
            {
                cancellationToken.ThrowIfCancellationRequested();
                EventLogEntry entry;
                try
                {
                    entry = eventLog.Entries[i];
                }
                catch
                {
                    continue;
                }

                if (levelFilter == "error" && entry.EntryType != EventLogEntryType.Error)
                {
                    continue;
                }

                if (levelFilter == "warning" && entry.EntryType != EventLogEntryType.Warning)
                {
                    continue;
                }

                string msg = (entry.Message ?? string.Empty).Replace("\r\n", " ").Replace('\n', ' ').Trim();
                if (msg.Length > 240)
                {
                    msg = string.Concat(msg.AsSpan(0, 240), "...");
                }

                items.Add(new
                {
                    time_utc = entry.TimeGenerated.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                    level = entry.EntryType.ToString(),
                    source = entry.Source,
                    event_id = entry.InstanceId & 0xFFFF,
                    message = msg
                });
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, $"Errore lettura Event Log '{canonicalLog}': {ex.Message}"));
        }

        string json = JsonSerializer.Serialize(new
        {
            log_name = canonicalLog,
            level = levelFilter,
            returned = items.Count,
            entries = items
        });

        return Task.FromResult(new ToolExecutionResult(true, json));
    }
}
