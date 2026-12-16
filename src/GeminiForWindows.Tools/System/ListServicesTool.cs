using System.ServiceProcess;
using System.Text.Json;
using GeminiForWindows.Core.Tools;

namespace GeminiForWindows.Tools.System;

/// <summary>
/// Read-only tool returning Windows services filtered by status and name.
/// </summary>
public sealed class ListServicesTool : IAgentTool
{
    public const int DefaultLimit = 25;
    public const int MaxLimit = 50;

    private static readonly HashSet<string> AllowedStatuses = new(StringComparer.Ordinal)
    {
        "all",
        "running",
        "stopped"
    };

    public ToolDefinition Definition { get; } = new(
        Name: "list_services",
        Description: "Elenca i servizi Windows in sola lettura con filtro opzionale su stato ('all', 'running', 'stopped') e nome.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "status": { "type": "string", "enum": ["all", "running", "stopped"], "description": "Stato servizi: all, running o stopped." },
                "name_filter": { "type": "string", "description": "Filtro opzionale su nome o display name." },
                "limit": { "type": "integer", "description": "Numero massimo di servizi (1-50, default 25)." }
              }
            }
            """));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetAllowedString(arguments, "status", "all", AllowedStatuses, out string statusFilter, out string? statusErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, statusErr));
        }

        if (!ToolArgumentParser.TryGetOptionalFilter(arguments, "name_filter", 64, out string? nameFilter, out string? filterErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, filterErr));
        }

        if (!ToolArgumentParser.TryGetClampedInt(arguments, "limit", DefaultLimit, 1, MaxLimit, out int limit, out string? limitErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, limitErr));
        }

        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, "Strumento disponibile solo su Windows."));
        }

        var entries = new List<(string Name, string DisplayName, string Status)>();
        ServiceController[] services = ServiceController.GetServices();
        try
        {
            foreach (ServiceController svc in services)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    ServiceControllerStatus currentStatus = svc.Status;
                    if (statusFilter == "running" && currentStatus != ServiceControllerStatus.Running)
                    {
                        continue;
                    }

                    if (statusFilter == "stopped" && currentStatus != ServiceControllerStatus.Stopped)
                    {
                        continue;
                    }

                    if (nameFilter is not null &&
                        !svc.ServiceName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase) &&
                        !svc.DisplayName.Contains(nameFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    entries.Add((svc.ServiceName, svc.DisplayName, currentStatus.ToString()));
                }
                catch
                {
                    // Skip inaccessible services.
                }
            }
        }
        finally
        {
            foreach (ServiceController svc in services)
            {
                svc.Dispose();
            }
        }

        var resultItems = entries
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(s => new
            {
                name = s.Name,
                display_name = s.DisplayName,
                status = s.Status
            })
            .ToArray();

        string json = JsonSerializer.Serialize(new
        {
            total_matched = entries.Count,
            returned = resultItems.Length,
            services = resultItems
        });

        return Task.FromResult(new ToolExecutionResult(IsSuccess: true, Output: json));
    }
}
