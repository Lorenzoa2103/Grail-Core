using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Grail.Core.Agent;
using Grail.Core.Policy;
using Grail.Core.Security;

namespace Grail.Core.Web;

/// <summary>
/// Strict public-web URL validator: allows only http/https without embedded credentials,
/// and blocks loopback, private, link-local, and local-network hostnames/IPs (SSRF guard).
/// </summary>
public static class WebUrlValidator
{
    public static bool TryValidatePublicHttpUrl(
        string? rawUrl,
        out Uri? uri,
        out WebOutcome failureOutcome,
        out string? errorMessage)
    {
        uri = null;
        failureOutcome = WebOutcome.BlockedInvalidUrl;
        errorMessage = null;

        string trimmed = (rawUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > WebDefaults.MaxUrlLength || trimmed.Any(char.IsControl))
        {
            errorMessage = "Inserisci un indirizzo web valido.";
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed))
        {
            errorMessage = "Indirizzo web non valido.";
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "Sono consentiti solo indirizzi http:// o https://.";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            errorMessage = "L'indirizzo web non può contenere credenziali (utente/password).";
            return false;
        }

        string host = parsed.IdnHost.Trim().Trim('[', ']').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(host))
        {
            errorMessage = "Host dell'indirizzo web mancante.";
            return false;
        }

        if (IsPrivateOrLocalHost(host))
        {
            failureOutcome = WebOutcome.BlockedPrivateNetwork;
            errorMessage = "Accesso bloccato: gli indirizzi locali o di rete privata non sono consentiti.";
            return false;
        }

        uri = parsed;
        failureOutcome = WebOutcome.Succeeded;
        return true;
    }

    public static bool IsPrivateOrLocalHost(string host)
    {
        if (host is "localhost" or "localhost.localdomain" or "metadata.google.internal" ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(host, out IPAddress? ip))
        {
            return IsPrivateOrLoopbackIp(ip);
        }

        return false;
    }

    public static bool IsPrivateOrLoopbackIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        byte[] bytes = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork && bytes.Length == 4)
        {
            return bytes[0] == 10 ||
                   bytes[0] == 127 ||
                   bytes[0] == 0 ||
                   (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 168) ||
                   (bytes[0] == 169 && bytes[1] == 254) ||
                   (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && bytes.Length == 16)
        {
            return ip.IsIPv6LinkLocal ||
                   ip.IsIPv6SiteLocal ||
                   (bytes[0] & 0xFE) == 0xFC; // fc00::/7 unique local
        }

        return false;
    }
}

