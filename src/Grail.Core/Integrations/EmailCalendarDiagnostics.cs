namespace Grail.Core.Integrations;

/// <summary>
/// Task 66: turns raw IMAP/ICS failures into separate, plain-language remedies.
/// The raw provider message is only inspected for known markers and is never
/// echoed back: it can contain account details and helps nobody as-is.
/// Reuses the existing MailKit (jstedfast/MailKit, MIT) and Ical.NET
/// (ical-org/ical.net, MIT) providers; this is only error wording on top.
/// </summary>
public static class EmailCalendarDiagnostics
{
    public const string GoogleAppPasswordsUrl = "https://myaccount.google.com/apppasswords";
    public const string GoogleCalendarSettingsUrl = "https://calendar.google.com/calendar/u/0/r/settings";

    public static bool IsGmailHost(string? host) =>
        string.Equals((host ?? string.Empty).Trim(), "imap.gmail.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>Google shows app passwords in groups of four; spaces are display only.</summary>
    public static string NormalizeAppPassword(string? password, string? host) =>
        IsGmailHost(host)
            ? (password ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).Trim()
            : (password ?? string.Empty).Trim();

    public static string ClassifyEmailError(Exception? exception, string? host, int port)
    {
        string type = exception?.GetType().Name ?? string.Empty;
        string message = exception?.Message ?? string.Empty;
        bool gmail = IsGmailHost(host);

        if (ContainsAny(message, "application-specific password", "app password", "app-password"))
            return "Gmail rifiuta la password normale dell'account: serve una password app Google. " +
                   "Attiva la verifica in due passaggi, crea una password per le app (pulsante qui sopra) e incollala nel campo Password app di Grail, mai in chat.";

        if (ContainsAny(message, "imap access is disabled", "imap is disabled", "imap not enabled", "not enabled for imap"))
            return "IMAP non è abilitato per questa casella. In Gmail apri Impostazioni → Vedi tutte le impostazioni → " +
                   "Inoltro e POP/IMAP, attiva IMAP, salva e riprova Prova email.";

        if (ContainsAny(message, "please log in via your web browser", "web login required", "login via your web browser", "captcha"))
            return "Google chiede una verifica nel browser prima di accettare l'accesso IMAP. Apri Gmail nel browser, " +
                   "completa l'accesso/verifica di sicurezza, poi riprova. Se continua, crea una nuova password app e sostituiscila in Grail.";

        if (ContainsAny(message, "2-step", "two-step", "two step", "verification required", "second factor"))
            return "Manca la verifica in due passaggi o la password app non è attiva: attivala nell'account Google, " +
                   "crea una password per le app e incollala in Grail al posto di quella salvata.";

        if (type.Contains("Authentication", StringComparison.OrdinalIgnoreCase) ||
            ContainsAny(message, "authenticationfailed", "invalid credentials", "invalid username or password",
                "login failed", "authentication failed", "bad credentials"))
            return gmail
                ? "Gmail ha rifiutato accesso: password app mancante, sbagliata o revocata (la password normale dell'account non va bene). " +
                  "Controlla che l'indirizzo sia quello giusto, crea una nuova password app Google e sostituiscila in Grail; non serve reinserire server e porta se sono imap.gmail.com e 993."
                : "Il server email ha rifiutato accesso: utente o password app sbagliati/revocati. " +
                  "Controlla l'indirizzo email e crea una nuova password app dal provider, poi sostituiscila in Grail.";

        if (type.Contains("Ssl", StringComparison.OrdinalIgnoreCase) ||
            type.Contains("Tls", StringComparison.OrdinalIgnoreCase) ||
            type.Contains("Certificate", StringComparison.OrdinalIgnoreCase) ||
            ContainsAny(message, "ssl", "tls", "certificate"))
            return $"Connessione sicura IMAP fallita verso {SafeHost(host)}:{port}: di solito è la porta sbagliata. " +
                   (gmail ? "Per Gmail usa server imap.gmail.com e porta 993." : "Controlla server e porta IMAP del provider (di solito 993 con SSL).");

        if (type.Contains("Socket", StringComparison.OrdinalIgnoreCase) ||
            type.Contains("Timeout", StringComparison.OrdinalIgnoreCase) ||
            ContainsAny(message, "no such host", "name or service not known", "connection refused",
                "timed out", "network is unreachable", "host not found"))
            return $"Server email non raggiungibile ({SafeHost(host)}:{port}): controlla connessione internet, " +
                   "nome server e porta" + (gmail ? " (Gmail: imap.gmail.com, porta 993)" : string.Empty) +
                   ", e che antivirus/firewall non blocchino Grail. La password app non è ancora stata verificata.";

        if (type.Contains("ImapCommand", StringComparison.OrdinalIgnoreCase) ||
            type.Contains("ImapProtocol", StringComparison.OrdinalIgnoreCase) ||
            ContainsAny(message, "command failed", "protocol"))
            return "Il server email ha risposto ma ha rifiutato il comando IMAP: spesso IMAP è disabilitato nella casella " +
                   "o l'account richiede una password app. Abilita IMAP nelle impostazioni della casella e riprova con una password app nuova.";

        return "Lettura email non riuscita per un errore non riconosciuto del provider. Controlla in ordine: " +
               "server e porta, indirizzo email, password app salvata (sostituiscila se è vecchia) e IMAP abilitato nella casella, poi riprova Prova email.";
    }

    public static string ClassifyCalendarHttpStatus(int statusCode) => statusCode switch
    {
        401 or 403 => "Calendario non letto: il server rifiuta l'indirizzo ICS (401/403). Probabilmente non è l'indirizzo segreto " +
                       "o è stato rigenerato: in Google Calendar copia di nuovo l'indirizzo segreto in formato iCal e sostituiscilo in Grail, senza condividerlo.",
        404 or 410 => "Calendario non trovato (404): l'indirizzo ICS è incompleto, scaduto o del calendario sbagliato. " +
                      "Ricopia per intero l'indirizzo segreto in formato iCal dalle impostazioni del calendario scelto.",
        >= 500 => $"Il server del calendario ha un problema temporaneo ({statusCode}): riprova tra qualche minuto; " +
                  "l'indirizzo salvato in Grail non va cambiato per questo errore.",
        _ => $"Calendario ICS non scaricato: il server ha risposto {statusCode}. Ricontrolla di aver incollato l'indirizzo segreto iCal completo, poi riprova Prova calendario."
    };

    public static string ClassifyCalendarError(Exception? exception)
    {
        string type = exception?.GetType().Name ?? string.Empty;
        string message = exception?.Message ?? string.Empty;

        if (type.Contains("HttpRequest", StringComparison.OrdinalIgnoreCase) ||
            type.Contains("Socket", StringComparison.OrdinalIgnoreCase) ||
            type.Contains("Timeout", StringComparison.OrdinalIgnoreCase) ||
            ContainsAny(message, "no such host", "connection refused", "timed out", "network"))
            return "Calendario non raggiungibile: controlla la connessione internet e riprova. " +
                   "Se la rete va, ricopia l'indirizzo segreto iCal: potrebbe essere incompleto.";

        if (ContainsAny(message, "ical", "calendar", "parse", "invalid"))
            return "L'indirizzo risponde ma non contiene un calendario iCal valido: probabilmente hai incollato l'indirizzo pubblico " +
                   "o la pagina web del calendario. Serve l'indirizzo segreto in formato iCal (finisce di solito con basic.ics).";

        return "Lettura calendario non riuscita: ricontrolla l'indirizzo segreto iCal salvato (sostituiscilo se è vecchio) e riprova Prova calendario.";
    }

    private static string SafeHost(string? host)
    {
        string h = (host ?? string.Empty).Trim();
        return h.Length is >= 3 and <= 253 && !h.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))
            ? h
            : "server IMAP";
    }

    private static bool ContainsAny(string text, params string[] markers) =>
        markers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase));
}
