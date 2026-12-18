using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Grail.Core.Config;
using Grail.Core.Tools;

namespace Grail.Core.DelegatedWorker;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DelegatedWorkerEngine
{
    N8nLocal,
    ZapierCloud
}

public enum DelegatedWorkerReadinessState
{
    Disabled,
    MissingNode,
    MissingN8n,
    N8nStopped,
    N8nStarting,
    N8nReady,
    ZapierReady,
    ZapierNoWorkflows,
    BlockedByKillSwitch,
    Error
}

public enum DelegatedWorkerOutcome
{
    Succeeded,
    Disabled,
    BlockedKillSwitch,
    BlockedPolicy,
    DeniedByUser,
    BlockedSecretLeak,
    WorkflowNotFound,
    InvalidConfiguration,
    InvalidArguments,
    NotInstalled,
    Unreachable,
    Timeout,
    HttpError,
    Failed
}

public static class DelegatedWorkerDefaults
{
    public const string OfficialN8nPackageName = "n8n";
    public const string OfficialN8nPackageSpec = "n8n@latest";
    public const string OfficialN8nRepoUrl = "https://github.com/n8n-io/n8n";
    public const string OfficialN8nDocsUrl = "https://docs.n8n.io/";
    public const string OfficialNodeDownloadUrl = "https://nodejs.org/";
    public const string NodeWingetPackageId = "OpenJS.NodeJS.LTS";
    public const string OfficialZapierZapsUrl = "https://zapier.com/app/zaps";
    public const string OfficialZapierWebhookHost = "hooks.zapier.com";

    public const string DefaultN8nHost = "127.0.0.1";
    public const int DefaultN8nPort = 5678;
    public const int MinPort = 1024;
    public const int MaxPort = 65535;
    public const int DefaultTimeoutSeconds = 20;
    public const int MaxPayloadBytes = 64 * 1024;
    public const int MaxResponseBytes = 8 * 1024;
    public const int MaxWorkflows = 50;
    public const int MaxAuditSummaryChars = 200;

    public const string WebhookSecretHeaderName = "X-Grail-Webhook-Secret";
    public const string WebhookSignatureHeaderName = "X-Grail-Signature";
    public const string WebhookTimestampHeaderName = "X-Grail-Timestamp";

    public const string ConfigFileName = "config.json";
    public const string SecretsFileName = "secrets.dpapi";

    public const string ZapierHonestNoticeIt =
        "Servizio esterno cloud (opzionale): i dati inviati a Zapier transitano sui server di Zapier (USA, fuori dal tuo PC). " +
        "Piano gratuito Zapier: limite indicativo di 100 task/mese, Zap a 2 passi (trigger + 1 azione) e polling ogni 15 minuti. " +
        "Utile per alleggerire il PC o collaborare con Adolf Muser; per automazioni gratuite senza limiti e dati in casa usa n8n locale.";

    public const string N8nHonestNoticeIt =
        "Motore predefinito e consigliato: n8n self-hosted gira sul tuo PC (127.0.0.1), gratuito senza limiti di esecuzioni, " +
        "con tutti i dati in casa. Pronto per essere preinstallato e configurato automaticamente nell'exe finale.";

    public static string GetDefaultBaseDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Grail",
            "delegated-worker");

    public static string GetDefaultN8nRuntimeDirectory() =>
        Path.Combine(GetDefaultBaseDirectory(), "n8n");

    public static string GetDefaultBundledN8nDirectory() =>
        Path.Combine(AppContext.BaseDirectory, "runtime", "n8n");

    public static string GetDefaultN8nUserDataDirectory() =>
        Path.Combine(GetDefaultBaseDirectory(), "n8n-data");

    public static string GetDefaultConfigPath() =>
        Path.Combine(GetDefaultBaseDirectory(), ConfigFileName);

    public static string GetDefaultSecretsPath() =>
        Path.Combine(GetDefaultBaseDirectory(), SecretsFileName);
}

