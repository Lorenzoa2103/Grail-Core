using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Grail.Core.Config;

namespace Grail.Core.Sync;

/// <summary>
/// Persists non-sensitive sync settings (opt-in flag, owner, repo, branch) in JSON and protects
/// the GitHub fine-grained PAT and local cached recovery KEK via DPAPI (outside the repository).
/// </summary>
public sealed class ReportSyncConfigStore
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly IByteProtector _protector;

    public string ConfigDirectory { get; }
    public string SettingsFilePath { get; }
    public string TokenDpapiFilePath { get; }
    public string KekDpapiFilePath { get; }

    public ReportSyncConfigStore(IByteProtector protector, string? configDirectory = null)
    {
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        ConfigDirectory = string.IsNullOrWhiteSpace(configDirectory)
            ? GetDefaultConfigDirectory()
            : configDirectory;
        SettingsFilePath = Path.Combine(ConfigDirectory, "report_sync_config.json");
        TokenDpapiFilePath = Path.Combine(ConfigDirectory, "github_sync_token.dpapi");
        KekDpapiFilePath = Path.Combine(ConfigDirectory, "report_sync_kek.dpapi");
    }

    public static string GetDefaultConfigDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Grail");
    }

    public ReportSyncSettings LoadSettings()
    {
        if (!File.Exists(SettingsFilePath))
        {
            return ReportSyncSettings.Default;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(SettingsFilePath);
            ReportSyncSettings? loaded = JsonSerializer.Deserialize<ReportSyncSettings>(bytes);
            if (loaded is null)
            {
                return ReportSyncSettings.Default;
            }

            return new ReportSyncSettings(
                Enabled: loaded.Enabled,
                Owner: loaded.Owner?.Trim() ?? string.Empty,
                Repository: loaded.Repository?.Trim() ?? string.Empty,
                Branch: string.IsNullOrWhiteSpace(loaded.Branch) ? "main" : loaded.Branch.Trim(),
                AutoBackupEnabled: loaded.AutoBackupEnabled,
                AutoBackupIntervalHours: ReportSyncSettings.NormalizeAutoBackupIntervalHours(loaded.AutoBackupIntervalHours),
                AutoBackupManuallyDisabled: loaded.AutoBackupManuallyDisabled);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return ReportSyncSettings.Default;
        }
    }

    public void SaveSettings(ReportSyncSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var normalized = new ReportSyncSettings(
            Enabled: settings.Enabled,
            Owner: settings.Owner?.Trim() ?? string.Empty,
            Repository: settings.Repository?.Trim() ?? string.Empty,
            Branch: string.IsNullOrWhiteSpace(settings.Branch) ? "main" : settings.Branch.Trim(),
            AutoBackupEnabled: settings.AutoBackupEnabled,
            AutoBackupIntervalHours: ReportSyncSettings.NormalizeAutoBackupIntervalHours(settings.AutoBackupIntervalHours),
            AutoBackupManuallyDisabled: settings.AutoBackupManuallyDisabled);

        Directory.CreateDirectory(ConfigDirectory);
        byte[] bytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(normalized, SerializerOptions));
        WriteAtomic(SettingsFilePath, bytes);
    }

    public bool HasGitHubToken() => File.Exists(TokenDpapiFilePath) && new FileInfo(TokenDpapiFilePath).Length > 0;

    public string? ResolveGitHubToken()
    {
        if (!File.Exists(TokenDpapiFilePath))
        {
            return null;
        }

        byte[] encrypted = File.ReadAllBytes(TokenDpapiFilePath);
        if (encrypted.Length == 0)
        {
            return null;
        }

        byte[]? plain = null;
        try
        {
            plain = _protector.Unprotect(encrypted);
            string token = Utf8NoBom.GetString(plain).Trim();
            return string.IsNullOrWhiteSpace(token) ? null : token;
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException(
                "Impossibile decifrare il token GitHub salvato in DPAPI per l'utente corrente. Reinseriscilo nelle impostazioni di sync.");
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    public void SaveGitHubToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new ArgumentException("Il token GitHub non può essere vuoto.", nameof(token));
        }

        byte[] plain = Utf8NoBom.GetBytes(token.Trim());
        try
        {
            byte[] encrypted = _protector.Protect(plain);
            Directory.CreateDirectory(ConfigDirectory);
            WriteAtomic(TokenDpapiFilePath, encrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public void ClearGitHubToken()
    {
        if (File.Exists(TokenDpapiFilePath))
        {
            File.Delete(TokenDpapiFilePath);
        }
    }

    public bool HasRecoveryKek() => File.Exists(KekDpapiFilePath) && new FileInfo(KekDpapiFilePath).Length > 0;

    public CachedRecoveryKek? LoadRecoveryKek()
    {
        if (!File.Exists(KekDpapiFilePath))
        {
            return null;
        }

        byte[] encrypted = File.ReadAllBytes(KekDpapiFilePath);
        if (encrypted.Length == 0)
        {
            return null;
        }

        byte[]? plain = null;
        byte[]? kekBytes = null;
        byte[]? saltBytes = null;
        try
        {
            plain = _protector.Unprotect(encrypted);
            StoredKekRecord? record = JsonSerializer.Deserialize<StoredKekRecord>(plain);
            if (record is null ||
                string.IsNullOrWhiteSpace(record.KekBase64) ||
                string.IsNullOrWhiteSpace(record.SaltBase64))
            {
                return null;
            }

            kekBytes = Convert.FromBase64String(record.KekBase64);
            saltBytes = Convert.FromBase64String(record.SaltBase64);
            return new CachedRecoveryKek(kekBytes, saltBytes, record.Iterations, record.Algorithm);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or ArgumentException)
        {
            throw new InvalidOperationException(
                "Impossibile decifrare la chiave locale di sync (KEK) in DPAPI. Reimposta la passphrase di recovery.");
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }

            if (kekBytes is not null)
            {
                CryptographicOperations.ZeroMemory(kekBytes);
            }

            if (saltBytes is not null)
            {
                CryptographicOperations.ZeroMemory(saltBytes);
            }
        }
    }

    public void SaveRecoveryPassphrase(string passphrase, int iterations = EncryptedReportFormat.DefaultKdfIterations)
    {
        using CachedRecoveryKek derived = ReportCryptoEngine.DeriveRecoveryKek(passphrase, salt: null, iterations: iterations);
        SaveRecoveryKek(derived);
    }

    public void SaveRecoveryKek(CachedRecoveryKek recoveryKek)
    {
        ArgumentNullException.ThrowIfNull(recoveryKek);

        var record = new StoredKekRecord(
            Algorithm: recoveryKek.Algorithm,
            Iterations: recoveryKek.Iterations,
            SaltBase64: Convert.ToBase64String(recoveryKek.SaltSpan),
            KekBase64: Convert.ToBase64String(recoveryKek.KekSpan));

        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(record);
        try
        {
            byte[] encrypted = _protector.Protect(plain);
            Directory.CreateDirectory(ConfigDirectory);
            WriteAtomic(KekDpapiFilePath, encrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public void ClearRecoveryKek()
    {
        if (File.Exists(KekDpapiFilePath))
        {
            File.Delete(KekDpapiFilePath);
        }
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

    private sealed record StoredKekRecord(
        [property: JsonPropertyName("algorithm")] string Algorithm,
        [property: JsonPropertyName("iterations")] int Iterations,
        [property: JsonPropertyName("salt_base64")] string SaltBase64,
        [property: JsonPropertyName("kek_base64")] string KekBase64);
}
