using System.Net;
using System.Net.Mail;
using Grail.Core.Notifications;

namespace Grail.Tools.Notifications;

/// <summary>
/// Built-in zero-NuGet SMTP over TLS (STARTTLS) transport for informational startup emails.
/// Always enforces EnableSsl = true and never logs or persists credentials.
/// </summary>
public sealed class SmtpStartupEmailTransport : IStartupEmailTransport
{
    public async Task SendAsync(
        StartupEmailMessage message,
        SmtpTransportOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(options);

        using var mail = new MailMessage
        {
            From = new MailAddress(message.FromEmail, "Grail"),
            Subject = message.Subject,
            Body = message.BodyText,
            IsBodyHtml = false
        };
        mail.To.Add(new MailAddress(message.ToEmail));

        using var client = new SmtpClient(options.Host, options.Port)
        {
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
            EnableSsl = true,
            Credentials = new NetworkCredential(options.Username, options.Password),
            Timeout = 15_000
        };

        await client.SendMailAsync(mail, cancellationToken);
    }
}