/// <summary>
/// Allowlisted workflow definition. Raw Zapier webhook URLs and n8n shared secrets are never stored here;
/// they live exclusively in the DPAPI-encrypted <see cref="DelegatedWorkerSecretStore"/>.
/// </summary>
public sealed record DelegatedWorkflowDefinition(
    string Id,
    string Name,
    string Description,
    DelegatedWorkerEngine Engine,
    string? N8nWebhookPath = null,
    bool HasZapierWebhookUrl = false,
    ToolRiskLevel RiskLevel = ToolRiskLevel.ReversibleWrite,
    bool IsExample = false)
{
    public ToolRiskLevel EffectiveRiskLevel =>
        RiskLevel == ToolRiskLevel.DestructiveOrAdmin
            ? ToolRiskLevel.DestructiveOrAdmin
            : ToolRiskLevel.ReversibleWrite;
}

public sealed record DelegatedWorkerSettings(
    bool Enabled = false,
    DelegatedWorkerEngine ActiveEngine = DelegatedWorkerEngine.N8nLocal,
    int N8nPort = DelegatedWorkerDefaults.DefaultN8nPort,
    bool AutoStartN8n = false,
    IReadOnlyList<DelegatedWorkflowDefinition>? Workflows = null)
{
    public static readonly DelegatedWorkerSettings Default = new();

    public DelegatedWorkerSettings Normalize()
    {
        int port = N8nPort is >= DelegatedWorkerDefaults.MinPort and <= DelegatedWorkerDefaults.MaxPort
            ? N8nPort
            : DelegatedWorkerDefaults.DefaultN8nPort;

        var cleanWorkflows = new List<DelegatedWorkflowDefinition>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Workflows is not null)
        {
            foreach (DelegatedWorkflowDefinition wf in Workflows)
            {
                if (wf is null || string.IsNullOrWhiteSpace(wf.Id) || string.IsNullOrWhiteSpace(wf.Name))
                {
                    continue;
                }

                string id = wf.Id.Trim();
                if (!seen.Add(id) || cleanWorkflows.Count >= DelegatedWorkerDefaults.MaxWorkflows)
                {
                    continue;
                }

                cleanWorkflows.Add(wf with
                {
                    Id = id,
                    Name = wf.Name.Trim(),
                    Description = (wf.Description ?? string.Empty).Trim(),
                    N8nWebhookPath = string.IsNullOrWhiteSpace(wf.N8nWebhookPath) ? null : wf.N8nWebhookPath.Trim(),
                    RiskLevel = wf.EffectiveRiskLevel
                });
            }
        }

        return new DelegatedWorkerSettings(
            Enabled: Enabled,
            ActiveEngine: Enum.IsDefined(ActiveEngine) ? ActiveEngine : DelegatedWorkerEngine.N8nLocal,
            N8nPort: port,
            AutoStartN8n: AutoStartN8n,
            Workflows: cleanWorkflows);
    }
}

public sealed record N8nEnvironmentStatus(
    bool NodeInstalled,
    string? NodeExecutablePath,
    string? NodeVersion,
    string? NpmCliScriptPath,
    bool N8nInstalled,
    string? N8nEntryScriptPath,
    string? N8nVersion,
    string InstallSource,
    bool IsManagedProcessRunning,
    bool IsHealthy,
    string BaseUrl,
    string HonestSummary);

public sealed record N8nInstallResult(
    bool IsSuccess,
    string Method,
    string? InstalledVersion,
    string? EntryScriptPath,
    string Message,
    bool LaunchedExternalBrowser = false);

public sealed record N8nProcessResult(
    bool IsSuccess,
    bool IsRunning,
    string Message);

public sealed record DelegatedWorkerStatusSnapshot(
    bool Enabled,
    DelegatedWorkerEngine ActiveEngine,
    DelegatedWorkerReadinessState ReadinessState,
    bool IsKillSwitchEngaged,
    int ConfiguredWorkflowCount,
    int ActiveEngineWorkflowCount,
    bool HasN8nWebhookSecret,
    N8nEnvironmentStatus N8nStatus,
    string BadgeText,
    string HonestSummary,
    string EngineNotice,
    DateTimeOffset CheckedUtc);

public sealed record DelegatedWorkflowRunResult(
    bool IsSuccess,
    DelegatedWorkerOutcome Outcome,
    DelegatedWorkerEngine Engine,
    string WorkflowId,
    string WorkflowName,
    int? HttpStatusCode,
    int DurationMs,
    string Message,
    string? UntrustedResponseText = null);

