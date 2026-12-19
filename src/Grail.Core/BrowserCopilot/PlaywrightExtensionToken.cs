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

/// <summary>
/// Task 73: punto esatto di rottura del collegamento Playwright, distinto
/// per causa invece del generico "estensione non risponde".
/// </summary>
public enum PlaywrightConnectionFailureKind
{
    ExtensionNotInstalled,
    ExtensionNotResponding,
    ChromeClosedOrWrongProfile,
    NoTabGranted,
    TokenMissing,
    TokenRejected,
    McpNotStarted,
    ExtensionTimeout,
    Unknown
}

/// <summary>Task 67/73: separate plain-language causes instead of generic "extension not found".</summary>
public static class PlaywrightConnectionDiagnostics
{
    public static PlaywrightConnectionFailureKind ClassifyKind(
        string? rawMessage, bool extensionInstalled, bool hasSavedToken)
    {
        string message = rawMessage ?? string.Empty;

        if (ContainsAny(message, "unauthorized", "invalid token", "token mismatch",
                "authentication failed", "403"))
            return PlaywrightConnectionFailureKind.TokenRejected;

        if (ContainsAny(message, "no tab", "no granted", "select a tab", "tab selection",
                "approve the connection", "connection approval", "waiting for approval",
                "approval required", "no page is available", "no pages available"))
            return PlaywrightConnectionFailureKind.NoTabGranted;

        if (ContainsAny(message, "extension not found", "extension not installed",
                "no extension", "not detected", "extension not connected",
                "extension disconnected", "failed to connect to the extension",
                "could not connect to the extension"))
            return extensionInstalled
                ? PlaywrightConnectionFailureKind.ExtensionNotResponding
                : PlaywrightConnectionFailureKind.ExtensionNotInstalled;

        if (ContainsAny(message, "token") && !hasSavedToken)
            return PlaywrightConnectionFailureKind.TokenMissing;

        if (ContainsAny(message, "browser closed", "target closed", "no browser",
                "profile", "chrome is not running", "browser is not running",
                "last-used profile", "user data directory"))
            return PlaywrightConnectionFailureKind.ChromeClosedOrWrongProfile;

        if (ContainsAny(message, "timed out", "timeout"))
            return PlaywrightConnectionFailureKind.ExtensionTimeout;

        if (ContainsAny(message, "handshake", "closed the connection",
                "connessione fallita", "failed to start", "server closed",
                "process exited", "econnrefused"))
            return PlaywrightConnectionFailureKind.McpNotStarted;

        if (ContainsAny(message, "chrome"))
            return PlaywrightConnectionFailureKind.ChromeClosedOrWrongProfile;

        return PlaywrightConnectionFailureKind.Unknown;
    }

    /// <summary>
    /// True solo per guasti del collegamento estensione/Chrome/token: un
    /// errore di pagina (es. timeout di navigazione) non deve far cadere
    /// una connessione sana ne essere scambiato per "Chrome chiuso".
    /// </summary>
    public static bool IsConnectionFailure(string? rawMessage)
    {
        string message = rawMessage ?? string.Empty;
        if (ContainsAny(message, "extension not found", "extension not installed",
                "extension not connected", "extension disconnected",
                "unauthorized", "invalid token", "token mismatch",
                "browser closed", "target closed", "no browser",
                "no granted", "approve the connection", "waiting for approval",
                "failed to connect to the extension",
                "could not connect to the extension", "server closed",
                "closed the connection"))
            return true;

        // Timeout generico: conta come guasto collegamento solo se parla
        // dell'estensione/connessione, non di una navigazione lenta.
        return ContainsAny(message, "timed out", "timeout") &&
               ContainsAny(message, "extension", "connect", "browser_tabs", "approval");
    }

    public static string Classify(string? rawMessage, bool extensionInstalled, bool hasSavedToken) =>
        ClassifyKind(rawMessage, extensionInstalled, hasSavedToken) switch
        {
            PlaywrightConnectionFailureKind.TokenRejected =>
                "Token estensione rifiutato: è sbagliato, di un altro profilo Chrome o l'estensione è stata reinstallata e ne ha generato uno nuovo. " +
                "Apri l'estensione Playwright MCP Bridge nel profilo Chrome giusto, copia il token attuale e sostituiscilo qui in Grail (una volta sola).",
            PlaywrightConnectionFailureKind.NoTabGranted =>
                "Estensione collegata ma nessuna scheda concessa a Grail: in Chrome approva la connessione Playwright MCP Bridge " +
                "e concedi la scheda da usare (o lascia che Grail apra una scheda vuota), poi riprova il comando. " +
                "Token ed estensione risultano a posto: non reinstallare nulla.",
            PlaywrightConnectionFailureKind.ExtensionNotResponding =>
                "Estensione rilevata su disco ma non risponde al comando di prova: il server Playwright MCP è partito, " +
                "ma l'estensione nel browser non si è collegata. Cause distinte da controllare in ordine: Chrome chiuso, " +
                "Chrome aperto con un altro profilo (senza Playwright MCP Bridge o con token diverso), estensione disattivata. " +
                "Apri Chrome col profilo dove hai installato Playwright MCP Bridge, verifica che l'estensione sia attiva, " +
                "lascia una scheda aperta e riprova: Grail si ricollega da solo senza reinserire il token.",
            PlaywrightConnectionFailureKind.ExtensionNotInstalled =>
                "Estensione Playwright MCP Bridge non installata su Chrome/Edge: installala dal Chrome Web Store col pulsante qui sopra, " +
                "poi apri la sua icona, copia il token e incollalo in Grail una volta sola.",
            PlaywrightConnectionFailureKind.TokenMissing =>
                "Token estensione mancante: apri l'icona Playwright MCP Bridge in Chrome, copia il token mostrato e incollalo qui in Grail. " +
                "Viene salvato cifrato su questo PC e riusato da solo ai prossimi collegamenti.",
            PlaywrightConnectionFailureKind.ChromeClosedOrWrongProfile =>
                "Chrome chiuso o profilo sbagliato: apri Chrome (o Edge) col profilo dove è installata l'estensione Playwright MCP Bridge, " +
                "lascia aperta la scheda da usare e riprova il comando: Grail si ricollega da solo. Il token salvato è legato a quel profilo.",
            PlaywrightConnectionFailureKind.ExtensionTimeout =>
                "Timeout in attesa dell'estensione: non si è avviato il collegamento tra Playwright MCP e l'estensione Chrome " +
                "entro il tempo limite (server MCP partito, estensione non collegata). Controlla Chrome aperto col profilo giusto, " +
                "estensione attiva e nessuna pagina di approvazione in attesa in Chrome, poi riprova il comando: " +
                "Grail riparte con un collegamento nuovo, senza reinserire il token.",
            PlaywrightConnectionFailureKind.McpNotStarted =>
                "Playwright MCP non si è avviato o si è chiuso subito: controlla che Node.js e Playwright MCP risultino installati qui sopra, " +
                "che Chrome sia aperto col profilo giusto e riprova Collega al browser.",
            _ =>
                "Collegamento browser non riuscito nel comando di prova verso l'estensione: controlla in ordine Chrome aperto col profilo giusto, " +
                "estensione Playwright MCP Bridge attiva, scheda concessa e token salvato in Grail " +
                "(sostituiscilo se hai reinstallato l'estensione), poi riprova il comando."
        };

    private static bool ContainsAny(string text, params string[] markers) =>
        markers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase));
}
