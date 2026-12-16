using System.Diagnostics;
using System.Text.Json;
using GeminiForWindows.Core.Tools;

namespace GeminiForWindows.Tools.System;

/// <summary>
/// Read-only tool returning top running processes sorted by memory usage with typed limit and name filter.
/// </summary>
public sealed class ListProcessesTool : IAgentTool
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 50;

    public ToolDefinition Definition { get; } = new(
        Name: "list_processes",
        Description: "Elenca i processi Windows attivi in sola lettura ordinati per memoria (Working Set) decrescente.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "limit": { "type": "integer", "description": "Numero massimo di processi (1-50, default 20)." },
                "name_filter": { "type": "string", "description": "Filtro opzionale sul nome del processo (case-insensitive)." }
              }
            }
            """));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetClampedInt(arguments, "limit", DefaultLimit, 1, MaxLimit, out int limit, out string? limitErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, limitErr));
        }

        if (!ToolArgumentParser.TryGetOptionalFilter(arguments, "name_filter", 64, out string? nameFilter, out string? filterErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, filterErr));
        }

        var entries = new List<(int Pid, string Name, long WorkingSetBytes)>();
        Process[] processes = Process.GetProcesses();
        try
        {
            foreach (Process proc in processes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    string name = proc.ProcessName;
                    if (nameFilter is not null && !name.Contains(nameFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    entries.Add((proc.Id, name, proc.WorkingSet64));
                }
                catch
                {
                    // Skip processes that exited or deny metadata access.
                }
            }
        }
        finally
        {
            foreach (Process proc in processes)
            {
                proc.Dispose();
            }
        }

        var top = entries
            .OrderByDescending(p => p.WorkingSetBytes)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(p => new
            {
                pid = p.Pid,
                name = p.Name,
                memory_mb = Math.Round(p.WorkingSetBytes / 1_048_576.0, 1)
            })
            .ToArray();

        string json = JsonSerializer.Serialize(new
        {
            total_matched = entries.Count,
            returned = top.Length,
            processes = top
        });

        return Task.FromResult(new ToolExecutionResult(IsSuccess: true, Output: json));
    }
}
