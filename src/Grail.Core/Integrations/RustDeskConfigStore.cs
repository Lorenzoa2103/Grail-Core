using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Grail.Core.Config;

namespace Grail.Core.Integrations;

public enum RustDeskState
{
    NotInstalled,
    Stopped,
    Running,
    BlockedKillSwitch,
    Error
}

public sealed record RustDeskSettings(
    [property: JsonPropertyName("enabled")] bool Enabled = false,
    [property: JsonPropertyName("use_custom_server")] bool UseCustomServer = false,
    [property: JsonPropertyName("custom_id_server")] string CustomIdServer = "",
    [property: JsonPropertyName("custom_relay_server")] string CustomRelayServer = "",
    [property: JsonPropertyName("custom_server_key")] string CustomServerKey = "",
    // Task 68: true solo dopo uno spegnimento manuale esplicito. Se RustDesk
    // è installato e questo è false, all'apertura di Grail riparte attivo.
    [property: JsonPropertyName("manually_disabled")] bool ManuallyDisabled = false)
{
    public static RustDeskSettings Default { get; } = new();
}

/// <summary>
/// Safe, non-secret status snapshot for RustDesk. Never contains the permanent password.
/// </summary>
public sealed record RustDeskStatusSnapshot(
    bool IsInstalled,
    bool IsRunning,
    bool IsServiceRunning,
    RustDeskState State,
    string? ExecutablePath,
    string? DeviceId,
    bool HasPermanentPassword,
    bool UsingCustomServer,
    string? CustomIdServerHost,
    string Summary,
    DateTimeOffset CheckedUtc)
{
    public string ServerMode => UsingCustomServer ? "custom" : "public";
}

public sealed record RustDeskOperationResult(
    bool IsSuccess,
    string Method,
    string Message,
    bool RequiresElevation = false,
    bool LaunchedExternalBrowser = false);

public sealed record RustDeskCommandOutput(
    bool Started,
    int ExitCode,
    string StdOut,
    string StdErr);

