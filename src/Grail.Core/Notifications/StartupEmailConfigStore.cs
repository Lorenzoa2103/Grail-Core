using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grail.Core.Config;

namespace Grail.Core.Notifications;

/// <summary>
/// Persists non-sensitive startup email settings in JSON outside the repository
/// and protects the SMTP password / App Password via DPAPI CurrentUser
/// (or resolves it from GRAIL_STARTUP_EMAIL_SMTP_PASSWORD).
/// </summary>
public sealed class StartupEmailConfigStore
{
    public const string SmtpPasswordEnvVar = "GRAIL_STARTUP_EMAIL_SMTP_PASSWORD";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly IByteProtector _protector;
    private readonly Func<string, string?> _getEnvironmentVariable;

    public string ConfigDirectory { get; }
    public string SettingsFilePath { get; }
    public string PasswordDpapiFilePath { get; }
    public string LastBootStateFilePath { get; }

    public StartupEmailConfigStore(
        IByteProtector protector,
        string? configDirectory = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        ConfigDirectory = string.IsNullOrWhiteSpace(configDirectory)
            ? GetDefaultConfigDirectory()
            : configDirectory;
        SettingsFilePath = Path.Combine(ConfigDirectory, "startup_email_config.json");
        PasswordDpapiFilePath = Path.Combine(ConfigDirectory, "startup_email_password.dpapi");
        LastBootStateFilePath = Path.Combine(ConfigDirectory, "startup_email_last_boot.txt");
    }

    public static string GetDefaultConfigDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Grail");
    }

    public StartupEmailSettings LoadSettings()
    {
        if (!File.Exists(SettingsFilePath))
        {
            return StartupEmailSettings.Default;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(SettingsFilePath);
            StartupEmailSettings? loaded = JsonSerializer.Deserialize<StartupEmailSettings>(bytes);
            return loaded is null ? StartupEmailSettings.Default : NormalizeSettings(loaded);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return StartupEmailSettings.Default;
        }
    }

    public void SaveSettings(StartupEmailSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        StartupEmailSettings normalized = NormalizeSettings(settings);
        Directory.CreateDirectory(ConfigDirectory);
        byte[] bytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(normalized, SerializerOptions));
        WriteAtomic(SettingsFilePath, bytes);
    }

    public bool HasDpapiPassword() =>
        File.Exists(PasswordDpapiFilePath) && new FileInfo(PasswordDpapiFilePath).Length > 0;

    public StartupEmailPasswordResolution ResolvePassword()
    {
        string? envPassword = _getEnvironmentVariable(SmtpPasswordEnvVar)?.Trim();
        if (!string.IsNullOrWhiteSpace(envPassword))
        {
            return new StartupEmailPasswordResolution(envPassword, StartupEmailPasswordSource.EnvironmentVariable);
        }

        if (!File.Exists(PasswordDpapiFilePath))
        {
            return new StartupEmailPasswordResolution(null, StartupEmailPasswordSource.None);
        }

        byte[] encrypted = File.ReadAllBytes(PasswordDpapiFilePath);
        if (encrypted.Length == 0)
        {
            return new StartupEmailPasswordResolution(null, StartupEmailPasswordSource.None);
        }

        byte[]? plain = null;
        try
        {
            plain = _protector.Unprotect(encrypted);
            string password = Utf8NoBom.GetString(plain).Trim();
            return string.IsNullOrWhiteSpace(password)
                ? new StartupEmailPasswordResolution(null, StartupEmailPasswordSource.None)
                : new StartupEmailPasswordResolution(password, StartupEmailPasswordSource.Dpapi);
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException(
                "Impossibile decifrare la password SMTP salvata in DPAPI per l'utente corrente. Reinseriscila nelle impostazioni email.");
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    public void SavePassword(string password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new ArgumentException("La password SMTP non può essere vuota.", nameof(password));
        }

        byte[] plain = Utf8NoBom.GetBytes(password.Trim());
        try
        {
            byte[] encrypted = _protector.Protect(plain);
            Directory.CreateDirectory(ConfigDirectory);
            WriteAtomic(PasswordDpapiFilePath, encrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public void ClearPassword()
    {
        if (File.Exists(PasswordDpapiFilePath))
        {
            File.Delete(PasswordDpapiFilePath);
        }
    }

    public string? ReadLastNotifiedBootId()
    {
        if (!File.Exists(LastBootStateFilePath))
        {
            return null;
        }

        try
        {
            string value = File.ReadAllText(LastBootStateFilePath, Utf8NoBom).Trim();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void WriteLastNotifiedBootId(string bootId)
    {
        if (string.IsNullOrWhiteSpace(bootId))
        {
            return;
        }

        Directory.CreateDirectory(ConfigDirectory);
        WriteAtomic(LastBootStateFilePath, Utf8NoBom.GetBytes(bootId.Trim()));
    }

    private static StartupEmailSettings NormalizeSettings(StartupEmailSettings settings)
    {
        string recipient = (settings.RecipientEmail ?? string.Empty).Trim();
        string dashboardUrl = (settings.DashboardUrl ?? string.Empty).Trim().TrimEnd('/');
        string smtpHost = string.IsNullOrWhiteSpace(settings.SmtpHost)
            ? StartupEmailSettings.DefaultSmtpHost
            : settings.SmtpHost.Trim();
        int smtpPort = settings.SmtpPort is >= 1 and <= 65535
            ? settings.SmtpPort
            : StartupEmailSettings.DefaultSmtpPort;
        string smtpUsername = (settings.SmtpUsername ?? string.Empty).Trim();
        string senderEmail = (settings.SenderEmail ?? string.Empty).Trim();

        return new StartupEmailSettings(
            Enabled: settings.Enabled,
            RecipientEmail: recipient,
            DashboardUrl: dashboardUrl,
            SmtpHost: smtpHost,
            SmtpPort: smtpPort,
            SmtpUsername: smtpUsername,
            SenderEmail: senderEmail);
    }

    private static void WriteAtomic(string targetPath, byte[] bytes)
    {
        string tempPath = targetPath + ".tmp";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Ignore temp cleanup failure.
            }

            throw;
        }
    }
}