/// <summary>
/// Typed web search, bounded page fetch, and default-browser launcher.
/// Never bypasses anti-bot/CAPTCHA challenges, enforces timeout & size caps,
/// treats all external content as untrusted data, checks kill switch, and writes metadata-only audit.
/// </summary>
public sealed partial class WebService(
    HttpClient httpClient,
    KillSwitch killSwitch,
    IBrowserLauncher? browserLauncher = null,
    IAgentAuditSink? auditSink = null,
    SharedKillSwitchState? sharedKillSwitch = null,
    string? searchEndpointTemplate = null)
{
    private const string DefaultSearchTemplate = "https://html.duckduckgo.com/html/?q={0}";

    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly KillSwitch _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
    private readonly IBrowserLauncher? _browserLauncher = browserLauncher;
    private readonly IAgentAuditSink? _auditSink = auditSink;
    private readonly SharedKillSwitchState? _sharedKillSwitch = sharedKillSwitch;
    private readonly string _searchTemplate = string.IsNullOrWhiteSpace(searchEndpointTemplate)
        ? DefaultSearchTemplate
        : searchEndpointTemplate;

    public async Task<WebSearchResult> SearchAsync(string? query, int maxResults = WebDefaults.DefaultMaxResults, CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("web_search", WebOutcome.BlockedKillSwitch, "BlockedKillSwitch");
            return new WebSearchResult(false, WebOutcome.BlockedKillSwitch, string.Empty, "duckduckgo", [], "Operazione bloccata dallo Stop emergenza.");
        }

        string cleanQuery = (query ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanQuery))
        {
            return new WebSearchResult(false, WebOutcome.BlockedInvalidArguments, string.Empty, "duckduckgo", [], "Inserisci un testo da cercare.");
        }

        if (cleanQuery.Length > WebDefaults.MaxQueryLength)
        {
            cleanQuery = cleanQuery[..WebDefaults.MaxQueryLength];
        }

        int limit = Math.Clamp(maxResults, 1, WebDefaults.HardMaxResults);
        string requestUrl = string.Format(_searchTemplate, Uri.EscapeDataString(cleanQuery));

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(WebDefaults.DefaultTimeoutSeconds));

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, requestUrl);
            req.Headers.TryAddWithoutValidation("User-Agent", WebDefaults.UserAgent);
            req.Headers.TryAddWithoutValidation("Accept-Language", "it-IT,it;q=0.9,en;q=0.8");

            using HttpResponseMessage resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            int status = (int)resp.StatusCode;

            (string body, _, _) = await ReadBoundedTextAsync(resp.Content, WebDefaults.MaxResponseBytes, timeoutCts.Token).ConfigureAwait(false);

            if (status is 403 or 429 or 503 && LooksLikeAntiBotChallenge(body))
            {
                Audit("web_search", WebOutcome.BlockedByAntiBot, $"status={status}");
                return new WebSearchResult(false, WebOutcome.BlockedByAntiBot, cleanQuery, "duckduckgo", [],
                    "La ricerca web è stata bloccata da una verifica anti-bot o limite temporaneo. Nessun aggiramento eseguito.");
            }

            if (status == 429)
            {
                Audit("web_search", WebOutcome.BlockedByAntiBot, "status=429");
                return new WebSearchResult(false, WebOutcome.BlockedByAntiBot, cleanQuery, "duckduckgo", [],
                    "Troppe richieste al motore di ricerca (429). Riprova più tardi.");
            }

            if (!resp.IsSuccessStatusCode)
            {
                Audit("web_search", WebOutcome.HttpError, $"status={status}");
                return new WebSearchResult(false, WebOutcome.HttpError, cleanQuery, "duckduckgo", [],
                    $"Il motore di ricerca ha risposto con errore HTTP {status}.");
            }

            if (LooksLikeAntiBotChallenge(body))
            {
                Audit("web_search", WebOutcome.BlockedByAntiBot, "challenge_page");
                return new WebSearchResult(false, WebOutcome.BlockedByAntiBot, cleanQuery, "duckduckgo", [],
                    "Il motore di ricerca ha richiesto una verifica anti-bot/CAPTCHA. Nessun aggiramento eseguito.");
            }

            List<WebSearchItem> items = ParseDuckDuckGoHtml(body, limit);
            Audit("web_search", WebOutcome.Succeeded, $"results={items.Count}");
            return new WebSearchResult(true, WebOutcome.Succeeded, cleanQuery, "duckduckgo", items);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Audit("web_search", WebOutcome.Timeout, "timeout");
            return new WebSearchResult(false, WebOutcome.Timeout, cleanQuery, "duckduckgo", [], "Timeout durante la ricerca web.");
        }
        catch (HttpRequestException ex)
        {
            Audit("web_search", WebOutcome.NetworkError, ex.GetType().Name);
            return new WebSearchResult(false, WebOutcome.NetworkError, cleanQuery, "duckduckgo", [], "Errore di rete durante la ricerca web.");
        }
    }

    public async Task<WebFetchResult> FetchPageAsync(
        string? rawUrl,
        int maxChars = WebDefaults.DefaultFetchMaxChars,
        int timeoutSeconds = WebDefaults.DefaultTimeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("web_fetch", WebOutcome.BlockedKillSwitch, "BlockedKillSwitch");
            return FailFetch(WebOutcome.BlockedKillSwitch, rawUrl ?? string.Empty, "Operazione bloccata dallo Stop emergenza.");
        }

        if (!WebUrlValidator.TryValidatePublicHttpUrl(rawUrl, out Uri? uri, out WebOutcome urlFail, out string? urlErr) || uri is null)
        {
            Audit("web_fetch", urlFail, urlFail.ToString());
            return FailFetch(urlFail, rawUrl ?? string.Empty, urlErr ?? "URL non valido.");
        }

        int charLimit = Math.Clamp(maxChars, 100, WebDefaults.HardFetchMaxChars);
        int timeout = Math.Clamp(timeoutSeconds, 2, WebDefaults.HardTimeoutSeconds);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeout));

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.TryAddWithoutValidation("User-Agent", WebDefaults.UserAgent);
            req.Headers.TryAddWithoutValidation("Accept", "text/html, text/plain, application/json, application/xml;q=0.9");

            using HttpResponseMessage resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            int status = (int)resp.StatusCode;
            string mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;

            if (!string.IsNullOrEmpty(mediaType) && !IsSupportedTextMediaType(mediaType))
            {
                Audit("web_fetch", WebOutcome.BlockedUnsupportedContentType, $"type={mediaType}");
                return new WebFetchResult(false, WebOutcome.BlockedUnsupportedContentType, uri.AbsoluteUri, null, mediaType, status, null, false, 0,
                    $"Tipo di contenuto non supportato per la lettura testuale ({mediaType}).");
            }

            (string rawBody, int bytesRead, bool bytesTruncated) = await ReadBoundedTextAsync(resp.Content, WebDefaults.MaxResponseBytes, timeoutCts.Token).ConfigureAwait(false);

            if ((status is 403 or 429 or 503 || resp.IsSuccessStatusCode) && LooksLikeAntiBotChallenge(rawBody))
            {
                Audit("web_fetch", WebOutcome.BlockedByAntiBot, $"status={status}");
                return new WebFetchResult(false, WebOutcome.BlockedByAntiBot, uri.AbsoluteUri, null, mediaType, status, null, false, bytesRead,
                    "La pagina richiede una verifica anti-bot o CAPTCHA e non può essere letta automaticamente.");
            }

            if (!resp.IsSuccessStatusCode)
            {
                Audit("web_fetch", WebOutcome.HttpError, $"status={status}");
                return new WebFetchResult(false, WebOutcome.HttpError, uri.AbsoluteUri, null, mediaType, status, null, false, bytesRead,
                    $"La pagina ha risposto con errore HTTP {status}.");
            }

            string? title = null;
            string extracted;
            if (mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(mediaType))
            {
                title = ExtractHtmlTitle(rawBody);
                extracted = HtmlToPlainText(rawBody);
            }
            else
            {
                extracted = rawBody.Trim();
            }

            SanitizedToolOutput sanitized = ToolOutputSanitizer.Sanitize(extracted, null, charLimit);
            bool truncated = bytesTruncated || sanitized.WasTruncated;

            Audit("web_fetch", WebOutcome.Succeeded, $"status={status},bytes={bytesRead},truncated={truncated}");
            return new WebFetchResult(true, WebOutcome.Succeeded, uri.AbsoluteUri, title, mediaType, status, sanitized.Text, truncated, bytesRead);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Audit("web_fetch", WebOutcome.Timeout, "timeout");
            return FailFetch(WebOutcome.Timeout, uri.AbsoluteUri, $"Timeout dopo {timeout} secondi durante il caricamento della pagina.");
        }
        catch (HttpRequestException ex)
        {
            Audit("web_fetch", WebOutcome.NetworkError, ex.GetType().Name);
            return FailFetch(WebOutcome.NetworkError, uri.AbsoluteUri, "Errore di rete durante il caricamento della pagina.");
        }
    }

    public BrowserOpenResult OpenInBrowser(string? rawUrl)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("open_url", WebOutcome.BlockedKillSwitch, "BlockedKillSwitch");
            return new BrowserOpenResult(false, WebOutcome.BlockedKillSwitch, string.Empty, "Operazione bloccata dallo Stop emergenza.");
        }

        if (_browserLauncher is null)
        {
            Audit("open_url", WebOutcome.Unavailable, "NoBrowserLauncher");
            return new BrowserOpenResult(false, WebOutcome.Unavailable, string.Empty, "Apertura browser non configurata in questo ambiente.");
        }

        if (!WebUrlValidator.TryValidatePublicHttpUrl(rawUrl, out Uri? uri, out WebOutcome urlFail, out string? urlErr) || uri is null)
        {
            Audit("open_url", urlFail, urlFail.ToString());
            return new BrowserOpenResult(false, urlFail, rawUrl ?? string.Empty, urlErr ?? "URL non valido.");
        }

        try
        {
            _browserLauncher.OpenUrl(uri.AbsoluteUri);
            Audit("open_url", WebOutcome.Succeeded, "Opened");
            return new BrowserOpenResult(true, WebOutcome.Succeeded, uri.AbsoluteUri, "Indirizzo aperto nel browser predefinito.");
        }
        catch (Exception ex)
        {
            Audit("open_url", WebOutcome.Unavailable, ex.GetType().Name);
            return new BrowserOpenResult(false, WebOutcome.Unavailable, uri.AbsoluteUri, $"Impossibile aprire il browser ({ex.GetType().Name}).");
        }
    }

    public static List<WebSearchItem> ParseDuckDuckGoHtml(string html, int maxResults)
    {
        var items = new List<WebSearchItem>();
        if (string.IsNullOrWhiteSpace(html)) return items;

        MatchCollection linkMatches = DdgLinkRegex().Matches(html);
        MatchCollection snippetMatches = DdgSnippetRegex().Matches(html);

        for (int i = 0; i < linkMatches.Count && items.Count < maxResults; i++)
        {
            string rawHref = WebUtility.HtmlDecode(linkMatches[i].Groups["href"].Value).Trim();
            string resolvedUrl = UnwrapDuckDuckGoRedirect(rawHref);
            if (!WebUrlValidator.TryValidatePublicHttpUrl(resolvedUrl, out Uri? validUri, out _, out _) || validUri is null)
            {
                continue;
            }

            string title = NormalizeWhitespace(WebUtility.HtmlDecode(HtmlTagRegex().Replace(linkMatches[i].Groups["title"].Value, " ")));
            if (string.IsNullOrWhiteSpace(title)) continue;

            string snippet = i < snippetMatches.Count
                ? NormalizeWhitespace(WebUtility.HtmlDecode(HtmlTagRegex().Replace(snippetMatches[i].Groups["snippet"].Value, " ")))
                : string.Empty;

            items.Add(new WebSearchItem(title, validUri.AbsoluteUri, snippet));
        }

        return items;
    }

    private static string UnwrapDuckDuckGoRedirect(string href)
    {
        if (href.StartsWith("//", StringComparison.Ordinal))
        {
            href = "https:" + href;
        }

        if (Uri.TryCreate(href, UriKind.Absolute, out Uri? uri) &&
            uri.Host.Contains("duckduckgo.com", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(uri.Query))
        {
            foreach (string pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0 && string.Equals(pair[..eq], "uddg", StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(pair[(eq + 1)..]);
                }
            }
        }

        return href;
    }

    private static bool LooksLikeAntiBotChallenge(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return false;
        string sample = body.Length > 8000 ? body[..8000] : body;
        return sample.Contains("cf-browser-verification", StringComparison.OrdinalIgnoreCase) ||
               sample.Contains("challenges.cloudflare.com", StringComparison.OrdinalIgnoreCase) ||
               sample.Contains("g-recaptcha", StringComparison.OrdinalIgnoreCase) ||
               sample.Contains("h-captcha", StringComparison.OrdinalIgnoreCase) ||
               sample.Contains("cf-turnstile", StringComparison.OrdinalIgnoreCase) ||
               sample.Contains("verify you are human", StringComparison.OrdinalIgnoreCase) ||
               sample.Contains("anomaly.js", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSupportedTextMediaType(string mediaType) =>
        mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
        mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
        mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase) ||
        mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase);

    private static async Task<(string Text, int BytesRead, bool Truncated)> ReadBoundedTextAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken ct)
    {
        await using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] buffer = new byte[Math.Min(maxBytes + 1, 16_384)];
        using var ms = new MemoryStream();
        int total = 0;
        bool truncated = false;

        while (true)
        {
            int toRead = Math.Min(buffer.Length, maxBytes - total + 1);
            if (toRead <= 0)
            {
                truncated = true;
                break;
            }

            int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (read == 0) break;

            if (total + read > maxBytes)
            {
                int keep = maxBytes - total;
                if (keep > 0) ms.Write(buffer, 0, keep);
                total = maxBytes;
                truncated = true;
                break;
            }

            ms.Write(buffer, 0, read);
            total += read;
        }

        string text = Encoding.UTF8.GetString(ms.ToArray());
        return (text, total, truncated);
    }

    private static string? ExtractHtmlTitle(string html)
    {
        Match m = HtmlTitleRegex().Match(html);
        if (!m.Success) return null;
        string title = NormalizeWhitespace(WebUtility.HtmlDecode(HtmlTagRegex().Replace(m.Groups["title"].Value, " ")));
        return string.IsNullOrWhiteSpace(title) ? null : title;
    }

    public static string HtmlToPlainText(string html)
    {
        string noBlocks = HtmlIgnoredBlocksRegex().Replace(html, " ");
        string noTags = HtmlTagRegex().Replace(noBlocks, " ");
        string decoded = WebUtility.HtmlDecode(noTags);
        return NormalizeWhitespace(decoded);
    }

    private static string NormalizeWhitespace(string text) =>
        MultiWhitespaceRegex().Replace(text, " ").Trim();

    private static WebFetchResult FailFetch(WebOutcome outcome, string url, string message) =>
        new(false, outcome, url, null, null, null, null, false, 0, message);

    private bool IsKillSwitchEngaged() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private void Audit(string operation, WebOutcome outcome, string summary) =>
        _auditSink?.RecordAgentAudit("web", operation, outcome.ToString(), 1, 0, summary);

    [GeneratedRegex(@"<a[^>]*class=""[^""]*result__a[^""]*""[^>]*href=""(?<href>[^""]+)""[^>]*>(?<title>.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex DdgLinkRegex();

    [GeneratedRegex(@"<(?:a|div|span)[^>]*class=""[^""]*result__snippet[^""]*""[^>]*>(?<snippet>.*?)</(?:a|div|span)>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex DdgSnippetRegex();

    [GeneratedRegex(@"<title[^>]*>(?<title>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTitleRegex();

    [GeneratedRegex(@"<(script|style|noscript|svg|head)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlIgnoredBlocksRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiWhitespaceRegex();
}

