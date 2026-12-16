using System.Globalization;
using System.Net.Mail;
using System.Text.RegularExpressions;
using Grail.Core.Policy;
using Grail.Core.Security;

namespace Grail.Core.Notifications;

/// <summary>
/// Sends an opt-in informational email containing the remote dashboard link
/// exclusively when Grail starts automatically with Windows (PC boot), never on manual app open.
/// Enforces Kill Switch, boot deduplication, HTTPS dashboard URL validation, secret-free outbound body,
/// and metadata-only audit logging.
/// </summary>
public sealed partial class StartupEmailNotificationService
{
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(15);

    private readonly StartupEmailConfigStore _configStore;
    private readonly IStartupEmailTransport _transport;
    private readonly IStartupEmailAuditSink? _auditSink;
    private readonly KillSwitch _killSwitch;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly Func<DateTimeOffset> _utcNowProvider;
    private readonly Func<string> _bootSessionIdProvider;

    public StartupEmailNotificationService(
        StartupEmailConfigStore configStore,
        IStartupEmailTransport transport,
        KillSwitch killSwitch,
        IStartupEmailAuditSink? auditSink = null,
        SharedKillSwitchState? sharedKillSwitch = null,
        Func<DateTimeOffset>? utcNowProvider = null,
        Func<string>? bootSessionIdProvider = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _auditSink = auditSink;
        _sharedKillSwitch = sharedKillSwitch;
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        _bootSessionIdProvider = bootSessionIdProvider ?? ComputeCurrentBootSessionId;
    }

    public Task<StartupEmailSendResult> NotifyOnAppStartupAsync(
        bool isAutoStartWithWindows,
        CancellationToken cancellationToken = default)
    {
        if (!isAutoStartWithWindows)
        {
            return Task.FromResult(new StartupEmailSendResult(
                IsSuccess: false,
                Outcome: StartupEmailOutcome.SkippedNotAutoStart,
                Message: "Email di accensione saltata: avvio manuale dell'app (non avvio automatico con Windows)."));
        }

        StartupEmailSettings settings = _configStore.LoadSettings();
        if (!settings.Enabled)
        {
            return Task.FromResult(new StartupEmailSendResult(
                IsSuccess: false,
                Outcome: StartupEmailOutcome.SkippedDisabled,
                Message: "Email di accensione disattivata (opt-in spento)."));
        }

        string bootId = _bootSessionIdProvider();
        string? lastBootId = _configStore.ReadLastNotifiedBootId();
        if (!string.IsNullOrWhiteSpace(bootId) &&
            string.Equals(bootId, lastBootId, StringComparison.Ordinal))
        {
            return Task.FromResult(new StartupEmailSendResult(
                IsSuccess: false,
                Outcome: StartupEmailOutcome.SkippedAlreadySentForBoot,
                Message: "Email di accensione già inviata per questo avvio del PC."));
        }

        return SendInternalAsync(
            settings,
            triggerSource: "windows_boot_autostart",
            isManualTest: false,
            bootIdToRecord: bootId,
            cancellationToken);
    }

    public Task<StartupEmailSendResult> SendTestEmailAsync(CancellationToken cancellationToken = default)
    {
        StartupEmailSettings settings = _configStore.LoadSettings();
        return SendInternalAsync(
            settings,
            triggerSource: "manual_test",
            isManualTest: true,
            bootIdToRecord: null,
            cancellationToken);
    }

    public static (bool IsValid, string? Error) ValidateSettings(StartupEmailSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!IsValidSingleEmail(settings.RecipientEmail))
        {
            return (false, "Indirizzo email destinatario non valido.");
        }

        if (!TryNormalizeDashboardUrl(settings.DashboardUrl, out _, out string? urlError))
        {
            return (false, urlError);
        }

        if (string.IsNullOrWhiteSpace(settings.SmtpHost) ||
            settings.SmtpHost.Any(c => char.IsWhiteSpace(c) || c is '\r' or '\n'))
        {
            return (false, "Host SMTP non valido (es. smtp.gmail.com).");
        }

        if (settings.SmtpPort is < 1 or > 65535)
        {
            return (false, "Porta SMTP non valida (1-65535, consigliata 587 STARTTLS).");
        }

        if (string.IsNullOrWhiteSpace(settings.SmtpUsername) ||
            settings.SmtpUsername.Any(c => c is '\r' or '\n'))
        {
            return (false, "Username SMTP obbligatorio (es. il tuo indirizzo email).");
        }

        string sender = string.IsNullOrWhiteSpace(settings.SenderEmail)
            ? settings.SmtpUsername
            : settings.SenderEmail;
        if (!IsValidSingleEmail(sender))
        {
            return (false, "Indirizzo mittente non valido.");
        }

