using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Grail.Core.AgentLink;
using Grail.Core.Antigravity;
using Grail.Core.Brain;
using Grail.Core.FileNavigation;
using Grail.Core.Security;
using Grail.Core.Sync;
using Grail.Core.Tools;

namespace Grail.Core.Config;

public enum FeatureHealthState
{
    Active,
    Disabled,
    NotConfigured,
    Misconfigured
}

public sealed record FeatureStatusReport(
    string SectionKey,
    string GuidedSettingsStep,
    FeatureHealthState State,
    string ShortStatusLabel,
    string DetailedReason);

/// <summary>
/// Pure-Core helpers for Task 24 guided setup:
/// - auto-detection of Antigravity CLI executable (agy.exe / agy)
/// - safe creation of new workspace directories
/// - cryptographically secure AgentLink API key generation
/// - plain-language feature health diagnostics (Active / Disabled / NotConfigured / Misconfigured)
/// - secret-redacted error-to-chat prompt builder
/// </summary>
public static partial class GuidedSetupHelper
{
    public const string GroqConsoleKeysUrl = "https://console.groq.com/keys";
    public const string GoogleAiStudioApiKeyUrl = "https://aistudio.google.com/apikey";
    public const string GitHubNewRepoUrl = "https://github.com/new";
    public const string GitHubFineGrainedTokensUrl = "https://github.com/settings/personal-access-tokens/new";

    public static string? TryDetectAgyExecutable(
        IEnumerable<string>? extraCandidatePaths = null,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? envReader = null)
    {
        Func<string, bool> exists = fileExists ?? File.Exists;
        Func<string, string?> getEnv = envReader ?? Environment.GetEnvironmentVariable;

        var candidates = new List<string>();
        if (extraCandidatePaths is not null)
        {
            candidates.AddRange(extraCandidatePaths.Where(p => !string.IsNullOrWhiteSpace(p)));
        }

        string? localAppData = getEnv("LOCALAPPDATA");
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            candidates.Add(Path.Combine(localAppData, "Programs", "Antigravity", "bin", "agy.exe"));
            candidates.Add(Path.Combine(localAppData, "Programs", "Antigravity", "agy.exe"));
            candidates.Add(Path.Combine(localAppData, "Antigravity", "bin", "agy.exe"));
        }

