using System.Net;
using System.Text;
using System.Text.Json;
using Grail.Core.Config;

namespace Grail.Core.Integrations;

/// <summary>
/// Non-sensitive opt-in preferences for real email (IMAP, read-only) and calendar (private ICS feed).
/// Passwords/app-passwords and private ICS URLs are secrets and live only in
/// <see cref="EmailCalendarSecretStore"/> (DPAPI on Windows), never in this JSON file or in chat.
/// </summary>
public sealed record EmailCalendarSettings(
    bool EmailEnabled = false,
    bool CalendarEnabled = false,
    bool ReadOnlyMode = true,
    int SendDelaySeconds = 30,
    string ImapHost = "",
    int ImapPort = 993,
    string ImapUsername = "")
{
    public static readonly EmailCalendarSettings Default = new();

    public EmailCalendarSettings Normalize() => new(
        EmailEnabled: EmailEnabled,
        CalendarEnabled: CalendarEnabled,
        ReadOnlyMode: true,
        SendDelaySeconds: Math.Clamp(SendDelaySeconds, 0, 120),
        ImapHost: (ImapHost ?? string.Empty).Trim().ToLowerInvariant(),
        ImapPort: Math.Clamp(ImapPort, 1, 65535),
        ImapUsername: (ImapUsername ?? string.Empty).Trim());
}

public sealed record EmailCalendarSecrets(string? ImapPassword = null, string? CalendarIcsUrl = null)
{
    public bool HasImapPassword => !string.IsNullOrWhiteSpace(ImapPassword);
    public bool HasCalendarIcsUrl => !string.IsNullOrWhiteSpace(CalendarIcsUrl);
}

public sealed record EmailCalendarStatus(
    bool EmailEnabled,
    bool EmailConfigured,
    string EmailMessage,
    bool CalendarEnabled,
    bool CalendarConfigured,
    string CalendarMessage,
    // Task 66: presence only, never the secret value itself.
    bool HasSavedImapPassword = false,
    bool HasSavedCalendarIcsUrl = false);

public static class EmailCalendarGuards
{
    public static bool TryValidateImap(string? host, int port, string? username, out string? error)
    {
        error = null;
        string h = (host ?? string.Empty).Trim();
        string u = (username ?? string.Empty).Trim();
        if (h.Length is < 3 or > 253 || h.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
            h.Contains("://", StringComparison.Ordinal) || h.Contains('/') || h.Contains('@'))
        { error = "Server IMAP non valido: inserisci solo il nome host, per esempio imap.gmail.com."; return false; }
        if (port is < 1 or > 65535) { error = "Porta IMAP non valida."; return false; }
        if (u.Length is < 3 or > 320 || u.Any(char.IsControl))
        { error = "Nome utente email non valido."; return false; }
        return true;
    }

    public static bool TryValidateCalendarIcsUrl(string? rawUrl, out Uri? uri, out string? error)
    {
        uri = null; error = null;
        string raw = (rawUrl ?? string.Empty).Trim();
        // Google private addresses use webcal:// in some UIs; the same feed works over HTTPS.
        if (raw.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
            raw = "https://" + raw["webcal://".Length..];
        if (raw.Length is < 12 or > 2048 || raw.Any(char.IsControl) ||
            !Uri.TryCreate(raw, UriKind.Absolute, out Uri? parsed))
        { error = "URL calendario ICS non valido."; return false; }
        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        { error = "Per il calendario è consentito solo un indirizzo privato HTTPS (o webcal)."; return false; }
        if (!string.IsNullOrEmpty(parsed.UserInfo))
        { error = "L'URL calendario non può contenere utente e password."; return false; }
        string host = parsed.IdnHost.Trim('[', ']').ToLowerInvariant();
        if (host is "localhost" || host.EndsWith(".local", StringComparison.Ordinal) ||
            host.EndsWith(".internal", StringComparison.Ordinal) ||
            (IPAddress.TryParse(host, out IPAddress? ip) && !IsPublicIp(ip)))
        { error = "Per sicurezza il calendario deve stare su un server pubblico HTTPS, non sulla rete locale."; return false; }
        uri = parsed; return true;
    }

    private static bool IsPublicIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return false;
        byte[] b = ip.GetAddressBytes();
        if (b.Length == 4)
            return !(b[0] == 10 || b[0] == 127 || b[0] == 0 ||
                     (b[0] == 172 && b[1] is >= 16 and <= 31) ||
                     (b[0] == 192 && b[1] == 168) ||
                     (b[0] == 169 && b[1] == 254) || b[0] >= 224);
        return !ip.IsIPv6LinkLocal && !ip.IsIPv6SiteLocal && !ip.IsIPv6Multicast;
    }
}

