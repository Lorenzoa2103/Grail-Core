using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Grail.Core.Brain;
using Grail.Core.Policy;

namespace Grail.Core.Integrations;

public static class OllamaDefaults
{
    public const string DefaultBaseUrl = "http://localhost:11434/v1";
    public const string DefaultTagsUrl = "http://127.0.0.1:11434/api/tags";
    public const string WingetPackageId = "Ollama.Ollama";
    public const string OfficialDownloadUrl = "https://ollama.com/download/windows";
    public const string SmallModel = "qwen2.5:3b";
    public const string MediumModel = "qwen2.5:7b";
    public const string LargeModel = "qwen2.5:14b";
}

public sealed record OllamaStatus(
    bool IsInstalled,
    bool IsServiceReachable,
    string? ExecutablePath,
    IReadOnlyList<string> InstalledModels,
    string RecommendedModel,
    double TotalRamGb,
    string Summary);

public sealed record OllamaOperationResult(
    bool IsSuccess,
    string Message,
    string? ModelConfigured = null,
    bool OpenedFallbackPage = false);

/// <summary>
/// Integrates official Ollama (ollama/ollama, MIT, 100k+ stars) strictly as an external process
/// and local loopback HTTP API (no API key required). Supports one-click "Scarica e aggiungi".
/// </summary>
public sealed class OllamaService
{
    private readonly BrainConfigStore _brainConfigStore;
    private readonly KillSwitch? _killSwitch;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly HttpClient _httpClient;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, string?> _envReader;
    private readonly string _baseDirectory;

    public OllamaService(
        BrainConfigStore brainConfigStore,
        KillSwitch? killSwitch = null,
        SharedKillSwitchState? sharedKillSwitch = null,
        HttpClient? httpClient = null,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? envReader = null,
        string? baseDirectory = null)
    {
        _brainConfigStore = brainConfigStore ?? throw new ArgumentNullException(nameof(brainConfigStore));
        _killSwitch = killSwitch;
        _sharedKillSwitch = sharedKillSwitch;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        _fileExists = fileExists ?? File.Exists;
        _envReader = envReader ?? Environment.GetEnvironmentVariable;
        _baseDirectory = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
    }

    public static string RecommendModelForRamGb(double totalRamGb)
    {
        if (totalRamGb <= 9.0) return OllamaDefaults.SmallModel;
        if (totalRamGb <= 18.0) return OllamaDefaults.MediumModel;
        return OllamaDefaults.LargeModel;
    }

    public static double GetTotalRamGb()
    {
        long bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return bytes > 0 ? Math.Round(bytes / (1024.0 * 1024.0 * 1024.0), 1) : 16.0;
    }

    public string? TryDetectExecutable()
    {
        var candidates = new List<string>
        {
            Path.Combine(_baseDirectory, "runtime", "ollama", "ollama.exe")
        };

        string? localAppData = _envReader("LOCALAPPDATA");
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            candidates.Add(Path.Combine(localAppData, "Programs", "Ollama", "ollama.exe"));
        }

