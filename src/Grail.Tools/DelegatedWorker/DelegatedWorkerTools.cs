using System.Text.Json;
using Grail.Core.DelegatedWorker;
using Grail.Core.Tools;

namespace Grail.Tools.DelegatedWorker;

internal static class DelegatedWorkerToolSchemaHelper
{
    public static JsonElement ParseSchema(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    public static string? GetOptionalString(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object &&
        args.TryGetProperty(name, out JsonElement el) &&
        el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;
}

public sealed class WorkerStatusTool(DelegatedWorkerService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "worker_status",
        Description: "Controlla lo stato dell'operaio delegato (n8n locale o Zapier cloud): attivo/spento, installazione, raggiungibilità, numero di flussi configurati e note oneste sui limiti.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: DelegatedWorkerToolSchemaHelper.ParseSchema("""{"type":"object","properties":{}}"""));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        DelegatedWorkerStatusSnapshot snap = await service.RefreshStatusAsync(probeN8nHealth: true, cancellationToken).ConfigureAwait(false);
        var payload = new
        {
            enabled = snap.Enabled,
            active_engine = snap.ActiveEngine.ToString(),
            readiness = snap.ReadinessState.ToString(),
            badge = snap.BadgeText,
            summary = snap.HonestSummary,
            engine_notice = snap.EngineNotice,
            configured_workflows = snap.ConfiguredWorkflowCount,
            active_engine_workflows = snap.ActiveEngineWorkflowCount,
            n8n_installed = snap.N8nStatus.N8nInstalled,
            n8n_healthy = snap.N8nStatus.IsHealthy,
            n8n_base_url = snap.N8nStatus.BaseUrl
        };

        return new ToolExecutionResult(true, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }
}

public sealed class WorkerListWorkflowsTool(DelegatedWorkerService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "worker_list_workflows",
        Description: "Elenca i flussi di automazione autorizzati configurati nell'operaio delegato (n8n locale e Zapier cloud). Non espone mai URL segreti o token.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: DelegatedWorkerToolSchemaHelper.ParseSchema("""{"type":"object","properties":{}}"""));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<DelegatedWorkflowDefinition> list = service.GetWorkflows();
        var items = list.Select(w => new
        {
            id = w.Id,
            name = w.Name,
            description = w.Description,
            engine = w.Engine.ToString(),
            risk_level = w.EffectiveRiskLevel.ToString(),
            configured = w.Engine == DelegatedWorkerEngine.N8nLocal
                ? !string.IsNullOrWhiteSpace(w.N8nWebhookPath)
                : w.HasZapierWebhookUrl
        }).ToArray();

        string json = JsonSerializer.Serialize(new { count = items.Length, workflows = items }, new JsonSerializerOptions { WriteIndented = true });
        return Task.FromResult(new ToolExecutionResult(true, json));
    }
}

public sealed class WorkerRunWorkflowTool(DelegatedWorkerService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "worker_run_workflow",
        Description: "Delega l'esecuzione di un flusso autorizzato all'operaio delegato (n8n locale o Zapier cloud). Richiede conferma secondo la policy Grail (i flussi sensibili richiedono sempre conferma locale sul PC).",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: DelegatedWorkerToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "workflow": { "type": "string", "description": "ID o nome esatto del flusso autorizzato da avviare." },
            "note": { "type": "string", "description": "Breve nota o descrizione opzionale da allegare al flusso." },
            "data": { "type": "object", "description": "Oggetto JSON opzionale con i dati da passare al flusso (mai password o chiavi API)." }
          },
          "required": ["workflow"]
        }
        """));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        string workflow = DelegatedWorkerToolSchemaHelper.GetOptionalString(arguments, "workflow") ?? string.Empty;
        string? note = DelegatedWorkerToolSchemaHelper.GetOptionalString(arguments, "note");
        JsonElement? data = arguments.ValueKind == JsonValueKind.Object &&
                            arguments.TryGetProperty("data", out JsonElement dataEl)
            ? dataEl.Clone()
            : null;

        DelegatedWorkflowRunResult result = await service.RunWorkflowAsync(
            workflow,
            payloadData: data,
            note: note,
            alreadyConfirmedStandardByPolicy: true,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            string output = string.IsNullOrWhiteSpace(result.UntrustedResponseText)
                ? result.Message
                : $"{result.Message}{Environment.NewLine}{result.UntrustedResponseText}";
            return new ToolExecutionResult(true, output);
        }

        return new ToolExecutionResult(false, result.UntrustedResponseText ?? string.Empty, result.Message);
    }
}
