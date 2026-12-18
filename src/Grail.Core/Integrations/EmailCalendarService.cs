namespace Grail.Core.Integrations;

/// <summary>
/// Real, read-only email/calendar access. Providers are injected by the app
/// (MailKit IMAP + Ical.NET ICS in Grail.Tools); this service only applies
/// opt-in, kill-switch and honest not-configured states. It never sends mail
/// and never writes calendar events.
/// </summary>
public sealed class EmailCalendarService
{
    private readonly EmailCalendarConfigStore _configStore;
    private readonly EmailCalendarSecretStore _secretStore;
    private readonly IEmailProvider _emailProvider;
    private readonly ICalendarProvider _calendarProvider;
    private readonly Func<bool>? _killSwitchActive;

    public EmailCalendarService(
        EmailCalendarConfigStore configStore,
        EmailCalendarSecretStore secretStore,
        IEmailProvider emailProvider,
        ICalendarProvider calendarProvider,
        Func<bool>? killSwitchActive = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _secretStore = secretStore ?? throw new ArgumentNullException(nameof(secretStore));
        _emailProvider = emailProvider ?? throw new ArgumentNullException(nameof(emailProvider));
        _calendarProvider = calendarProvider ?? throw new ArgumentNullException(nameof(calendarProvider));
        _killSwitchActive = killSwitchActive;
    }

    public EmailCalendarSettings Settings => _configStore.Load();
    public EmailCalendarSecrets Secrets => _secretStore.Load();
    public ICalendarProvider CalendarProvider => _calendarProvider;

    public EmailCalendarStatus GetStatus()
    {
        EmailCalendarSettings s = Settings;
        EmailCalendarSecrets secrets = Secrets;
        bool emailConfigured = s.EmailEnabled &&
            EmailCalendarGuards.TryValidateImap(s.ImapHost, s.ImapPort, s.ImapUsername, out _) &&
            secrets.HasImapPassword;
        bool calendarConfigured = s.CalendarEnabled && secrets.HasCalendarIcsUrl &&
            EmailCalendarGuards.TryValidateCalendarIcsUrl(secrets.CalendarIcsUrl, out _, out _);
        return new EmailCalendarStatus(
            s.EmailEnabled, emailConfigured,
            !s.EmailEnabled ? "Email spenta."
                : emailConfigured ? $"Email IMAP configurata in sola lettura ({s.ImapHost})."
                : "Email accesa ma incompleta: servono server IMAP, utente e password app salvata in Grail.",
            s.CalendarEnabled, calendarConfigured,
            !s.CalendarEnabled ? "Calendario spento."
                : calendarConfigured ? "Calendario ICS privato configurato in sola lettura."
                : "Calendario acceso ma incompleto: incolla l'indirizzo privato ICS in Grail.");
    }

    public void SaveSettings(EmailCalendarSettings settings) => _configStore.Save(settings.Normalize());
    public void SaveSecrets(EmailCalendarSecrets secrets) => _secretStore.Save(secrets);
    public void ClearSecrets() => _secretStore.Clear();
    public IEnumerable<string?> CollectSecrets() => _secretStore.CollectSecrets();

    public async Task<IntegrationCallResult<IReadOnlyList<EmailMessageSummary>>> ListRecentEmailAsync(
        int limit = 10, CancellationToken cancellationToken = default)
    {
        if (_killSwitchActive?.Invoke() == true)
            return new(false, null, "Stop emergenza attivo: email non letta.");
        EmailCalendarStatus status = GetStatus();
        if (!status.EmailConfigured)
            return new(false, null, status.EmailMessage);
        return await _emailProvider.ListRecentAsync(Math.Clamp(limit, 1, 50), cancellationToken).ConfigureAwait(false);
    }

    public async Task<IntegrationCallResult<IReadOnlyList<CalendarEventSummary>>> ListUpcomingCalendarAsync(
        DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default)
    {
        if (_killSwitchActive?.Invoke() == true)
            return new(false, null, "Stop emergenza attivo: calendario non letto.");
        EmailCalendarStatus status = GetStatus();
        if (!status.CalendarConfigured)
            return new(false, null, status.CalendarMessage);
        return await _calendarProvider.ListUpcomingAsync(fromUtc, toUtc, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Text sections for the morning briefing; honest lines when not configured.</summary>
    public async Task<IReadOnlyList<string>> BuildBriefingSectionsAsync(CancellationToken cancellationToken = default)
    {
        var sections = new List<string>();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var calendar = await ListUpcomingCalendarAsync(now, now.AddDays(2), cancellationToken).ConfigureAwait(false);
        if (calendar.IsAvailable && calendar.Data is { Count: > 0 })
        {
            sections.Add("Calendario: " + string.Join("; ", calendar.Data.Take(5).Select(e =>
                $"{e.StartUtc.ToLocalTime():dd/MM HH:mm} {e.Title}")));
        }
        else
        {
            sections.Add("Calendario: " + calendar.Message);
        }

        var email = await ListRecentEmailAsync(10, cancellationToken).ConfigureAwait(false);
        if (email.IsAvailable && email.Data is not null)
        {
            int unread = email.Data.Count(m => m.IsUnread);
            sections.Add(unread > 0
                ? $"Email: {unread} non lette tra le ultime {email.Data.Count}. Ultima: {email.Data[0].Subject} ({email.Data[0].SenderDisplay})."
                : $"Email: nessuna non letta tra le ultime {email.Data.Count}.");
        }
        else
        {
            sections.Add("Email: " + email.Message);
        }
        return sections;
    }
}
