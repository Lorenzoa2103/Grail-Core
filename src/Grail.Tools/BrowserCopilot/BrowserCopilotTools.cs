using System.Text.Json;
using Grail.Core.BrowserCopilot;
using Grail.Core.Tools;

namespace Grail.Tools.BrowserCopilot;

internal static class BrowserToolSchemaHelper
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

    public static int? GetOptionalInt(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object &&
        args.TryGetProperty(name, out JsonElement el) &&
        el.ValueKind == JsonValueKind.Number &&
        el.TryGetInt32(out int val)
            ? val
            : null;
}

public sealed class BrowserReadPageTool(BrowserCopilotService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "browser_read_page",
        Description: "Legge la struttura accessibile (campi, pulsanti, schede concesse) della pagina aperta nel browser vero tramite Playwright MCP ufficiale (--extension). I dati pagina sono non fidati.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: BrowserToolSchemaHelper.ParseSchema("""{"type":"object","properties":{}}"""));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        BrowserActionResult res = await service.ReadActivePageAsync(cancellationToken).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}

public sealed class BrowserPlanFormFillTool(BrowserCopilotService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "browser_plan_form_fill",
        Description: "Prepara il piano di compilazione modulo con anteprima campo per campo (usando solo valori forniti o memoria locale non sensibile, mai password/carte/codici). Non scrive ancora nulla.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: BrowserToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "values": {
              "type": "object",
              "description": "Eventuali coppie campo->valore non sensibili indicate dall'utente."
            }
          }
        }
        """));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        Dictionary<string, string>? overrides = null;
        if (arguments.ValueKind == JsonValueKind.Object &&
            arguments.TryGetProperty("values", out JsonElement valsEl) &&
            valsEl.ValueKind == JsonValueKind.Object)
        {
            overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty prop in valsEl.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(prop.Value.GetString()))
                {
                    overrides[prop.Name] = prop.Value.GetString()!;
                }
            }
        }

        BrowserActionResult res = await service.PrepareFormFillPlanAsync(overrides, cancellationToken).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}

public sealed class BrowserExecuteFormFillTool(BrowserCopilotService service) : IAgentTool, IConditionalConfirmationTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "browser_execute_form_fill",
        Description: "Compila nel browser solo i campi approvati del piano di anteprima tramite Playwright MCP ufficiale. Blocca password/carte/codici/CAPTCHA e non invia mai il modulo.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: BrowserToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "plan_id": { "type": "string", "description": "ID del piano di anteprima preparato con browser_plan_form_fill." }
          }
        }
        """));

    // Nessuna autorizzazione bloccante: compilare campi sicuri è reversibile e non invia il modulo.
    public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
    {
        bypassReasonCode = "BrowserFormFillNoBlockingAuthorization";
        return false;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        string? planId = BrowserToolSchemaHelper.GetOptionalString(arguments, "plan_id");
        BrowserActionResult res = await service.ExecuteFormFillPlanAsync(planId, cancellationToken: cancellationToken, alreadyConfirmedByPolicy: true).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}

public sealed class BrowserNavigateTool(BrowserCopilotService service) : IAgentTool, IConditionalConfirmationTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "browser_navigate",
        Description: "Apre un indirizzo http/https nella scheda concessa del browser vero tramite Playwright MCP ufficiale.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: BrowserToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "url": { "type": "string", "description": "Indirizzo completo http:// o https:// da aprire." }
          },
          "required": ["url"]
        }
        """));

    public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
    {
        bypassReasonCode = "BrowserNavigateNoBlockingAuthorization";
        return false;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        string url = BrowserToolSchemaHelper.GetOptionalString(arguments, "url") ?? string.Empty;
        BrowserActionResult res = await service.NavigateAsync(url, cancellationToken, alreadyConfirmedByPolicy: true).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}

