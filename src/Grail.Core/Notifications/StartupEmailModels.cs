namespace Grail.Core.Notifications;

public enum StartupEmailPasswordSource
{
    None = 0,
    EnvironmentVariable = 1,
    Dpapi = 2
}

public sealed record StartupEmailPasswordResolution(
    string? Password,
    StartupEmailPasswordSource Source)
{
    public bool HasPassword => !string.IsNullOrWhiteSpace(Password);

    public override string ToString() =>
        $"StartupEmailPasswordResolution {{ Source = {Source}, HasPassword = {HasPassword} }}";
}

public sealed record StartupEmailSettings(
    bool Enabled,
    string RecipientEmail,
    string DashboardUrl,
    string SmtpHost,
    int SmtpPort,
    string SmtpUsername,
    string SenderEmail)
{
    public const string DefaultSmtpHost = "smtp.gmail.com";
    public const int DefaultSmtpPort = 587;

    public static StartupEmailSettings Default => new(
        Enabled: false,
        RecipientEmail: string.Empty,
        DashboardUrl: string.Empty,
        SmtpHost: DefaultSmtpHost,
        SmtpPort: DefaultSmtpPort,
        SmtpUsername: string.Empty,
        SenderEmail: string.Empty);
}

public enum StartupEmailOutcome
{
    Sent = 0,
    SkippedDisabled = 1,
    SkippedNotAutoStart = 2,
    SkippedAlreadySentForBoot = 3,
    BlockedKillSwitch = 4,
    BlockedInvalidConfig = 5,
    BlockedMissingPassword = 6,
    BlockedSecurityGuard = 7,
    FailedTransport = 8
}

public sealed record StartupEmailSendResult(
    bool IsSuccess,
    StartupEmailOutcome Outcome,
    string Message);

public sealed record StartupEmailMessage(
    string FromEmail,
    string ToEmail,
    string Subject,
    string BodyText);

public sealed record SmtpTransportOptions(
    string Host,
    int Port,
    string Username,
    string Password)
{
    public override string ToString() =>
        $"SmtpTransportOptions {{ Host = {Host}, Port = {Port}, Username = {Username}, Password = [REDACTED] }}";
}

public interface IStartupEmailTransport
{
    Task SendAsync(
        StartupEmailMessage message,
        SmtpTransportOptions options,
        CancellationToken cancellationToken = default);
}

public sealed record StartupEmailAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string TriggerSource,
    string Outcome,
    string RecipientDomain,
    string DashboardHost,
    string Summary);

public interface IStartupEmailAuditSink
{
    Task RecordStartupEmailAuditAsync(
        string triggerSource,
        string outcome,
        string recipientDomain,
        string dashboardHost,
        string summary,
        CancellationToken cancellationToken = default);
}
