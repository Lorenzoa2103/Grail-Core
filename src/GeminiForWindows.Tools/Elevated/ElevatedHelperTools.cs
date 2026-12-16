using System.Text.Json;
using GeminiForWindows.Core.Elevated;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools.System;

namespace GeminiForWindows.Tools.Elevated;

/// <summary>
/// DestructiveOrAdmin: closed-list admin operations through the separate elevated helper.
/// Confirmation comes from PolicyEngine before this runs; the helper re-validates everything.
/// </summary>
public sealed class ElevatedHelperTool(ElevatedHelperClientService service) : IAgentTool
{
    private readonly ElevatedHelperClientService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: ElevatedHelperClientService.ToolName,
        Description: "Operazioni amministrative da lista chiusa tramite helper elevato separato (stato/riavvio di pochi servizi Windows non critici, svuota cache DNS; richiede conferma locale e approvazione elevazione Windows).",
        RiskLevel: ToolRiskLevel.DestructiveOrAdmin,
        ParametersSchema: BuildSchema());

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "operation", 32, out string operation, out string? err))
        {
            return new ToolExecutionResult(false, string.Empty, err);
        }

        string? serviceId = null;
        if (arguments.ValueKind == JsonValueKind.Object &&
            arguments.TryGetProperty("service", out JsonElement serviceElement) &&
            serviceElement.ValueKind == JsonValueKind.String)
        {
            serviceId = serviceElement.GetString();
        }

        ElevatedOperationResult result = await _service
            .ExecuteAfterPolicyApprovalAsync(operation, serviceId, "agent_tool", cancellationToken)
            .ConfigureAwait(false);
        string json = JsonSerializer.Serialize(new
        {
            outcome = result.Outcome.ToString(),
            operation = result.Operation,
            service = result.ServiceId,
            service_status = result.ServiceStatus,
            message = result.Message
        });
        return new ToolExecutionResult(result.IsSuccess, json, result.IsSuccess ? null : result.Message);
    }

    private static JsonElement BuildSchema()
    {
        string services = string.Join(", ", ElevatedHelperCatalog.Services.Select(s => $"\"{s.Id}\""));
        return ToolArgumentParser.ParseSchema($$"""
            {
              "type": "object",
              "properties": {
                "operation": { "type": "string", "enum": ["GetServiceStatus", "RestartService", "FlushDnsCache"], "description": "Operazione della lista chiusa." },
                "service": { "type": "string", "enum": [{{services}}], "description": "Servizio della lista chiusa, richiesto per GetServiceStatus e RestartService." }
              },
              "required": ["operation"]
            }
            """);
    }
}
