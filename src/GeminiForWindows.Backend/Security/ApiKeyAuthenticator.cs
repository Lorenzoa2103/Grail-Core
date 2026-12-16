using System.Security.Cryptography;
using System.Text;
using GeminiForWindows.Backend.Models;
using GeminiForWindows.Backend.Storage;

namespace GeminiForWindows.Backend.Security;

public sealed record AuthenticatedCaller(string KeyId, string Role);

public enum ApiKeyValidationOutcome
{
    Valid,
    MissingHeader,
    QueryKeyForbidden,
    InvalidKey,
    RevokedKey
}

public sealed record ApiKeyValidationResult(
    ApiKeyValidationOutcome Outcome,
    AuthenticatedCaller? Caller = null)
{
    public bool IsValid => Outcome == ApiKeyValidationOutcome.Valid && Caller is not null;
}

internal sealed record ConfiguredApiKey(string KeyId, string Role, byte[] KeySha256);

/// <summary>
/// Authenticates requests via dedicated, revocable API keys loaded exclusively from environment/configuration
/// (never committed to repo). Uses constant-time SHA-256 comparison and checks both env-var and SQLite revocations.
/// </summary>
public sealed class ApiKeyAuthenticator
{
    public const string ApiKeyHeaderName = "X-Api-Key";

    private readonly IReadOnlyList<ConfiguredApiKey> _keys;
    private readonly HashSet<string> _envRevokedKeyIds;
    private readonly BackendSqliteStore _store;

    public ApiKeyAuthenticator(IConfiguration configuration, BackendSqliteStore store)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(store);

        _store = store;
        _keys = LoadConfiguredKeys(configuration);
        _envRevokedKeyIds = LoadRevokedKeyIds(configuration["BACKEND_REVOKED_KEY_IDS"]);
    }

    public int ConfiguredKeyCount => _keys.Count;

    public async Task<ApiKeyValidationResult> ValidateAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Query.ContainsKey("api_key") ||
            request.Query.ContainsKey("apikey") ||
            request.Query.ContainsKey("x-api-key"))
        {
            return new ApiKeyValidationResult(ApiKeyValidationOutcome.QueryKeyForbidden);
        }

        if (!request.Headers.TryGetValue(ApiKeyHeaderName, out var headerValues) ||
            headerValues.Count == 0)
        {
            return new ApiKeyValidationResult(ApiKeyValidationOutcome.MissingHeader);
        }

        var rawKey = headerValues[0]?.Trim();
        if (string.IsNullOrWhiteSpace(rawKey) || _keys.Count == 0)
        {
            return new ApiKeyValidationResult(ApiKeyValidationOutcome.InvalidKey);
        }

        var presentedHash = SHA256.HashData(Encoding.UTF8.GetBytes(rawKey));
        ConfiguredApiKey? matched = null;

        foreach (var candidate in _keys)
        {
            if (CryptographicOperations.FixedTimeEquals(presentedHash, candidate.KeySha256))
            {
                matched = candidate;
            }
        }

        if (matched is null)
        {
            return new ApiKeyValidationResult(ApiKeyValidationOutcome.InvalidKey);
        }

        if (_envRevokedKeyIds.Contains(matched.KeyId) ||
            await _store.IsKeyRevokedAsync(matched.KeyId, cancellationToken))
        {
            return new ApiKeyValidationResult(
                ApiKeyValidationOutcome.RevokedKey,
                new AuthenticatedCaller(matched.KeyId, matched.Role));
        }

        return new ApiKeyValidationResult(
            ApiKeyValidationOutcome.Valid,
            new AuthenticatedCaller(matched.KeyId, matched.Role));
    }

    public bool HasKeyId(string keyId) =>
        _keys.Any(k => string.Equals(k.KeyId, keyId, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<ConfiguredApiKey> LoadConfiguredKeys(IConfiguration configuration)
    {
        var list = new List<ConfiguredApiKey>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string keyId, string role, string? secret)
        {
            if (string.IsNullOrWhiteSpace(keyId) ||
                string.IsNullOrWhiteSpace(secret) ||
                !IsValidRole(role))
            {
                return;
            }

            var normalizedId = keyId.Trim();
            if (!seenIds.Add(normalizedId))
            {
                return;
            }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(secret.Trim()));
            list.Add(new ConfiguredApiKey(normalizedId, role.Trim().ToLowerInvariant(), hash));
        }

        TryAdd("client-default", ApiKeyRoles.Client, configuration["BACKEND_CLIENT_API_KEY"]);
        TryAdd("agentlink-default", ApiKeyRoles.AgentLink, configuration["BACKEND_AGENTLINK_API_KEY"]);

        var multi = configuration["BACKEND_API_KEYS"];
        if (!string.IsNullOrWhiteSpace(multi))
        {
            var entries = multi.Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var entry in entries)
            {
                var parts = entry.Split(':', 3, StringSplitOptions.TrimEntries);
                if (parts.Length == 3)
                {
                    TryAdd(parts[0], parts[1], parts[2]);
                }
            }
        }

        return list;
    }

    private static HashSet<string> LoadRevokedKeyIds(string? raw)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return set;
        }

        var parts = raw.Split([',', ';', ' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            set.Add(part);
        }

        return set;
    }

    private static bool IsValidRole(string role) =>
        string.Equals(role, ApiKeyRoles.Client, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, ApiKeyRoles.AgentLink, StringComparison.OrdinalIgnoreCase);
}

