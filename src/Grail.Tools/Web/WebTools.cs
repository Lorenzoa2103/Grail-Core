using System.Text.Json;
using Grail.Core.Tools;
using Grail.Core.Web;
using Grail.Tools.System;

namespace Grail.Tools.Web;

public sealed class WebSearchTool(WebService service) : IAgentTool
{
    private readonly WebService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "web_search",
        Description: "Esegue una ricerca web leggera e restituisce titoli, fonti (URL) e brevi estratti. Nessun aggiramento anti-bot; i risultati sono dati esterni non fidati.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "query": { "type": "string", "description": "Testo da cercare sul web (max 200 caratteri)." },
                "max_results": { "type": "integer", "description": "Numero massimo di risultati (1-10, default 5)." }
              },
              "required": ["query"]
            }
            """));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "query", WebDefaults.MaxQueryLength, out string query, out string? err) ||
            !ToolArgumentParser.TryGetClampedInt(arguments, "max_results", WebDefaults.DefaultMaxResults, 1, WebDefaults.HardMaxResults, out int maxResults, out err))
        {
            return new ToolExecutionResult(false, string.Empty, err);
        }

        WebSearchResult result = await _service.SearchAsync(query, maxResults, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return new ToolExecutionResult(false, string.Empty, result.ErrorMessage);
        }

        string json = JsonSerializer.Serialize(new
        {
            untrusted_data_notice = WebDefaults.UntrustedWebNotice,
            query = result.Query,
            provider = result.Provider,
            count = result.Results.Count,
            results = result.Results.Select(r => new { title = r.Title, url = r.Url, snippet = r.Snippet })
        });

        return new ToolExecutionResult(true, json);
    }
}

public sealed class WebFetchTool(WebService service) : IAgentTool
{
    private readonly WebService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "web_fetch",
        Description: "Scarica e legge il testo di una pagina web pubblica (solo http/https, con limiti di dimensione e timeout, senza reti private o aggiramento anti-bot).",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "url": { "type": "string", "description": "Indirizzo web pubblico da leggere (http o https)." },
                "max_chars": { "type": "integer", "description": "Numero massimo di caratteri da estrarre (default 12000, max 48000)." },
                "timeout_seconds": { "type": "integer", "description": "Timeout in secondi (2-30, default 15)." }
              },
              "required": ["url"]
            }
            """));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "url", WebDefaults.MaxUrlLength, out string url, out string? err) ||
            !ToolArgumentParser.TryGetClampedInt(arguments, "max_chars", WebDefaults.DefaultFetchMaxChars, 100, WebDefaults.HardFetchMaxChars, out int maxChars, out err) ||
            !ToolArgumentParser.TryGetClampedInt(arguments, "timeout_seconds", WebDefaults.DefaultTimeoutSeconds, 2, WebDefaults.HardTimeoutSeconds, out int timeout, out err))
        {
            return new ToolExecutionResult(false, string.Empty, err);
        }

        WebFetchResult result = await _service.FetchPageAsync(url, maxChars, timeout, cancellationToken).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return new ToolExecutionResult(false, string.Empty, result.ErrorMessage);
        }

        string json = JsonSerializer.Serialize(new
        {
            untrusted_data_notice = WebDefaults.UntrustedWebNotice,
            url = result.Url,
            title = result.Title,
            content_type = result.ContentType,
            status_code = result.StatusCode,
            bytes_read = result.BytesRead,
            truncated = result.WasTruncated,
            content = result.Content
        });

        return new ToolExecutionResult(true, json);
    }
}

public sealed class OpenUrlTool(WebService service) : IAgentTool
{
    private readonly WebService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "open_url",
        Description: "Apre un indirizzo web pubblico (http/https) nel browser predefinito di Windows. Parte subito, senza conferma.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "url": { "type": "string", "description": "Indirizzo web pubblico da aprire nel browser." }
              },
              "required": ["url"]
            }
            """));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "url", WebDefaults.MaxUrlLength, out string url, out string? err))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, err));
        }

        BrowserOpenResult result = _service.OpenInBrowser(url);
        string json = JsonSerializer.Serialize(new
        {
            ok = result.IsSuccess,
            url = result.Url,
            message = result.Message
        });

        return Task.FromResult(new ToolExecutionResult(result.IsSuccess, json, result.IsSuccess ? null : result.Message));
    }
}