public sealed record DelegatedWorkerAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Operation,
    string Engine,
    string? WorkflowIdHash,
    string Outcome,
    int? HttpStatusCode,
    int DurationMs,
    int PayloadBytes,
    int ResponseBytes,
    string RiskLevel,
    string ReasonCode,
    string Summary);

/// <summary>
/// Metadata-only audit sink for the Delegated Worker.
/// Implementations must NEVER store payloads, response bodies, Zapier webhook URLs, or shared secrets.
/// </summary>
public interface IDelegatedWorkerAuditSink
{
    void RecordDelegatedWorkerAudit(
        string operation,
        string engine,
        string? workflowIdHash,
        string outcome,
        int? httpStatusCode,
        int durationMs,
        int payloadBytes,
        int responseBytes,
        string riskLevel,
        string reasonCode,
        string summary);
}

public interface IN8nRuntimeManager : IAsyncDisposable
{
    bool IsManagedProcessRunning { get; }
    N8nEnvironmentStatus InspectEnvironment(int port);
    Task<N8nInstallResult> InstallN8nAsync(CancellationToken cancellationToken = default);
    Task<N8nInstallResult> InstallNodeGuidedAsync(CancellationToken cancellationToken = default);
    Task<N8nProcessResult> StartAsync(int port, string encryptionKey, CancellationToken cancellationToken = default);
    Task<N8nProcessResult> StopAsync(CancellationToken cancellationToken = default);
    bool TryOpenEditorInBrowser(int port, out string message);
    bool TryOpenExternalUrl(string httpsUrl, out string message);
}

public sealed class DelegatedWorkerConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Lock _sync = new();

    public string ConfigPath { get; }

    public DelegatedWorkerConfigStore(string? configPath = null)
    {
        ConfigPath = string.IsNullOrWhiteSpace(configPath)
            ? DelegatedWorkerDefaults.GetDefaultConfigPath()
            : configPath;
    }

    public DelegatedWorkerSettings Load()
    {
        lock (_sync)
        {
            if (!File.Exists(ConfigPath))
            {
                return DelegatedWorkerSettings.Default;
            }

            try
            {
                string json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                DelegatedWorkerSettings? parsed = JsonSerializer.Deserialize<DelegatedWorkerSettings>(json, JsonOptions);
                return (parsed ?? DelegatedWorkerSettings.Default).Normalize();
            }
            catch
            {
                return DelegatedWorkerSettings.Default;
            }
        }
    }

    public DelegatedWorkerSettings Save(DelegatedWorkerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        DelegatedWorkerSettings normalized = settings.Normalize();

        lock (_sync)
        {
            string? dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string temp = ConfigPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(normalized, JsonOptions), Utf8NoBom);
            File.Move(temp, ConfigPath, overwrite: true);
        }

        return normalized;
    }
}