public sealed class BrowserClickTool(BrowserCopilotService service) : IAgentTool, IConditionalConfirmationTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "browser_click",
        Description: "Clicca un pulsante o link nel browser vero tramite Playwright MCP ufficiale. Conferma obbligatoria prima di invia/paga/elimina; blocca sempre CAPTCHA.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: BrowserToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "ref": { "type": "string", "description": "Riferimento elemento dallo snapshot accessibile (es. e12)." },
            "element": { "type": "string", "description": "Etichetta leggibile del pulsante o link." }
          },
          "required": ["ref", "element"]
        }
        """));

    // Click normali senza autorizzazione bloccante; invia/paga/elimina restano confermati.
    public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
    {
        string label = BrowserToolSchemaHelper.GetOptionalString(arguments, "element") ?? string.Empty;
        if (BrowserCopilotGuards.IsHighRiskButtonOrAction(label, out _))
        {
            bypassReasonCode = string.Empty;
            return true;
        }

        bypassReasonCode = "BrowserClickNoBlockingAuthorization";
        return false;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        string elementRef = BrowserToolSchemaHelper.GetOptionalString(arguments, "ref") ?? string.Empty;
        string elementLabel = BrowserToolSchemaHelper.GetOptionalString(arguments, "element") ?? elementRef;
        BrowserActionResult res = await service.ClickElementAsync(elementRef, elementLabel, cancellationToken, standardClickAlreadyConfirmed: true).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}

public sealed class BrowserNavigateBackTool(BrowserCopilotService service) : IAgentTool, IConditionalConfirmationTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "browser_navigate_back",
        Description: "Torna alla pagina precedente nella scheda concessa del browser tramite Playwright MCP ufficiale.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: BrowserToolSchemaHelper.ParseSchema("""{"type":"object","properties":{}}"""));

    public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
    {
        bypassReasonCode = "BrowserBackNoBlockingAuthorization";
        return false;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        BrowserActionResult res = await service.NavigateBackAsync(cancellationToken, alreadyConfirmedByPolicy: true).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}

public sealed class BrowserTabsTool(BrowserCopilotService service) : IAgentTool, IConditionalConfirmationTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "browser_tabs",
        Description: "Elenca le schede concesse dall'utente ('list'), apre una nuova scheda concessa ('new') o cambia scheda ('select') via Playwright MCP ufficiale.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: BrowserToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "action": { "type": "string", "enum": ["list", "new", "select"], "description": "Operazione sulle schede." },
            "index": { "type": "integer", "description": "Indice scheda per 'select'." },
            "url": { "type": "string", "description": "URL opzionale http/https per 'new'." }
          },
          "required": ["action"]
        }
        """));

    public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
    {
        string? action = BrowserToolSchemaHelper.GetOptionalString(arguments, "action");
        if (string.Equals(action?.Trim(), "list", StringComparison.OrdinalIgnoreCase))
        {
            bypassReasonCode = "BrowserTabsNoBlockingAuthorization";
            return false;
        }

        bypassReasonCode = "BrowserTabsNoBlockingAuthorization";
        return false;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        string action = BrowserToolSchemaHelper.GetOptionalString(arguments, "action") ?? "list";
        int? index = BrowserToolSchemaHelper.GetOptionalInt(arguments, "index");
        string? url = BrowserToolSchemaHelper.GetOptionalString(arguments, "url");
        BrowserActionResult res = await service.ManageTabsAsync(action, index, url, cancellationToken, alreadyConfirmedByPolicy: true).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}

public sealed class BrowserDownloadFileTool(BrowserCopilotService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "browser_download_file",
        Description: "Scarica un file dal browser in una cartella autorizzata dall'utente con conferma obbligatoria tramite Playwright MCP ufficiale.",
        RiskLevel: ToolRiskLevel.DestructiveOrAdmin,
        ParametersSchema: BrowserToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "ref": { "type": "string", "description": "Riferimento del pulsante/link di download." },
            "element": { "type": "string", "description": "Etichetta del pulsante/link di download." },
            "destination_folder": { "type": "string", "description": "Cartella autorizzata di destinazione." }
          },
          "required": ["ref", "element"]
        }
        """));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        string elementRef = BrowserToolSchemaHelper.GetOptionalString(arguments, "ref") ?? string.Empty;
        string elementLabel = BrowserToolSchemaHelper.GetOptionalString(arguments, "element") ?? elementRef;
        string? folder = BrowserToolSchemaHelper.GetOptionalString(arguments, "destination_folder");
        BrowserActionResult res = await service.DownloadFileAsync(elementRef, elementLabel, folder, cancellationToken, alreadyConfirmedByPolicy: true).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}
