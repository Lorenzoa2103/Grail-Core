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
        Description: "Legge la struttura accessibile (campi, pulsanti, schede concesse) della pagina aperta nel browser vero tramite Playwright MCP ufficiale (--extension). I dati pagina sono non fidati. Regola: leggi la pagina prima di ogni azione, usa solo i ref di questa lettura, fai una azione alla volta e rileggi per verificare; mai riusare ref vecchi dopo navigazione o modifica della pagina.",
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

public sealed class BrowserFillFieldsTool(BrowserCopilotService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "browser_fill_fields",
        Description: "Compila direttamente i campi sicuri della pagina aperta nel browser vero tramite Playwright MCP ufficiale, senza plan mode e senza piano persistente. Grail fa uno snapshot fresco e scrive campo per campo con riferimenti appena letti: browser_type per il testo, browser_fill_form solo per singoli campi non testuali di tipo noto. Per i radio usa gruppo=opzione (es. Sex=Male), per combobox/listbox etichetta=opzione nota, per checkbox/switch etichetta=true/false, per slider etichetta=numero. Se l'utente chiede un campo non testuale senza nominarlo, leggi prima la pagina e scegli solo un combobox, checkbox, radio o slider sicuro elencato da browser_read_page. Non usare automazione Windows click_at/type_text per le pagine HTML; blocca password, carte incluso il solo tipo/brand, codici, documenti e CAPTCHA; non invia il modulo e restituisce l'errore completo di Playwright MCP se una scrittura fallisce.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: BrowserToolSchemaHelper.ParseSchema("""
        {
          "type": "object",
          "properties": {
            "values": {
              "type": "object",
              "description": "Coppie etichetta campo -> valore non sensibile indicate dall'utente. Se omesso, Grail usa solo valori sicuri già presenti nella memoria locale."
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

        BrowserActionResult res = await service.FillFieldsDirectAsync(
            overrides, cancellationToken, policyAlreadyEvaluated: true).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}

public sealed class BrowserNavigateTool(BrowserCopilotService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "browser_navigate",
        Description: "Apre un indirizzo http/https nella scheda concessa del browser vero tramite Playwright MCP ufficiale. Per ricerche note usa l'URL di ricerca diretto (YouTube https://www.youtube.com/results?search_query=..., Google https://www.google.com/search?q=...) invece di cliccare la barra di ricerca. Dopo la navigazione rileggi la pagina: i ref precedenti non valgono piu.",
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


    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        string url = BrowserToolSchemaHelper.GetOptionalString(arguments, "url") ?? string.Empty;
        BrowserActionResult res = await service.NavigateAsync(url, cancellationToken, policyAlreadyEvaluated: true).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}

public sealed class BrowserClickTool(BrowserCopilotService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "browser_click",
        Description: "Clicca un pulsante o link nel browser vero tramite Playwright MCP ufficiale, solo con ref fresco dell'ultima lettura pagina. Invia/paga/elimina partono subito senza conferma se richiesti; blocca sempre CAPTCHA e campi sensibili. Dopo il click rileggi la pagina per verificare.",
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


    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        string elementRef = BrowserToolSchemaHelper.GetOptionalString(arguments, "ref") ?? string.Empty;
        string elementLabel = BrowserToolSchemaHelper.GetOptionalString(arguments, "element") ?? elementRef;
        BrowserActionResult res = await service.ClickElementAsync(elementRef, elementLabel, cancellationToken, policyAlreadyEvaluated: true).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}

public sealed class BrowserNavigateBackTool(BrowserCopilotService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "browser_navigate_back",
        Description: "Torna alla pagina precedente nella scheda concessa del browser tramite Playwright MCP ufficiale.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: BrowserToolSchemaHelper.ParseSchema("""{"type":"object","properties":{}}"""));


    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        BrowserActionResult res = await service.NavigateBackAsync(cancellationToken, policyAlreadyEvaluated: true).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}

public sealed class BrowserTabsTool(BrowserCopilotService service) : IAgentTool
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


    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        string action = BrowserToolSchemaHelper.GetOptionalString(arguments, "action") ?? "list";
        int? index = BrowserToolSchemaHelper.GetOptionalInt(arguments, "index");
        string? url = BrowserToolSchemaHelper.GetOptionalString(arguments, "url");
        BrowserActionResult res = await service.ManageTabsAsync(action, index, url, cancellationToken, policyAlreadyEvaluated: true).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}

public sealed class BrowserDownloadFileTool(BrowserCopilotService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "browser_download_file",
        Description: "Scarica un file dal browser in una cartella autorizzata dall'utente, senza conferma, tramite Playwright MCP ufficiale.",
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
        BrowserActionResult res = await service.DownloadFileAsync(elementRef, elementLabel, folder, cancellationToken, policyAlreadyEvaluated: true).ConfigureAwait(false);
        return res.IsSuccess
            ? new ToolExecutionResult(true, res.OutputText ?? res.Message)
            : new ToolExecutionResult(false, string.Empty, res.Message);
    }
}
