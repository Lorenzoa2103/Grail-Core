using System.Text.Json;
using Grail.Core.Integrations;
using Grail.Core.Tools;

namespace Grail.Tools.Remote;

internal static class RustDeskToolSchemaHelper
{
    public static JsonElement ParseSchema(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}

public sealed class RustDeskStatusTool(RustDeskService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "rustdesk_status",
        Description: "Controlla lo stato di RustDesk (controllo desktop remoto ufficiale): installato, attivo/fermo, ID dispositivo, modalità server (pubblico/proprio) e se la password permanente è configurata. Non restituisce mai la password.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: RustDeskToolSchemaHelper.ParseSchema("""{"type":"object","properties":{}}"""));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        RustDeskStatusSnapshot snap = await service.CheckStatusAsync(cancellationToken).ConfigureAwait(false);
        var payload = new
        {
            installed = snap.IsInstalled,
            running = snap.IsRunning,
            service_running = snap.IsServiceRunning,
            state = snap.State.ToString(),
            device_id = snap.DeviceId,
            has_permanent_password = snap.HasPermanentPassword,
            server_mode = snap.ServerMode,
            custom_id_server = snap.CustomIdServerHost,
            summary = snap.Summary
        };

        return new ToolExecutionResult(true, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }
}

public sealed class RustDeskControlTool(RustDeskService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "rustdesk_control",
        Description: "Avvia, ferma o verifica RustDesk (controllo desktop remoto ufficiale). Azioni ammesse: start, stop, check. Richiede conferma per avviare o fermare.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: RustDeskToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "action": {
              "type": "string",
              "enum": ["start", "stop", "check"],
              "description": "Azione da eseguire su RustDesk."
            }
          },
          "required": ["action"]
        }
        """));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        string action = arguments.ValueKind == JsonValueKind.Object &&
                        arguments.TryGetProperty("action", out JsonElement el) &&
                        el.ValueKind == JsonValueKind.String
            ? el.GetString()?.Trim().ToLowerInvariant() ?? string.Empty
            : string.Empty;

        RustDeskOperationResult result = action switch
        {
            "start" => await service.SetEnabledAsync(true, "tool", cancellationToken).ConfigureAwait(false),
            "stop" => await service.SetEnabledAsync(false, "tool", cancellationToken).ConfigureAwait(false),
            "check" => new RustDeskOperationResult(true, "check", (await service.CheckStatusAsync(cancellationToken).ConfigureAwait(false)).Summary),
            _ => new RustDeskOperationResult(false, "invalid_action", "Azione non valida. Usa 'start', 'stop' o 'check'.")
        };

        return new ToolExecutionResult(
            result.IsSuccess,
            JsonSerializer.Serialize(new
            {
                ok = result.IsSuccess,
                method = result.Method,
                requires_elevation = result.RequiresElevation,
                message = result.Message
            }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
