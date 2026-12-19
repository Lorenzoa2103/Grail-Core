using System.Security.Cryptography;
using System.Text;
using Grail.Core.Config;

namespace Grail.Core.BrowserCopilot;

/// <summary>
/// Task 67: official Playwright MCP extension pairing token.
/// Verified mechanism (microsoft/playwright-mcp, extension README): the
/// Playwright MCP Bridge extension shows a per-browser-profile
/// PLAYWRIGHT_MCP_EXTENSION_TOKEN in its UI; passing it in the MCP server
/// process environment (with --extension) pairs without the approval dialog.
/// Grail stores it DPAPI-encrypted like its other secrets, reuses it at every
/// connect, and hands it only to the Playwright MCP child process environment:
/// never in URLs, arguments, config JSON, logs, reports or dashboard.
/// </summary>
public sealed class PlaywrightExtensionTokenStore
{
    private readonly IByteProtector _protector;
    private readonly Lock _sync = new();
    public string TokenPath { get; }

    public PlaywrightExtensionTokenStore(IByteProtector protector, string? tokenPath = null)
    {
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        TokenPath = string.IsNullOrWhiteSpace(tokenPath)
            ? Path.Combine(BrowserCopilotDefaults.GetDefaultBaseDirectory(), "playwright_extension_token.dpapi")
            : tokenPath;
    }

    public bool HasToken => Load() is not null;

    public string? Load()
    {
        lock (_sync)
        {
            if (!File.Exists(TokenPath)) return null;
            byte[]? plain = null;
            try
            {
                plain = _protector.Unprotect(File.ReadAllBytes(TokenPath));
                string token = Encoding.UTF8.GetString(plain).Trim();
                return TryNormalize(token, out string normalized, out _) ? normalized : null;
            }
            catch { return null; }
            finally
            {
                if (plain is not null) CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    public void Save(string token)
    {
        if (!TryNormalize(token, out string normalized, out string? error))
            throw new ArgumentException(error, nameof(token));
        lock (_sync)
        {
            string? dir = Path.GetDirectoryName(TokenPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            byte[] plain = Encoding.UTF8.GetBytes(normalized);
            try
            {
                string tmp = TokenPath + ".tmp";
                File.WriteAllBytes(tmp, _protector.Protect(plain));
                File.Move(tmp, TokenPath, overwrite: true);
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            if (File.Exists(TokenPath)) File.Delete(TokenPath);
        }
    }

    public IEnumerable<string?> CollectSecrets()
    {
        yield return Load();
    }

    /// <summary>Accepts the bare token or the whole PLAYWRIGHT_MCP_EXTENSION_TOKEN=... line the extension shows.</summary>
    public static bool TryNormalize(string? raw, out string normalized, out string? error)
    {
        normalized = string.Empty;
        error = null;
        string value = (raw ?? string.Empty).Trim().Trim('"', '\'');
        string prefix = BrowserCopilotDefaults.OfficialExtensionTokenEnvVar + "=";
        if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            value = value[prefix.Length..].Trim().Trim('"', '\'');
        if (value.Length is < 16 or > 512 || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            error = "Token non valido: copia per intero il valore mostrato dall'estensione Playwright MCP Bridge " +
                    "(puoi incollare anche tutta la riga PLAYWRIGHT_MCP_EXTENSION_TOKEN=...), solo dentro Grail, mai in chat.";
            return false;
        }
        normalized = value;
        return true;
    }
}

/// <summary>Task 67: separate plain-language causes instead of generic "extension not found".</summary>
public static class PlaywrightConnectionDiagnostics
{
    public static string Classify(string? rawMessage, bool extensionInstalled, bool hasSavedToken)
    {
        string message = rawMessage ?? string.Empty;

        if (ContainsAny(message, "unauthorized", "invalid token", "token mismatch", "authentication failed", "403"))
            return "Token estensione rifiutato: è sbagliato, di un altro profilo Chrome o l'estensione è stata reinstallata e ne ha generato uno nuovo. " +
                   "Apri l'estensione Playwright MCP Bridge nel profilo Chrome giusto, copia il token attuale e sostituiscilo qui in Grail (una volta sola).";

        if (ContainsAny(message, "extension not found", "extension not installed", "no extension", "not detected"))
            return extensionInstalled
                ? "Estensione rilevata su disco ma non risponde: Chrome potrebbe essere chiuso o aperto con un altro profilo. " +
                  "Apri Chrome col profilo dove hai installato Playwright MCP Bridge, lascia una scheda aperta e riprova Collega al browser."
                : "Estensione Playwright MCP Bridge non installata su Chrome/Edge: installala dal Chrome Web Store col pulsante qui sopra, " +
                  "poi apri la sua icona, copia il token e incollalo in Grail una volta sola.";

        if (ContainsAny(message, "token") && !hasSavedToken)
            return "Token estensione mancante: apri l'icona Playwright MCP Bridge in Chrome, copia il token mostrato e incollalo qui in Grail. " +
                   "Viene salvato cifrato su questo PC e riusato da solo ai prossimi collegamenti.";

        if (ContainsAny(message, "chrome", "browser closed", "target closed", "no browser", "profile"))
            return "Chrome chiuso o profilo sbagliato: apri Chrome (o Edge) col profilo dove è installata l'estensione Playwright MCP Bridge, " +
                   "lascia aperta la scheda da usare e riprova. Il token salvato è legato a quel profilo.";

        if (ContainsAny(message, "timed out", "timeout", "handshake", "closed the connection", "connessione fallita", "failed to start"))
            return "Playwright MCP non si è avviato o non ha risposto: controlla che Node.js e Playwright MCP risultino installati qui sopra, " +
                   "che Chrome sia aperto col profilo giusto e riprova. Se l'estensione chiede approvazione, approva la scheda in Chrome.";

        return "Collegamento browser non riuscito: controlla in ordine Chrome aperto col profilo giusto, estensione Playwright MCP Bridge installata " +
               "e token salvato in Grail (sostituiscilo se hai reinstallato l'estensione), poi riprova Collega al browser.";
    }

    private static bool ContainsAny(string text, params string[] markers) =>
        markers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase));
}