        string? programFiles = getEnv("ProgramFiles");
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            candidates.Add(Path.Combine(programFiles, "Antigravity", "bin", "agy.exe"));
            candidates.Add(Path.Combine(programFiles, "Antigravity", "agy.exe"));
        }

        string? userProfile = getEnv("USERPROFILE");
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            candidates.Add(Path.Combine(userProfile, ".local", "bin", "agy.exe"));
            candidates.Add(Path.Combine(userProfile, ".antigravity", "bin", "agy.exe"));
        }

        string? pathEnv = getEnv("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string cleanDir = rawDir.Trim('"');
                if (!string.IsNullOrWhiteSpace(cleanDir))
                {
                    candidates.Add(Path.Combine(cleanDir, "agy.exe"));
                }
            }
        }

        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string fileName = Path.GetFileName(candidate);
            if (!AntigravityWorkspaceGuard.DefaultAllowedExecutableNames.Contains(fileName))
            {
                continue;
            }

            if (Path.IsPathRooted(candidate) && exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    public static string GetDefaultWorkspacesParentDirectory(Func<string, string?>? envReader = null)
    {
        Func<string, string?> getEnv = envReader ?? Environment.GetEnvironmentVariable;
        string? userProfile = getEnv("USERPROFILE");
        if (string.IsNullOrWhiteSpace(userProfile))
        {
            userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        string reposDir = Path.Combine(userProfile, "source", "repos");
        if (Directory.Exists(reposDir))
        {
            return reposDir;
        }

        return Path.Combine(userProfile, "Documents", "GrailWorkspaces");
    }

    public static string CreateWorkspaceDirectory(string parentDirectory, string folderName)
    {
        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            throw new ArgumentException("Scegli prima una cartella principale valida.", nameof(parentDirectory));
        }

        if (string.IsNullOrWhiteSpace(folderName))
        {
            throw new ArgumentException("Inserisci un nome per la nuova cartella workspace.", nameof(folderName));
        }

        string cleanName = folderName.Trim();
        if (cleanName is "." or ".." ||
            cleanName.Contains("..", StringComparison.Ordinal) ||
            cleanName.Contains('\\') ||
            cleanName.Contains('/') ||
            cleanName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("Il nome della cartella contiene caratteri non validi. Usa solo lettere, numeri, spazi, '-' o '_'.", nameof(folderName));
        }

        string fullParent = Path.GetFullPath(parentDirectory.Trim());
        string targetPath = Path.GetFullPath(Path.Combine(fullParent, cleanName));

        string parentWithSep = fullParent.EndsWith(Path.DirectorySeparatorChar)
            ? fullParent
            : fullParent + Path.DirectorySeparatorChar;
        if (!targetPath.StartsWith(parentWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Percorso non consentito fuori dalla cartella principale.", nameof(folderName));
        }

        Directory.CreateDirectory(targetPath);
        return targetPath;
    }

    public static string GenerateSecureApiKey(int randomBytesLength = 32)
    {
        int length = Math.Clamp(randomBytesLength, 24, 64);
        byte[] bytes = RandomNumberGenerator.GetBytes(length);
        try
        {
            string encoded = Convert.ToBase64String(bytes)
                .Replace('+', '-')
                .Replace('/', '_')
                .TrimEnd('=');
            return "grail_al_" + encoded;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public static FeatureStatusReport EvaluateGroqStatus(GroqApiKeyStore groqKeyStore)
    {
        ArgumentNullException.ThrowIfNull(groqKeyStore);
        try
        {
            ApiKeyResolution resolution = groqKeyStore.ResolveApiKey();
            if (resolution.IsConfigured)
            {
                return new FeatureStatusReport(
                    "chat",
                    "gemini",
                    FeatureHealthState.Active,
                    "Attiva",
                    $"Chiave Groq configurata (modello {groqKeyStore.ResolveModel()}, riserva veloce della scala AI).");
            }

            return new FeatureStatusReport(
                "chat",
                "gemini",
                FeatureHealthState.NotConfigured,
                "Non configurata (opzionale)",
                "Chiave Groq assente: Grail Chat usa Gemini come modello principale senza errori.");
        }
        catch (InvalidOperationException)
        {
            return new FeatureStatusReport(
                "chat",
                "gemini",
                FeatureHealthState.Misconfigured,
                "Configurata male",
                "La chiave Groq salvata non è leggibile: reinseriscila nelle Impostazioni guidate.");
        }
    }

    public static FeatureStatusReport EvaluateOpenRouterStatus(BrainConfigStore brainConfigStore)
    {
        ArgumentNullException.ThrowIfNull(brainConfigStore);
        try
        {
            ApiKeyResolution resolution = brainConfigStore.ResolveOpenRouterApiKey();
            string model = brainConfigStore.ResolveOpenRouterModel();
            if (resolution.IsConfigured)
            {
                return new FeatureStatusReport(
                    "chat",
                    "gemini",
                    FeatureHealthState.Active,
                    "Attiva",
                    $"Chiave OpenRouter configurata (modello {model}, terza gamba gratuita).");
            }

            return new FeatureStatusReport(
                "chat",
                "gemini",
                FeatureHealthState.NotConfigured,
                "Non configurata (opzionale)",
                "Chiave OpenRouter assente: terza gamba gratuita disattivata finché non inserisci una chiave.");
        }
        catch (InvalidOperationException)
        {
            return new FeatureStatusReport(
                "chat",
                "gemini",
                FeatureHealthState.Misconfigured,
                "Configurata male",
                "La chiave OpenRouter salvata non è leggibile: reinseriscila nelle Impostazioni guidate.");
        }
    }

    public static FeatureStatusReport EvaluateCustomProviderStatus(BrainConfigStore brainConfigStore)
    {
        ArgumentNullException.ThrowIfNull(brainConfigStore);
        CustomProviderSettings custom = brainConfigStore.LoadSettings().CustomProvider ?? new CustomProviderSettings();
        if (!custom.Enabled)
        {
            return new FeatureStatusReport(
                "chat",
                "gemini",
                FeatureHealthState.Disabled,
                "Disattivato",
                "Provider personalizzato OpenAI-compatibile disattivato (supporta Qwen, DeepSeek, Ollama locale).");
        }

        if (!BrainUrlValidator.TryNormalizeChatCompletionsEndpoint(custom.BaseUrl, out _, out bool isLoopback, out string? urlError))
        {
            return new FeatureStatusReport(
                "chat",
                "gemini",
                FeatureHealthState.Misconfigured,
                "URL non valido",
                urlError ?? "Indirizzo URL del provider personalizzato non valido.");
        }

        if (string.IsNullOrWhiteSpace(custom.Model))
        {
            return new FeatureStatusReport(
                "chat",
                "gemini",
                FeatureHealthState.Misconfigured,
                "Modello mancante",
                $"Inserisci il nome del modello per {custom.Name}.");
        }

        try
        {
            ApiKeyResolution key = brainConfigStore.ResolveCustomApiKey();
            if (!isLoopback && !key.IsConfigured)
            {
                return new FeatureStatusReport(
                    "chat",
                    "gemini",
                    FeatureHealthState.Misconfigured,
                    "Chiave mancante",
                    $"Inserisci la chiave API per {custom.Name} (opzionale solo per server locali come Ollama).");
            }

            string authLabel = key.IsConfigured ? "chiave protetta" : "locale senza chiave";
            return new FeatureStatusReport(
                "chat",
                "gemini",
                FeatureHealthState.Active,
                $"Attivo ({custom.Name})",
                $"{custom.Name} pronto (modello {custom.Model}, {authLabel}).");
        }
        catch (InvalidOperationException)
        {
            return new FeatureStatusReport(
                "chat",
                "gemini",
                FeatureHealthState.Misconfigured,
                "Chiave non leggibile",
                $"La chiave salvata per {custom.Name} non è leggibile: reinseriscila nelle Impostazioni guidate.");
        }
    }

    public static FeatureStatusReport EvaluateGrailChatStatus(
        GeminiApiKeyStore geminiKeyStore,
        GroqApiKeyStore? groqKeyStore = null,
        BrainConfigStore? brainConfigStore = null)
    {
        ArgumentNullException.ThrowIfNull(geminiKeyStore);
        FeatureStatusReport gemini = EvaluateGeminiStatus(geminiKeyStore);
        FeatureStatusReport? groq = groqKeyStore is null ? null : EvaluateGroqStatus(groqKeyStore);
        FeatureStatusReport? openRouter = brainConfigStore is null ? null : EvaluateOpenRouterStatus(brainConfigStore);
        FeatureStatusReport? custom = brainConfigStore is null ? null : EvaluateCustomProviderStatus(brainConfigStore);

        bool hasGemini = gemini.State == FeatureHealthState.Active;
        bool hasGroq = groq?.State == FeatureHealthState.Active;
        bool hasOpenRouter = openRouter?.State == FeatureHealthState.Active;
        bool hasCustom = custom?.State == FeatureHealthState.Active;

        var activeNames = new List<string>();
        var ladderParts = new List<string>();
        if (hasGemini)
        {
            activeNames.Add("Gemini");
            ladderParts.Add($"{GeminiApiKeyStore.DefaultPrimaryChatModel} → {GeminiApiKeyStore.DefaultFreeTierModel}");
        }
        if (hasGroq)
        {
            activeNames.Add("Groq");
            ladderParts.Add($"Groq ({groqKeyStore!.ResolveModel()})");
        }
        if (hasOpenRouter)
        {
            activeNames.Add("OpenRouter");
            ladderParts.Add($"OpenRouter ({brainConfigStore!.ResolveOpenRouterModel()})");
        }
        if (hasCustom)
        {
            string customName = brainConfigStore!.LoadSettings().CustomProvider?.Name ?? "Custom";
            activeNames.Add(customName);
            ladderParts.Add($"{customName} ({brainConfigStore.LoadSettings().CustomProvider?.Model})");
        }

        if (activeNames.Count > 0)
        {
            string shortLabel = activeNames.Count == 1
                ? $"Attiva ({activeNames[0]})"
                : $"Attiva ({string.Join(" + ", activeNames)})";
            string detail = $"Scala AI: {string.Join(" → ", ladderParts)}. Voce: Gemini Live.";
            return new FeatureStatusReport("chat", "gemini", FeatureHealthState.Active, shortLabel, detail);
        }

        if (gemini.State == FeatureHealthState.Misconfigured ||
            groq?.State == FeatureHealthState.Misconfigured ||
            openRouter?.State == FeatureHealthState.Misconfigured ||
            custom?.State == FeatureHealthState.Misconfigured)
        {
            return new FeatureStatusReport(
                "chat",
                "gemini",
                FeatureHealthState.Misconfigured,
                "Configurata male",
                "Una delle configurazioni AI ha un errore o una chiave non leggibile: controllala nelle Impostazioni guidate.");
        }

        return new FeatureStatusReport(
            "chat",
            "gemini",
            FeatureHealthState.NotConfigured,
            "Non configurata",
            "Configura almeno un provider (Gemini consigliato, Groq, OpenRouter o Ollama locale) nelle Impostazioni guidate.");
    }

    public static FeatureStatusReport EvaluateGeminiStatus(GeminiApiKeyStore keyStore)
    {
        ArgumentNullException.ThrowIfNull(keyStore);
        try
        {
            ApiKeyResolution resolution = keyStore.ResolveApiKey();
            if (resolution.IsConfigured)
            {
                return new FeatureStatusReport(
                    "chat",
                    "gemini",
                    FeatureHealthState.Active,
                    "Attiva",
                    $"Chiave Gemini configurata (modello {keyStore.ResolveModel()}).");
            }

            return new FeatureStatusReport(
                "chat",
                "gemini",
                FeatureHealthState.NotConfigured,
                "Non configurata",
                "Manca la chiave Gemini API: aprila nelle Impostazioni guidate per iniziare a chattare.");
        }
        catch (InvalidOperationException)
        {
            return new FeatureStatusReport(
                "chat",
                "gemini",
                FeatureHealthState.Misconfigured,
                "Configurata male",
                "La chiave salvata non è leggibile: reinseriscila nelle Impostazioni guidate.");
        }
    }

    public static FeatureStatusReport EvaluateGitHubSyncStatus(EncryptedReportSyncService syncService)
    {
        ArgumentNullException.ThrowIfNull(syncService);
        ReportSyncSettings settings = syncService.GetSettings();
        bool hasToken = syncService.HasGitHubToken();
        bool hasKek = syncService.HasRecoveryKek();

        if (!settings.Enabled)
        {
            return new FeatureStatusReport(
                "github",
                "github",
                FeatureHealthState.Disabled,
                "Disattivata",
                "Sincronizzazione GitHub spenta: attivala nelle Impostazioni guidate se vuoi salvare backup cifrati.");
        }

        if (!settings.HasRepositoryTarget && !hasToken && !hasKek)
        {
            return new FeatureStatusReport(
                "github",
                "github",
                FeatureHealthState.NotConfigured,
                "Non configurata",
                "Mancano repository GitHub, token di accesso e frase segreta di recupero.");
        }

        var missing = new List<string>();
        if (!settings.HasRepositoryTarget)
        {
            missing.Add("nome utente/repository");
        }

        if (!hasToken)
        {
            missing.Add("token GitHub");
        }

        if (!hasKek)
        {
            missing.Add("frase segreta di recupero");
        }

        if (missing.Count > 0)
        {
            return new FeatureStatusReport(
                "github",
                "github",
                FeatureHealthState.Misconfigured,
                "Configurata male",
                $"Configurazione incompleta: mancano {string.Join(", ", missing)}.");
        }

        return new FeatureStatusReport(
            "github",
            "github",
            FeatureHealthState.Active,
            "Attiva",
            $"Connessa a {settings.Owner}/{settings.Repository} (branch {settings.Branch}).");
    }

    public static FeatureStatusReport EvaluateAgyStatus(
        AntigravityBridgeService agyService,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? dirExists = null)
    {
        ArgumentNullException.ThrowIfNull(agyService);
        Func<string, bool> checkFile = fileExists ?? File.Exists;
        Func<string, bool> checkDir = dirExists ?? Directory.Exists;

        AntigravityCliSettings settings = agyService.LoadSettings();
        if (!settings.Enabled)
        {
            return new FeatureStatusReport(
                "agy",
                "agy",
                FeatureHealthState.Disabled,
                "Disattivata",
                "Ponte Antigravity spento: attivalo nelle Impostazioni guidate per farlo coordinare da Muse da remoto.");
        }

        bool hasExe = !string.IsNullOrWhiteSpace(settings.ExecutablePath);
        bool hasWorkspaces = settings.EffectiveAllowedWorkspaces.Count > 0;

        if (!hasExe && !hasWorkspaces)
        {
            return new FeatureStatusReport(
                "agy",
                "agy",
                FeatureHealthState.NotConfigured,
                "Non configurata",
                "Mancano il percorso del programma AGY e almeno una cartella workspace autorizzata.");
        }

        if (!hasExe)
        {
            return new FeatureStatusReport(
                "agy",
                "agy",
                FeatureHealthState.Misconfigured,
                "Configurata male",
                "Manca il percorso dell'eseguibile agy.exe.");
        }

        string exeName = Path.GetFileName(settings.ExecutablePath);
        if (!AntigravityWorkspaceGuard.DefaultAllowedExecutableNames.Contains(exeName) || !checkFile(settings.ExecutablePath))
        {
            return new FeatureStatusReport(
                "agy",
                "agy",
                FeatureHealthState.Misconfigured,
                "Configurata male",
                "Il percorso di agy.exe non esiste o non è valido: usa il rilevamento automatico nelle Impostazioni.");
        }

        if (!hasWorkspaces || !settings.EffectiveAllowedWorkspaces.Any(checkDir))
        {
            return new FeatureStatusReport(
                "agy",
                "agy",
                FeatureHealthState.Misconfigured,
                "Configurata male",
                "Nessuna cartella workspace valida trovata: aggiungine o creane una nuova nelle Impostazioni.");
        }

        return new FeatureStatusReport(
            "agy",
            "agy",
            FeatureHealthState.Active,
            "Attiva",
            $"Pronta con {settings.EffectiveAllowedWorkspaces.Count} cartelle autorizzate.");
    }

    public static FeatureStatusReport EvaluateAgentLinkStatus(AgentLinkBridgeService agentLinkService)
    {
        ArgumentNullException.ThrowIfNull(agentLinkService);
        AgentLinkSettings settings = agentLinkService.GetSettings();
        if (!settings.Enabled)
        {
            return new FeatureStatusReport(
                "agentlink",
                "agentlink",
                FeatureHealthState.Disabled,
                "Disattivata",
                "Collegamento Muse / AgentLink spento: attivalo nelle Impostazioni guidate.");
        }

        bool hasUrl = !string.IsNullOrWhiteSpace(settings.BackendBaseUrl);
        bool validUrl = hasUrl &&
                        Uri.TryCreate(settings.BackendBaseUrl, UriKind.Absolute, out Uri? uri) &&
                        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        bool hasKey = false;
        bool keyCorrupt = false;
        try
        {
            hasKey = agentLinkService.ResolveApiKey().IsConfigured;
        }
        catch (InvalidOperationException)
        {
            keyCorrupt = true;
        }

        if (!hasUrl && !hasKey && !keyCorrupt)
        {
            return new FeatureStatusReport(
                "agentlink",
                "agentlink",
                FeatureHealthState.NotConfigured,
                "Non configurata",
                "Mancano l'indirizzo del backend e la chiave di accesso AgentLink.");
        }

        if (keyCorrupt)
        {
            return new FeatureStatusReport(
                "agentlink",
                "agentlink",
                FeatureHealthState.Misconfigured,
                "Configurata male",
                "La chiave AgentLink salvata non è leggibile: creane una nuova nelle Impostazioni guidate.");
        }

        if (!validUrl)
        {
            return new FeatureStatusReport(
                "agentlink",
                "agentlink",
                FeatureHealthState.Misconfigured,
                "Configurata male",
                "L'indirizzo del backend non è valido (usa un indirizzo https:// valido, es. https://grail-backend.onrender.com).");
        }

        if (!hasKey)
        {
            return new FeatureStatusReport(
                "agentlink",
                "agentlink",
                FeatureHealthState.Misconfigured,
                "Configurata male",
                "Manca la chiave di accesso AgentLink: puoi generarne una nelle Impostazioni guidate.");
        }

        if (!settings.IsListening)
        {
            return new FeatureStatusReport(
                "agentlink",
                "agentlink",
                FeatureHealthState.Misconfigured,
                "Non in ascolto",
                "Collegamento Muse configurato ma ascolto automatico spento: i comandi remoti non arrivano finché non lo riattivi.");
        }

        return new FeatureStatusReport(
            "agentlink",
            "agentlink",
            FeatureHealthState.Active,
            "Attiva",
            $"Collegata e in ascolto automatico su {settings.BackendBaseUrl}.");
    }

    public static FeatureStatusReport EvaluateOnlineDashboardStatus(OnlineEndpointsConfigStore endpointsStore)
    {
        ArgumentNullException.ThrowIfNull(endpointsStore);
        string dashboardUrl = endpointsStore.ResolveDashboardUrl();
        if (!string.IsNullOrWhiteSpace(dashboardUrl))
        {
            return new FeatureStatusReport(
                "frontend",
                "frontend",
                FeatureHealthState.Active,
                "Configurata",
                $"Dashboard online configurata su {dashboardUrl}.");
        }

        return new FeatureStatusReport(
            "frontend",
            "frontend",
            FeatureHealthState.NotConfigured,
            "Da configurare",
            "Inserisci il dominio Cloudflare della tua dashboard nella scheda Dashboard Web.");
    }

    public static FeatureStatusReport EvaluateFileNavigationStatus(FileNavigationService fileNavigationService)
    {
        ArgumentNullException.ThrowIfNull(fileNavigationService);
        FileNavigationSettings settings = fileNavigationService.GetSettings();
        if (settings.AllowAllFolders)
        {
            return new FeatureStatusReport(
                "files",
                "files",
                FeatureHealthState.Active,
                "Tutte (esclusi sensibili)",
                "Accesso in sola lettura consentito a tutte le cartelle locali del PC (i file e le cartelle sensibili restano sempre protetti).");
        }

        if (settings.AllowedFolders.Count == 0)
        {
            return new FeatureStatusReport(
                "files",
                "files",
                FeatureHealthState.NotConfigured,
                "Nessuna cartella",
                "Nessuna cartella autorizzata per la navigazione file in sola lettura. Aggiungile o attiva 'Tutte' in Impostazioni → Cartelle autorizzate.");
        }

        int existingCount = settings.AllowedFolders.Count(Directory.Exists);
        if (existingCount == 0)
        {
            return new FeatureStatusReport(
                "files",
                "files",
                FeatureHealthState.Misconfigured,
                "Cartelle non trovate",
                "Le cartelle autorizzate configurate non esistono più su disco: aggiornale nelle Impostazioni.");
        }

        return new FeatureStatusReport(
            "files",
            "files",
            FeatureHealthState.Active,
            existingCount == 1 ? "1 cartella" : $"{existingCount} cartelle",
            $"Navigazione file in sola lettura attiva su {existingCount} cartell{(existingCount == 1 ? "a" : "e")} autorizzat{(existingCount == 1 ? "a" : "e")}.");
    }

    public static string BuildExplainErrorPrompt(
        string sectionName,
        string errorMessage,
        IEnumerable<string?>? activeSecrets = null)
    {
        string safeSection = string.IsNullOrWhiteSpace(sectionName) ? "Grail" : sectionName.Trim();
        string rawError = string.IsNullOrWhiteSpace(errorMessage) ? "(dettaglio errore non disponibile)" : errorMessage.Trim();
        string?[] secretList = activeSecrets?.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray() ?? [];
        string redacted = SecretRedactor.RedactMultiple(rawError, secretList);
        redacted = ToolOutputSanitizer.Sanitize(redacted, activeApiKey: null, maxChars: 1200).Text;
        redacted = GeneratedAgentLinkKeyRegex().Replace(redacted, SecretRedactor.Placeholder);

        return $"Ho ricevuto questo errore in Grail nella sezione \"{safeSection}\". " +
               $"Me lo spieghi in modo semplice e mi dici passo passo come risolverlo?\n\nErrore:\n{redacted}";
    }

    [GeneratedRegex(@"\bgrail_al_[A-Za-z0-9_\-]{12,}\b", RegexOptions.IgnoreCase)]
    private static partial Regex GeneratedAgentLinkKeyRegex();
}