        string? programFiles = _envReader("ProgramFiles");
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            candidates.Add(Path.Combine(programFiles, "Ollama", "ollama.exe"));
        }

        string? pathEnv = _envReader("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string clean = dir.Trim('"');
                if (!string.IsNullOrWhiteSpace(clean))
                {
                    candidates.Add(Path.Combine(clean, "ollama.exe"));
                }
            }
        }

        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Path.IsPathRooted(candidate) && _fileExists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    public async Task<OllamaStatus> CheckStatusAsync(CancellationToken cancellationToken = default)
    {
        double ramGb = GetTotalRamGb();
        string recommended = RecommendModelForRamGb(ramGb);
        string? exe = TryDetectExecutable();

        var models = new List<string>();
        bool reachable = false;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, OllamaDefaults.DefaultTagsUrl);
            using HttpResponseMessage resp = await _httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                reachable = true;
                string json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                OllamaTagsResponse? parsed = JsonSerializer.Deserialize<OllamaTagsResponse>(json);
                if (parsed?.Models is { Count: > 0 })
                {
                    foreach (OllamaTagItem item in parsed.Models)
                    {
                        if (!string.IsNullOrWhiteSpace(item.Name))
                        {
                            models.Add(item.Name.Trim());
                        }
                    }
                }
            }
        }
        catch
        {
            // Ollama service not running locally (0 RAM when idle).
        }

        bool installed = exe is not null || reachable;
        string summary = !installed
            ? $"Ollama non installato. Consigliato per {ramGb:0.#} GB RAM: {recommended} (nessuna API key, 100% locale)."
            : reachable && models.Count > 0
                ? $"Ollama attivo in locale con {models.Count} modell{(models.Count == 1 ? "o" : "i")} ({string.Join(", ", models.Take(4))})."
                : reachable
                    ? $"Ollama attivo ma nessun modello scaricato. Consigliato: {recommended}."
                    : $"Ollama installato ({Path.GetFileName(exe)}) ma servizio locale spento. Premi \"Scarica e aggiungi\" per configurare {recommended}.";

        return new OllamaStatus(installed, reachable, exe, models, recommended, ramGb, summary);
    }

    /// <summary>
    /// Configures BrainConfigStore to use local Ollama without requiring an API key.
    /// </summary>
    public BrainSettings ConfigureInBrain(string modelName, bool activateImmediately = true, bool includeInCascade = true)
    {
        string cleanModel = string.IsNullOrWhiteSpace(modelName)
            ? RecommendModelForRamGb(GetTotalRamGb())
            : modelName.Trim();

        BrainSettings current = _brainConfigStore.LoadSettings();
        BrainSettings updated = current with
        {
            ActiveProviderMode = activateImmediately ? AiProviderMode.Custom : current.ActiveProviderMode,
            AllowCustomInAutoCascade = includeInCascade,
            CustomProvider = new CustomProviderSettings(
                Enabled: true,
                Name: "Ollama",
                BaseUrl: OllamaDefaults.DefaultBaseUrl,
                Model: cleanModel)
        };
        return _brainConfigStore.SaveSettings(updated);
    }

    /// <summary>
    /// Installs Ollama via winget (if missing), pulls the selected/recommended model,
    /// and registers it automatically in Grail's BrainConfigStore without an API key.
    /// </summary>
    public async Task<OllamaOperationResult> DownloadAndAddAsync(
        string? preferredModel = null,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchActive())
        {
            return new OllamaOperationResult(false, "Operazione bloccata dallo Stop emergenza.");
        }

        string targetModel = string.IsNullOrWhiteSpace(preferredModel)
            ? RecommendModelForRamGb(GetTotalRamGb())
            : preferredModel.Trim();

        if (!IsValidModelName(targetModel))
        {
            return new OllamaOperationResult(false, "Nome modello Ollama non valido (es. qwen2.5:7b, llama3.2:3b).");
        }

        string? exe = TryDetectExecutable();
        if (exe is null)
        {
            progress?.Report("Installazione di Ollama tramite winget in corso...");
            var (ok, err) = await RunExternalAsync("winget",
                ["install", "--id", OllamaDefaults.WingetPackageId, "--exact", "--accept-package-agreements", "--accept-source-agreements", "--silent"],
                TimeSpan.FromMinutes(6), cancellationToken).ConfigureAwait(false);

            exe = TryDetectExecutable();
            if (!ok || exe is null)
            {
                TryOpenUrl(OllamaDefaults.OfficialDownloadUrl);
                return new OllamaOperationResult(
                    false,
                    $"Impossibile installare Ollama automaticamente ({err ?? "winget non disponibile"}). Ho aperto la pagina ufficiale: installalo e poi ripremi \"Scarica e aggiungi\".",
                    OpenedFallbackPage: true);
            }
        }

        progress?.Report($"Scaricamento modello locale {targetModel} in corso (può richiedere alcuni minuti)...");
        var (pullOk, pullErr) = await RunExternalAsync(exe, ["pull", targetModel], TimeSpan.FromMinutes(25), cancellationToken).ConfigureAwait(false);
        if (!pullOk)
        {
            return new OllamaOperationResult(
                false,
                $"Ollama è installato, ma lo scaricamento di {targetModel} non è riuscito ({pullErr ?? "avvia prima l'app Ollama o verifica la connessione"}).");
        }

        ConfigureInBrain(targetModel, activateImmediately: false, includeInCascade: true);
        return new OllamaOperationResult(
            true,
            $"Ollama pronto! Modello locale {targetModel} scaricato e aggiunto a Grail senza API key (incluso in coda alla cascata Auto; puoi anche selezionarlo come provider principale).",
            ModelConfigured: targetModel);
    }

    public static bool IsValidModelName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80) return false;
        foreach (char c in name)
        {
            if (!(char.IsLetterOrDigit(c) || c is ':' or '.' or '-' or '_' or '/'))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsKillSwitchActive() =>
        (_killSwitch?.IsEngaged ?? false) || (_sharedKillSwitch?.IsEngaged() ?? false);

    private static async Task<(bool Ok, string? Error)> RunExternalAsync(
        string fileName,
        IReadOnlyList<string> args,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return (false, "impossibile avviare il processo");
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeout);

            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);
            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            string err = (await stderrTask.ConfigureAwait(false)).Trim();
            _ = await stdoutTask.ConfigureAwait(false);

            if (proc.ExitCode == 0)
            {
                return (true, null);
            }

            string shortErr = string.IsNullOrWhiteSpace(err) ? $"codice {proc.ExitCode}" : err.Split('\n')[0].Trim();
            return (false, shortErr);
        }
        catch (OperationCanceledException)
        {
            return (false, "operazione annullata o scaduta");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static void TryOpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch
        {
            // Ignore browser launch failures.
        }
    }

    private sealed record OllamaTagsResponse(
        [property: JsonPropertyName("models")] List<OllamaTagItem>? Models);

    private sealed record OllamaTagItem(
        [property: JsonPropertyName("name")] string? Name);
}