/// <summary>DPAPI-encrypted store for the IMAP app-password and the private calendar ICS URL.</summary>
public sealed class EmailCalendarSecretStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private readonly IByteProtector _protector;
    private readonly Lock _sync = new();
    public string SecretsPath { get; }

    public EmailCalendarSecretStore(IByteProtector protector, string? secretsPath = null)
    {
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        SecretsPath = string.IsNullOrWhiteSpace(secretsPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail", "email_calendar_secrets.dpapi")
            : secretsPath;
    }

    public EmailCalendarSecrets Load()
    {
        lock (_sync)
        {
            if (!File.Exists(SecretsPath)) return new EmailCalendarSecrets();
            try
            {
                byte[] plain = _protector.Unprotect(File.ReadAllBytes(SecretsPath));
                try { return JsonSerializer.Deserialize<EmailCalendarSecrets>(plain, JsonOptions) ?? new EmailCalendarSecrets(); }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain); }
            }
            catch { return new EmailCalendarSecrets(); }
        }
    }

    public void Save(EmailCalendarSecrets secrets)
    {
        lock (_sync)
        {
            string? dir = Path.GetDirectoryName(SecretsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(secrets ?? new EmailCalendarSecrets(), JsonOptions);
            try
            {
                string tmp = SecretsPath + ".tmp";
                File.WriteAllBytes(tmp, _protector.Protect(plain));
                File.Move(tmp, SecretsPath, overwrite: true);
            }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain); }
        }
    }

    public void Clear() { lock (_sync) { if (File.Exists(SecretsPath)) File.Delete(SecretsPath); } }

    public IEnumerable<string?> CollectSecrets()
    {
        EmailCalendarSecrets s = Load();
        yield return s.ImapPassword;
        yield return s.CalendarIcsUrl;
    }
}

public sealed record EmailMessageSummary(
    string Id,
    string SenderDisplay,
    string Subject,
    DateTimeOffset ReceivedUtc,
    bool IsUnread);

public sealed record CalendarEventSummary(
    string Id,
    string Title,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    string? Location);

public sealed record IntegrationCallResult<T>(
    bool IsAvailable,
    T? Data,
    string Message);

public interface IEmailProvider
{
    string ProviderName { get; }
    bool IsConfigured { get; }
    Task<IntegrationCallResult<IReadOnlyList<EmailMessageSummary>>> ListRecentAsync(int limit = 10, CancellationToken cancellationToken = default);
}

public interface ICalendarProvider
{
    string ProviderName { get; }
    bool IsConfigured { get; }
    Task<IntegrationCallResult<IReadOnlyList<CalendarEventSummary>>> ListUpcomingAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default);
}

public sealed class NullEmailProvider : IEmailProvider
{
    public string ProviderName => "none";
    public bool IsConfigured => false;

    public Task<IntegrationCallResult<IReadOnlyList<EmailMessageSummary>>> ListRecentAsync(int limit = 10, CancellationToken cancellationToken = default) =>
        Task.FromResult(new IntegrationCallResult<IReadOnlyList<EmailMessageSummary>>(
            false,
            null,
            "Email non configurata: attiva IMAP in Impostazioni → Email e calendario e inserisci server, utente e password app."));
}

public sealed class NullCalendarProvider : ICalendarProvider
{
    public string ProviderName => "none";
    public bool IsConfigured => false;

    public Task<IntegrationCallResult<IReadOnlyList<CalendarEventSummary>>> ListUpcomingAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult(new IntegrationCallResult<IReadOnlyList<CalendarEventSummary>>(
            false,
            null,
            "Calendario non configurato: attiva il calendario in Impostazioni → Email e calendario e incolla l'indirizzo privato ICS."));
}

/// <summary>
/// Atomic JSON store for <see cref="EmailCalendarSettings"/> under %LOCALAPPDATA%\Grail\integrations_config.json.
/// </summary>
public sealed class EmailCalendarConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly Lock _sync = new();

    public string ConfigPath { get; }

    public EmailCalendarConfigStore(string? configPath = null)
    {
        ConfigPath = string.IsNullOrWhiteSpace(configPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail", "integrations_config.json")
            : configPath;
    }

    public EmailCalendarSettings Load()
    {
        lock (_sync)
        {
            if (!File.Exists(ConfigPath))
            {
                return EmailCalendarSettings.Default;
            }

            try
            {
                string json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                EmailCalendarSettings? parsed = JsonSerializer.Deserialize<EmailCalendarSettings>(json, JsonOptions);
                return (parsed ?? EmailCalendarSettings.Default).Normalize();
            }
            catch
            {
                return EmailCalendarSettings.Default;
            }
        }
    }

    public EmailCalendarSettings Save(EmailCalendarSettings settings)
    {
        EmailCalendarSettings normalized = (settings ?? EmailCalendarSettings.Default).Normalize();
        lock (_sync)
        {
            string? dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(normalized, JsonOptions), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmp, ConfigPath, overwrite: true);
            return normalized;
        }
    }
}

