using System.Text;
using System.Text.Json;

namespace Grail.Core.Integrations;

/// <summary>
/// Non-sensitive opt-in preferences for future email and calendar integrations.
/// Both toggles default to OFF and NO credentials, tokens, or account addresses are collected or stored.
/// </summary>
public sealed record EmailCalendarSettings(
    bool EmailEnabled = false,
    bool CalendarEnabled = false,
    bool ReadOnlyMode = true,
    int SendDelaySeconds = 30)
{
    public static readonly EmailCalendarSettings Default = new();

    public EmailCalendarSettings Normalize() => new(
        EmailEnabled: EmailEnabled,
        CalendarEnabled: CalendarEnabled,
        ReadOnlyMode: ReadOnlyMode,
        SendDelaySeconds: Math.Clamp(SendDelaySeconds, 0, 120));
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
            "Integrazione email solo predisposta: nessuna credenziale raccolta e nessun account collegato in questa versione."));
}

public sealed class NullCalendarProvider : ICalendarProvider
{
    public string ProviderName => "none";
    public bool IsConfigured => false;

    public Task<IntegrationCallResult<IReadOnlyList<CalendarEventSummary>>> ListUpcomingAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default) =>
        Task.FromResult(new IntegrationCallResult<IReadOnlyList<CalendarEventSummary>>(
            false,
            null,
            "Integrazione calendario solo predisposta: nessuna credenziale raccolta e nessun account collegato in questa versione."));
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