/// <summary>
/// Persists non-sensitive RustDesk settings in JSON outside the repository and protects
/// the optional permanent password via DPAPI (IByteProtector). The permanent password is
/// never written to JSON, logs, or sent to any remote backend or dashboard.
/// </summary>
public sealed class RustDeskConfigStore
{
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 128;

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };
    private static readonly char[] PasswordAlphabet =
        "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%-_".ToCharArray();

    private readonly IByteProtector _protector;

    public string ConfigDirectory { get; }
    public string SettingsFilePath { get; }
    public string PasswordDpapiFilePath { get; }

    public RustDeskConfigStore(IByteProtector protector, string? configDirectory = null)
    {
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        ConfigDirectory = string.IsNullOrWhiteSpace(configDirectory)
            ? GetDefaultConfigDirectory()
            : configDirectory;
        SettingsFilePath = Path.Combine(ConfigDirectory, "rustdesk_config.json");
        PasswordDpapiFilePath = Path.Combine(ConfigDirectory, "rustdesk_password.dpapi");
    }

    public static string GetDefaultConfigDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Grail");
    }

    public RustDeskSettings LoadSettings()
    {
        if (!File.Exists(SettingsFilePath))
        {
            return RustDeskSettings.Default;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(SettingsFilePath);
            RustDeskSettings? loaded = JsonSerializer.Deserialize<RustDeskSettings>(bytes);
            return loaded is null ? RustDeskSettings.Default : Normalize(loaded);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return RustDeskSettings.Default;
        }
    }

    public void SaveSettings(RustDeskSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        RustDeskSettings normalized = Normalize(settings);
        Directory.CreateDirectory(ConfigDirectory);
        byte[] bytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(normalized, SerializerOptions));
        WriteAtomic(SettingsFilePath, bytes);
    }

    public bool HasPermanentPassword() => File.Exists(PasswordDpapiFilePath);

    public (bool IsValid, string? ErrorMessage) ValidatePassword(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return (false, "Inserisci una password permanente.");
        }

        if (password.Length < MinPasswordLength || password.Length > MaxPasswordLength)
        {
            return (false, $"La password permanente deve avere tra {MinPasswordLength} e {MaxPasswordLength} caratteri.");
        }

        foreach (char c in password)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                return (false, "La password permanente non può contenere spazi o caratteri di controllo.");
            }
        }

        return (true, null);
    }

    public void SavePermanentPassword(string password)
    {
        (bool isValid, string? error) = ValidatePassword(password);
        if (!isValid)
        {
            throw new ArgumentException(error, nameof(password));
        }

        Directory.CreateDirectory(ConfigDirectory);
        byte[] plainBytes = Utf8NoBom.GetBytes(password);
        try
        {
            byte[] protectedBytes = _protector.Protect(plainBytes);
            WriteAtomic(PasswordDpapiFilePath, protectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    public string? LoadPermanentPassword()
    {
        if (!File.Exists(PasswordDpapiFilePath))
        {
            return null;
        }

        try
        {
            byte[] protectedBytes = File.ReadAllBytes(PasswordDpapiFilePath);
            if (protectedBytes.Length == 0)
            {
                return null;
            }

            byte[] plainBytes = _protector.Unprotect(protectedBytes);
            try
            {
                return Utf8NoBom.GetString(plainBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }
        catch (Exception ex) when (ex is CryptographicException or IOException)
        {
            return null;
        }
    }

    public void ClearPermanentPassword()
    {
        if (File.Exists(PasswordDpapiFilePath))
        {
            try
            {
                File.Delete(PasswordDpapiFilePath);
            }
            catch (IOException)
            {
                // Best-effort removal.
            }
        }
    }

    public static string GenerateStrongPassword(int length = 16)
    {
        int clamped = Math.Clamp(length, 12, 32);
        char[] chars = new char[clamped];
        for (int i = 0; i < clamped; i++)
        {
            chars[i] = PasswordAlphabet[RandomNumberGenerator.GetInt32(PasswordAlphabet.Length)];
        }

        return new string(chars);
    }

    public static (bool IsValid, string? ErrorMessage) ValidateServerHost(string? host, string fieldLabel, bool required)
    {
        string trimmed = (host ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return required
                ? (false, $"Inserisci {fieldLabel} oppure disattiva il server personalizzato.")
                : (true, null);
        }

        if (trimmed.Length > 253 ||
            trimmed.Contains("://", StringComparison.Ordinal) ||
            trimmed.Contains('/', StringComparison.Ordinal) ||
            trimmed.Contains('\\', StringComparison.Ordinal) ||
            trimmed.Contains('?', StringComparison.Ordinal) ||
            trimmed.Contains('#', StringComparison.Ordinal) ||
            trimmed.Contains('@', StringComparison.Ordinal))
        {
            return (false, $"{fieldLabel} deve essere un nome host o indirizzo (es. rustdesk.esempio.it o host:21116), senza http:// o percorsi.");
        }

        foreach (char c in trimmed)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                return (false, $"{fieldLabel} non può contenere spazi o caratteri di controllo.");
            }
        }

        return (true, null);
    }

    private static RustDeskSettings Normalize(RustDeskSettings raw) => new(
        Enabled: raw.Enabled,
        UseCustomServer: raw.UseCustomServer,
        CustomIdServer: (raw.CustomIdServer ?? string.Empty).Trim(),
        CustomRelayServer: (raw.CustomRelayServer ?? string.Empty).Trim(),
        CustomServerKey: (raw.CustomServerKey ?? string.Empty).Trim(),
        ManuallyDisabled: raw.ManuallyDisabled);

    private static void WriteAtomic(string path, byte[] content)
    {
        string tempPath = path + ".tmp." + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllBytes(tempPath, content);
        File.Move(tempPath, path, overwrite: true);
    }
}