        return (true, null);
    }

    public static bool TryNormalizeDashboardUrl(string? raw, out string normalizedUrl, out string? error)
    {
        normalizedUrl = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "Inserisci l'URL HTTPS della dashboard (es. https://grail.pages.dev).";
            return false;
        }

        string trimmed = raw.Trim();
        if (trimmed.Contains('*') || trimmed.Any(c => c is '\r' or '\n'))
        {
            error = "L'URL dashboard non può contenere caratteri non validi o wildcard.";
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            error = "L'URL dashboard non è un indirizzo valido.";
            return false;
        }

        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            error = "L'URL dashboard nell'email deve usare HTTPS (es. https://tuo-progetto.pages.dev).";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            error = "L'URL dashboard non deve contenere credenziali, parametri query o fragment.";
            return false;
        }

        normalizedUrl = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return true;
    }

    private async Task<StartupEmailSendResult> SendInternalAsync(
        StartupEmailSettings settings,
        string triggerSource,
        bool isManualTest,
        string? bootIdToRecord,
        CancellationToken cancellationToken)
    {
        string recipientDomain = ExtractEmailDomain(settings.RecipientEmail);
        string dashboardHost = ExtractHostSafe(settings.DashboardUrl);

        if (_killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false))
        {
            await RecordAuditSafeAsync(
                triggerSource,
                StartupEmailOutcome.BlockedKillSwitch,
                recipientDomain,
                dashboardHost,
                "Blocked by active Kill Switch.",
                cancellationToken);
            return new StartupEmailSendResult(
                false,
                StartupEmailOutcome.BlockedKillSwitch,
                "Invio email bloccato: Kill Switch attivo.");
        }

        var (isValid, validationError) = ValidateSettings(settings);
        if (!isValid)
        {
            await RecordAuditSafeAsync(
                triggerSource,
                StartupEmailOutcome.BlockedInvalidConfig,
                recipientDomain,
                dashboardHost,
                "Blocked due to invalid startup email settings.",
                cancellationToken);
            return new StartupEmailSendResult(
                false,
                StartupEmailOutcome.BlockedInvalidConfig,
                validationError ?? "Configurazione email non valida.");
        }

        TryNormalizeDashboardUrl(settings.DashboardUrl, out string normalizedDashboardUrl, out _);
        dashboardHost = ExtractHostSafe(normalizedDashboardUrl);

        StartupEmailPasswordResolution passwordResolution;
        try
        {
            passwordResolution = _configStore.ResolvePassword();
        }
        catch (InvalidOperationException ex)
        {
            await RecordAuditSafeAsync(
                triggerSource,
                StartupEmailOutcome.BlockedMissingPassword,
                recipientDomain,
                dashboardHost,
                "Failed to unprotect SMTP password from DPAPI.",
                cancellationToken);
            return new StartupEmailSendResult(false, StartupEmailOutcome.BlockedMissingPassword, ex.Message);
        }

        if (!passwordResolution.HasPassword || string.IsNullOrWhiteSpace(passwordResolution.Password))
        {
            await RecordAuditSafeAsync(
                triggerSource,
                StartupEmailOutcome.BlockedMissingPassword,
                recipientDomain,
                dashboardHost,
                "SMTP password missing (configure DPAPI or GRAIL_STARTUP_EMAIL_SMTP_PASSWORD).",
                cancellationToken);
            return new StartupEmailSendResult(
                false,
                StartupEmailOutcome.BlockedMissingPassword,
                $"Password SMTP mancante: salvala in DPAPI oppure imposta {StartupEmailConfigStore.SmtpPasswordEnvVar}.");
        }

        DateTimeOffset nowUtc = _utcNowProvider().ToUniversalTime();
        string senderEmail = string.IsNullOrWhiteSpace(settings.SenderEmail)
            ? settings.SmtpUsername.Trim()
            : settings.SenderEmail.Trim();

        string subject = isManualTest
            ? "Grail — Test notifica email Dashboard"
            : "Grail avviato — Link Dashboard";

        string body = BuildInformationalBody(normalizedDashboardUrl, nowUtc, isManualTest);

        if (ContainsForbiddenSecret(subject, passwordResolution.Password) ||
            ContainsForbiddenSecret(body, passwordResolution.Password))
        {
            await RecordAuditSafeAsync(
                triggerSource,
                StartupEmailOutcome.BlockedSecurityGuard,
                recipientDomain,
                dashboardHost,
                "Outbound email blocked by secret guard.",
                cancellationToken);
            return new StartupEmailSendResult(
                false,
                StartupEmailOutcome.BlockedSecurityGuard,
                "Invio bloccato dalla guardia di sicurezza: il messaggio contiene un pattern non consentito.");
        }

        var message = new StartupEmailMessage(
            FromEmail: senderEmail,
            ToEmail: settings.RecipientEmail.Trim(),
            Subject: subject,
            BodyText: body);

        var transportOptions = new SmtpTransportOptions(
            Host: settings.SmtpHost.Trim(),
            Port: settings.SmtpPort,
            Username: settings.SmtpUsername.Trim(),
            Password: passwordResolution.Password);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _killSwitch.Token);
        timeoutCts.CancelAfter(SendTimeout);

        try
        {
            await _transport.SendAsync(message, transportOptions, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (_killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false))
        {
            await RecordAuditSafeAsync(
                triggerSource,
                StartupEmailOutcome.BlockedKillSwitch,
                recipientDomain,
                dashboardHost,
                "Canceled by Kill Switch during SMTP send.",
                CancellationToken.None);
            return new StartupEmailSendResult(
                false,
                StartupEmailOutcome.BlockedKillSwitch,
                "Invio email interrotto dal Kill Switch.");
        }
        catch (Exception ex)
        {
            string safeError = SecretRedactor.RedactMultiple(ex.Message, passwordResolution.Password);
            if (safeError.Length > 200)
            {
                safeError = safeError[..200];
            }

            await RecordAuditSafeAsync(
                triggerSource,
                StartupEmailOutcome.FailedTransport,
                recipientDomain,
                dashboardHost,
                $"SMTP send failed ({ex.GetType().Name}).",
                CancellationToken.None);
            return new StartupEmailSendResult(
                false,
                StartupEmailOutcome.FailedTransport,
                $"Invio email fallito: {safeError}");
        }

        if (!isManualTest && !string.IsNullOrWhiteSpace(bootIdToRecord))
        {
            _configStore.WriteLastNotifiedBootId(bootIdToRecord);
        }

        await RecordAuditSafeAsync(
            triggerSource,
            StartupEmailOutcome.Sent,
            recipientDomain,
            dashboardHost,
            isManualTest ? "Test email sent." : "Boot informational email sent.",
            CancellationToken.None);

        return new StartupEmailSendResult(
            true,
            StartupEmailOutcome.Sent,
            isManualTest
                ? $"Email di test inviata con successo ({dashboardHost})."
                : $"Email informativa di accensione inviata ({dashboardHost}).");
    }

    private static string BuildInformationalBody(string dashboardUrl, DateTimeOffset nowUtc, bool isManualTest)
    {
        string timestamp = nowUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
        string header = isManualTest
            ? "Questo è un messaggio di test inviato manualmente dalle impostazioni di Grail."
            : "Il tuo PC è stato avviato e Grail è attivo in background.";

        return
            $"{header}\n\n" +
            $"Dashboard remota: {dashboardUrl}\n" +
            $"Orario avvio: {timestamp}\n\n" +
            "Nota di sicurezza: questa email è solo informativa e non contiene chiavi API o passphrase. " +
            "Inserisci la chiave client solo nella dashboard del browser.";
    }

    private static bool ContainsForbiddenSecret(string text, string smtpPassword)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(smtpPassword) &&
            text.Contains(smtpPassword, StringComparison.Ordinal))
        {
            return true;
        }

        return ForbiddenSecretRegex().IsMatch(text);
    }

    private static bool IsValidSingleEmail(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Any(c => c is '\r' or '\n' or ',' or ';'))
        {
            return false;
        }

        try
        {
            var address = new MailAddress(raw.Trim());
            return string.Equals(address.Address, raw.Trim(), StringComparison.OrdinalIgnoreCase) &&
                   address.Host.Contains('.', StringComparison.Ordinal);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string ExtractEmailDomain(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "unknown";
        }

        int at = raw.LastIndexOf('@');
        if (at < 0 || at == raw.Length - 1)
        {
            return "invalid";
        }

        return raw[(at + 1)..].Trim().ToLowerInvariant();
    }

    private static string ExtractHostSafe(string? rawUrl)
    {
        if (Uri.TryCreate(rawUrl?.Trim(), UriKind.Absolute, out Uri? uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            return uri.Host.ToLowerInvariant();
        }

        return "invalid";
    }

    private static string ComputeCurrentBootSessionId()
    {
        // Approximate UTC boot time rounded to the nearest minute (stable across the same OS boot).
        DateTimeOffset bootUtc = DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
        long minuteBucket = bootUtc.ToUnixTimeSeconds() / 60;
        return $"boot-{minuteBucket.ToString(CultureInfo.InvariantCulture)}";
    }

    private async Task RecordAuditSafeAsync(
        string triggerSource,
        StartupEmailOutcome outcome,
        string recipientDomain,
        string dashboardHost,
        string summary,
        CancellationToken cancellationToken)
    {
        if (_auditSink is null)
        {
            return;
        }

        try
        {
            await _auditSink.RecordStartupEmailAuditAsync(
                triggerSource,
                outcome.ToString(),
                recipientDomain,
                dashboardHost,
                summary,
                cancellationToken);
        }
        catch
        {
            // Audit failure must never crash app startup.
        }
    }

    [GeneratedRegex(
        @"(?:AIza[0-9A-Za-z\-_]{20,}|github_pat_[A-Za-z0-9_]{10,}|gh[pousr]_[A-Za-z0-9]{16,}|BEGIN [A-Z ]*PRIVATE KEY|[?&](?:api_key|apikey|token|key)=)",
        RegexOptions.IgnoreCase)]
    private static partial Regex ForbiddenSecretRegex();
}
