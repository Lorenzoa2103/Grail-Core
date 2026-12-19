using System.Net.Http;
using Grail.Core.Integrations;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace Grail.Tools.Integrations;

/// <summary>
/// Real read-only IMAP provider built on MailKit (jstedfast/MailKit, MIT, 1k+ stars).
/// Credentials are read at call time from the DPAPI secret store; they are never
/// logged, returned to the model, or accepted from chat.
/// </summary>
public sealed class MailKitEmailProvider(
    EmailCalendarConfigStore configStore,
    EmailCalendarSecretStore secretStore) : IEmailProvider
{
    public string ProviderName => "imap-mailkit";
    public bool IsConfigured
    {
        get
        {
            EmailCalendarSettings s = configStore.Load();
            return s.EmailEnabled && secretStore.Load().HasImapPassword &&
                   EmailCalendarGuards.TryValidateImap(s.ImapHost, s.ImapPort, s.ImapUsername, out _);
        }
    }

    public async Task<IntegrationCallResult<IReadOnlyList<EmailMessageSummary>>> ListRecentAsync(
        int limit = 10, CancellationToken cancellationToken = default)
    {
        EmailCalendarSettings s = configStore.Load();
        EmailCalendarSecrets secrets = secretStore.Load();
        string? error = null;
        if (!s.EmailEnabled)
            return new(false, null, "Email spenta: accendi l'interruttore email in Impostazioni → Email e calendario.");
        if (!secrets.HasImapPassword)
            return new(false, null, EmailCalendarDiagnostics.IsGmailHost(s.ImapHost)
                ? "Password app mancante: per Gmail non va la password normale dell'account. Crea una password per le app Google e incollala solo in Grail."
                : "Password app mancante: creala dal provider email e incollala solo in Grail.");
        if (!EmailCalendarGuards.TryValidateImap(s.ImapHost, s.ImapPort, s.ImapUsername, out error))
            return new(false, null, error ?? "Server, porta o indirizzo email da correggere.");
        if (EmailCalendarDiagnostics.IsGmailHost(s.ImapHost) && s.ImapPort != 993)
            return new(false, null, $"Porta IMAP sbagliata per Gmail: hai {s.ImapPort}, serve 993 con server imap.gmail.com.");

        try
        {
            using var client = new ImapClient { Timeout = 20_000 };
            await client.ConnectAsync(s.ImapHost, s.ImapPort, SecureSocketOptions.SslOnConnect, cancellationToken)
                .ConfigureAwait(false);
            await client.AuthenticateAsync(s.ImapUsername,
                    EmailCalendarDiagnostics.NormalizeAppPassword(secrets.ImapPassword, s.ImapHost), cancellationToken)
                .ConfigureAwait(false);
            IMailFolder inbox = client.Inbox;
            await inbox.OpenAsync(FolderAccess.ReadOnly, cancellationToken).ConfigureAwait(false);
            int count = inbox.Count;
            if (count == 0)
            {
                await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
                return new(true, [], "Casella email vuota.");
            }
            int start = Math.Max(0, count - Math.Clamp(limit, 1, 50));
            IList<IMessageSummary> summaries = await inbox.FetchAsync(
                start, count - 1,
                MessageSummaryItems.Envelope | MessageSummaryItems.Flags | MessageSummaryItems.UniqueId,
                cancellationToken).ConfigureAwait(false);
            var items = summaries
                .OrderByDescending(m => m.Date)
                .Select(m => new EmailMessageSummary(
                    Id: m.UniqueId.Id.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
                    SenderDisplay: Truncate(m.Envelope?.From?.ToString() ?? "Mittente sconosciuto", 120),
                    Subject: Truncate(string.IsNullOrWhiteSpace(m.Envelope?.Subject) ? "(senza oggetto)" : m.Envelope.Subject, 200),
                    ReceivedUtc: m.Date.ToUniversalTime(),
                    IsUnread: !(m.Flags?.HasFlag(MessageFlags.Seen) ?? false)))
                .ToArray();
            await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
            return new(true, items, $"Ultime {items.Length} email lette in sola lettura via IMAP.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // Task 66: separate plain-language cause, never the generic exception name.
            return new(false, null, EmailCalendarDiagnostics.ClassifyEmailError(ex, s.ImapHost, s.ImapPort));
        }
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "…";
}

/// <summary>
/// Real read-only calendar provider: downloads the user's private ICS feed over
/// HTTPS and parses it with Ical.NET (ical-org/ical.net, MIT, 1k+ stars),
/// including recurring occurrences. The private URL stays in DPAPI storage.
/// </summary>
public sealed class IcalCalendarProvider(
    EmailCalendarConfigStore configStore,
    EmailCalendarSecretStore secretStore,
    HttpClient httpClient) : ICalendarProvider
{
    public string ProviderName => "ics-icalnet";
    public bool IsConfigured
    {
        get
        {
            EmailCalendarSettings s = configStore.Load();
            return s.CalendarEnabled &&
                   EmailCalendarGuards.TryValidateCalendarIcsUrl(secretStore.Load().CalendarIcsUrl, out _, out _);
        }
    }

    public async Task<IntegrationCallResult<IReadOnlyList<CalendarEventSummary>>> ListUpcomingAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        EmailCalendarSettings s = configStore.Load();
        EmailCalendarSecrets secrets = secretStore.Load();
        string? error = null;
        if (!s.CalendarEnabled)
            return new(false, null, "Calendario spento: accendi l'interruttore calendario in Impostazioni → Email e calendario.");
        if (!secrets.HasCalendarIcsUrl)
            return new(false, null, "Indirizzo segreto iCal mancante: in Google Calendar apri Impostazioni del calendario scelto → " +
                                     "Integra calendario → Indirizzo segreto in formato iCal, copialo e incollalo solo in Grail.");
        if (!EmailCalendarGuards.TryValidateCalendarIcsUrl(secrets.CalendarIcsUrl, out Uri? uri, out error) || uri is null)
            return new(false, null, (error ?? "Indirizzo segreto iCal non valido.") +
                                     " Ricopialo per intero: non è l'indirizzo pubblico e non va condiviso.");

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("Grail/1.0");
            using HttpResponseMessage response = await httpClient.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new(false, null, EmailCalendarDiagnostics.ClassifyCalendarHttpStatus((int)response.StatusCode));
            string ics = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (ics.Length > 5_000_000)
                return new(false, null, "Calendario ICS troppo grande (oltre 5 MB): lettura annullata.");
            if (!ics.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
                return new(false, null, EmailCalendarDiagnostics.ClassifyCalendarError(
                    new InvalidOperationException("not an ical calendar")));
            return new(true, ParseUpcoming(ics, fromUtc, toUtc), "Calendario ICS letto in sola lettura.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new(false, null, EmailCalendarDiagnostics.ClassifyCalendarError(ex));
        }
    }

    public static IReadOnlyList<CalendarEventSummary> ParseUpcoming(string ics, DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        Calendar calendar = Calendar.Load(ics) ?? new Calendar();
        var items = new List<CalendarEventSummary>();
        int scanned = 0;
        foreach (Occurrence occurrence in calendar.GetOccurrences(new CalDateTime(fromUtc.UtcDateTime)))
        {
            if (++scanned > 5000) break;
            if (occurrence.Source is not CalendarEvent ev) continue;
            DateTimeOffset start = new(occurrence.Period.StartTime.AsUtc, TimeSpan.Zero);
            DateTimeOffset end = occurrence.Period.EndTime is null
                ? start.AddHours(1)
                : new DateTimeOffset(occurrence.Period.EndTime.AsUtc, TimeSpan.Zero);
            if (start > toUtc) break;
            if (end < fromUtc) continue;
            items.Add(new CalendarEventSummary(
                Id: string.IsNullOrWhiteSpace(ev.Uid) ? start.ToString("O") : ev.Uid,
                Title: string.IsNullOrWhiteSpace(ev.Summary) ? "(senza titolo)" : ev.Summary.Trim(),
                StartUtc: start,
                EndUtc: end,
                Location: string.IsNullOrWhiteSpace(ev.Location) ? null : ev.Location.Trim()));
        }
        return items.OrderBy(e => e.StartUtc).Take(100).ToArray();
    }
}