/// <summary>
/// DPAPI-encrypted store for delegated worker secrets:
/// n8n shared webhook secret, n8n instance encryption key, and Zapier catch-hook URLs.
/// </summary>
public sealed class DelegatedWorkerSecretStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private readonly IByteProtector _protector;
    private readonly Lock _sync = new();

    public string SecretsPath { get; }

    private sealed class SecretPayload
    {
        public string? N8nWebhookSecret { get; set; }
        public string? N8nEncryptionKey { get; set; }
        public Dictionary<string, string> ZapierWebhookUrls { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public DelegatedWorkerSecretStore(IByteProtector protector, string? secretsPath = null)
    {
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        SecretsPath = string.IsNullOrWhiteSpace(secretsPath)
            ? DelegatedWorkerDefaults.GetDefaultSecretsPath()
            : secretsPath;
    }

    public bool HasN8nWebhookSecret()
    {
        lock (_sync)
        {
            return !string.IsNullOrWhiteSpace(ReadPayloadUnsafe().N8nWebhookSecret);
        }
    }

    public string GetOrCreateN8nWebhookSecret()
    {
        lock (_sync)
        {
            SecretPayload payload = ReadPayloadUnsafe();
            if (!string.IsNullOrWhiteSpace(payload.N8nWebhookSecret))
            {
                return payload.N8nWebhookSecret;
            }

            payload.N8nWebhookSecret = GenerateRandomToken(32);
            WritePayloadUnsafe(payload);
            return payload.N8nWebhookSecret;
        }
    }

    public string RotateN8nWebhookSecret()
    {
        lock (_sync)
        {
            SecretPayload payload = ReadPayloadUnsafe();
            payload.N8nWebhookSecret = GenerateRandomToken(32);
            WritePayloadUnsafe(payload);
            return payload.N8nWebhookSecret;
        }
    }

    public string GetOrCreateN8nEncryptionKey()
    {
        lock (_sync)
        {
            SecretPayload payload = ReadPayloadUnsafe();
            if (!string.IsNullOrWhiteSpace(payload.N8nEncryptionKey))
            {
                return payload.N8nEncryptionKey;
            }

            payload.N8nEncryptionKey = GenerateRandomToken(32);
            WritePayloadUnsafe(payload);
            return payload.N8nEncryptionKey;
        }
    }

    public string? GetZapierWebhookUrl(string workflowId)
    {
        if (string.IsNullOrWhiteSpace(workflowId))
        {
            return null;
        }

        lock (_sync)
        {
            SecretPayload payload = ReadPayloadUnsafe();
            return payload.ZapierWebhookUrls.TryGetValue(workflowId.Trim(), out string? url)
                ? url
                : null;
        }
    }

    public void SetZapierWebhookUrl(string workflowId, string webhookUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowId);
        ArgumentException.ThrowIfNullOrWhiteSpace(webhookUrl);

        lock (_sync)
        {
            SecretPayload payload = ReadPayloadUnsafe();
            payload.ZapierWebhookUrls[workflowId.Trim()] = webhookUrl.Trim();
            WritePayloadUnsafe(payload);
        }
    }

    public void RemoveZapierWebhookUrl(string workflowId)
    {
        if (string.IsNullOrWhiteSpace(workflowId))
        {
            return;
        }

        lock (_sync)
        {
            SecretPayload payload = ReadPayloadUnsafe();
            if (payload.ZapierWebhookUrls.Remove(workflowId.Trim()))
            {
                WritePayloadUnsafe(payload);
            }
        }
    }

    public IReadOnlyList<string> CollectAllSecrets()
    {
        lock (_sync)
        {
            SecretPayload payload = ReadPayloadUnsafe();
            var list = new List<string>();
            if (!string.IsNullOrWhiteSpace(payload.N8nWebhookSecret))
            {
                list.Add(payload.N8nWebhookSecret);
            }

            if (!string.IsNullOrWhiteSpace(payload.N8nEncryptionKey))
            {
                list.Add(payload.N8nEncryptionKey);
            }

            foreach (string url in payload.ZapierWebhookUrls.Values)
            {
                if (!string.IsNullOrWhiteSpace(url))
                {
                    list.Add(url);
                }
            }

            return list;
        }
    }

    private SecretPayload ReadPayloadUnsafe()
    {
        if (!File.Exists(SecretsPath))
        {
            return new SecretPayload();
        }

        byte[] encrypted = File.ReadAllBytes(SecretsPath);
        if (encrypted.Length == 0)
        {
            return new SecretPayload();
        }

        byte[]? plain = null;
        try
        {
            plain = _protector.Unprotect(encrypted);
            string json = Encoding.UTF8.GetString(plain);
            SecretPayload? parsed = JsonSerializer.Deserialize<SecretPayload>(json, JsonOptions);
            if (parsed is null)
            {
                return new SecretPayload();
            }

            parsed.ZapierWebhookUrls = new Dictionary<string, string>(
                parsed.ZapierWebhookUrls ?? [],
                StringComparer.OrdinalIgnoreCase);
            return parsed;
        }
        catch (CryptographicException)
        {
            return new SecretPayload();
        }
        catch (JsonException)
        {
            return new SecretPayload();
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    private void WritePayloadUnsafe(SecretPayload payload)
    {
        byte[] plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        try
        {
            byte[] encrypted = _protector.Protect(plain);
            string? dir = Path.GetDirectoryName(SecretsPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string temp = SecretsPath + ".tmp";
            File.WriteAllBytes(temp, encrypted);
            File.Move(temp, SecretsPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public static string GenerateRandomToken(int byteCount = 32)
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(byteCount);
        try
        {
            return Convert.ToBase64String(bytes)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
