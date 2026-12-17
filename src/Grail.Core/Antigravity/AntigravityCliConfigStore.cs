using System.Text.Json;

namespace Grail.Core.Antigravity;

/// <summary>
/// Persists non-sensitive opt-in settings for the Antigravity CLI (agy) outside the repository.
/// Defaults to disabled with empty executable and workspace allowlists (fail-closed).
/// </summary>
public sealed class AntigravityCliConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    public string ConfigFilePath { get; }

    public AntigravityCliConfigStore(string? configFilePath = null)
    {
        ConfigFilePath = string.IsNullOrWhiteSpace(configFilePath)
            ? GetDefaultConfigPath()
            : configFilePath;
    }

    public AntigravityCliSettings LoadSettings()
    {
        if (!File.Exists(ConfigFilePath))
        {
            return new AntigravityCliSettings();
        }

        try
        {
            string json = File.ReadAllText(ConfigFilePath);
            AntigravityCliSettings? parsed = JsonSerializer.Deserialize<AntigravityCliSettings>(json, JsonOptions);
            return Normalize(parsed ?? new AntigravityCliSettings());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AntigravityCliSettings();
        }
    }

    public AntigravityCliSettings SaveSettings(AntigravityCliSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        AntigravityCliSettings normalized = Normalize(settings);
        string? directory = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = ConfigFilePath + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            string json = JsonSerializer.Serialize(normalized, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ConfigFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup of temp file.
                }
            }
        }

        return normalized;
    }

    public static AntigravityCliSettings Normalize(AntigravityCliSettings settings)
    {
        string executable = (settings.ExecutablePath ?? string.Empty).Trim();
        List<string> workspaces = [];
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        foreach (string raw in settings.EffectiveAllowedWorkspaces)
        {
            string trimmed = (raw ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            if (seen.Add(trimmed))
            {
                workspaces.Add(trimmed);
            }
        }

        int timeout = Math.Clamp(
            settings.DefaultTimeoutSeconds,
            AntigravityCliDefaults.MinTimeoutSeconds,
            AntigravityCliDefaults.MaxTimeoutSeconds);
        int maxChars = Math.Clamp(
            settings.MaxOutputChars,
            AntigravityCliDefaults.MinOutputChars,
            AntigravityCliDefaults.MaxOutputChars);

        string chatDefault = (settings.ChatDefaultWorkspace ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(chatDefault) && seen.Add(chatDefault))
        {
            workspaces.Add(chatDefault);
        }

        return new AntigravityCliSettings(
            Enabled: settings.Enabled,
            ExecutablePath: executable,
            AllowedWorkspaces: workspaces,
            DefaultTimeoutSeconds: timeout,
            MaxOutputChars: maxChars,
            ChatDefaultWorkspace: string.IsNullOrEmpty(chatDefault) ? null : chatDefault);
    }

    public static string GetDefaultConfigPath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Grail", "antigravity_cli_config.json");
    }

    public static string GetDefaultChatWorkspacePath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Grail", "agy-chat-workspace");
    }
}
