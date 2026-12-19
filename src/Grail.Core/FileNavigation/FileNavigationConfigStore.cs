using System.Text.Json;

namespace Grail.Core.FileNavigation;

/// <summary>
/// Persists the allowlist of user-authorized folders for read-only file navigation
/// outside the repository in %LOCALAPPDATA%\Grail\file_navigation_config.json (zero secrets).
/// </summary>
public sealed class FileNavigationConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public string ConfigFilePath { get; }

    public FileNavigationConfigStore(string? configFilePath = null)
    {
        ConfigFilePath = string.IsNullOrWhiteSpace(configFilePath)
            ? GetDefaultConfigPath()
            : configFilePath;
    }

    public FileNavigationSettings Load()
    {
        if (!File.Exists(ConfigFilePath))
        {
            return FileNavigationSettings.Empty;
        }

        try
        {
            string json = File.ReadAllText(ConfigFilePath);
            PersistedConfig? dto = JsonSerializer.Deserialize<PersistedConfig>(json, JsonOptions);
            if (dto is null)
            {
                return FileNavigationSettings.Empty;
            }

            List<string> normalized = dto.AllowedFolders is { Count: > 0 }
                ? NormalizeFolderList(dto.AllowedFolders)
                : [];
            return new FileNavigationSettings(normalized, dto.AllowAllFolders);
        }
        catch (Exception)
        {
            return FileNavigationSettings.Empty;
        }
    }

    public FileNavigationSettings Save(FileNavigationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        List<string> normalized = NormalizeFolderList(settings.AllowedFolders);
        string? directory = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = ConfigFilePath + ".tmp";
        string json = JsonSerializer.Serialize(new PersistedConfig(normalized, settings.AllowAllFolders), JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, ConfigFilePath, overwrite: true);

        return new FileNavigationSettings(normalized, settings.AllowAllFolders);
    }

    /// <summary>
    /// Task 68: al primissimo avvio (nessuna configurazione cartelle mai
    /// salvata e primo avvio non completato) le cartelle autorizzate nascono
    /// su "Tutte" e la scelta viene salvata subito. Se l'utente toglie poi il
    /// toggle, la sua scelta salvata viene rispettata ai riavvii: "Tutte" non
    /// si riattiva mai da sola contro la sua volontà. Restano i blocchi su
    /// percorsi sensibili, .., UNC e symlink fuori radice del path guard.
    /// </summary>
    public FileNavigationSettings EnsureFirstRunAllFoldersDefault(bool isFirstRun)
    {
        if (!isFirstRun || File.Exists(ConfigFilePath))
        {
            return Load();
        }

        return Save(new FileNavigationSettings([], AllowAllFolders: true));
    }

    public FileNavigationSettings SetAllowAllFolders(bool allowAllFolders)
    {
        FileNavigationSettings current = Load();
        return Save(current with { AllowAllFolders = allowAllFolders });
    }

    public FileNavigationSettings AddFolder(string folderPath)
    {
        if (!TryNormalizeFolderCandidate(folderPath, out string normalized, out string? error))
        {
            throw new ArgumentException(error ?? "Percorso cartella non valido.", nameof(folderPath));
        }

        FileNavigationSettings current = Load();
        var updated = new List<string>(current.AllowedFolders);
        if (!updated.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            updated.Add(normalized);
        }

        return Save(current with { AllowedFolders = updated });
    }

    public FileNavigationSettings RemoveFolder(string folderPath)
    {
        string trimmed = (folderPath ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return Load();
        }

        string normalizedTarget = TryNormalizeFolderCandidate(trimmed, out string candidate, out _)
            ? candidate
            : trimmed;

        FileNavigationSettings current = Load();
        List<string> updated = current.AllowedFolders
            .Where(f => !string.Equals(f, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return Save(current with { AllowedFolders = updated });
    }

    public static bool TryNormalizeFolderCandidate(string? rawPath, out string normalizedPath, out string? error)
    {
        normalizedPath = string.Empty;
        error = null;

        string trimmed = (rawPath ?? string.Empty).Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            error = "Inserisci o seleziona un percorso cartella valido.";
            return false;
        }

        if (trimmed.Length > FileNavigationDefaults.MaxPathLength)
        {
            error = "Il percorso della cartella è troppo lungo.";
            return false;
        }

        if (trimmed.Any(char.IsControl) || trimmed.Contains('"', StringComparison.Ordinal))
        {
            error = "Il percorso contiene caratteri non consentiti.";
            return false;
        }

        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
        {
            error = "Percorsi di rete o prefissi di dispositivo non sono consentiti.";
            return false;
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            error = "La cartella autorizzata deve essere un percorso assoluto locale.";
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(trimmed);
        }
        catch (Exception)
        {
            error = "Percorso cartella non valido.";
            return false;
        }

        string root = Path.GetPathRoot(full) ?? string.Empty;
        string clean = full.Length > root.Length
            ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : full;

        if (FileNavigationPathGuard.IsSensitivePathOrName(clean))
        {
            error = "Questa cartella può contenere credenziali o segreti e non può essere autorizzata.";
            return false;
        }

        normalizedPath = clean;
        return true;
    }

    private static List<string> NormalizeFolderList(IEnumerable<string> rawFolders)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in rawFolders)
        {
            if (TryNormalizeFolderCandidate(raw, out string clean, out _) && seen.Add(clean))
            {
                result.Add(clean);
            }
        }

        return result;
    }

    private static string GetDefaultConfigPath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Grail", "file_navigation_config.json");
    }

    private sealed record PersistedConfig(IReadOnlyList<string>? AllowedFolders, bool AllowAllFolders = false);
}

