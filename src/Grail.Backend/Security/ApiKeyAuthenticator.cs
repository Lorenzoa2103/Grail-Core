using System.Security.Cryptography;
using System.Text;
using Grail.Backend.Models;
using Grail.Backend.Storage;
using Grail.Core.AgentLink;

namespace Grail.Backend.Security;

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
    private readonly byte[]? _commandSigningKey;

    public ApiKeyAuthenticator(IConfiguration configuration, BackendSqliteStore store)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(store);

        _store = store;
        (_keys, _commandSigningKey) = LoadConfiguredKeysAndSigningKey(configuration);
        _envRevokedKeyIds = LoadRevokedKeyIds(configuration["GRAIL_BACKEND_REVOKED_KEY_IDS"]);
    }

    public int ConfiguredKeyCount => _keys.Count;
    public byte[]? CommandSigningKey => _commandSigningKey;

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

    private static (IReadOnlyList<ConfiguredApiKey> Keys, byte[]? CommandSigningKey) LoadConfiguredKeysAndSigningKey(IConfiguration configuration)
    {
        var list = new List<ConfiguredApiKey>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? firstClientSecret = null;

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

            string normalizedRole = role.Trim().ToLowerInvariant();
            string trimmedSecret = secret.Trim();
            if (firstClientSecret is null && string.Equals(normalizedRole, ApiKeyRoles.Client, StringComparison.Ordinal))
            {
                firstClientSecret = trimmedSecret;
            }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(trimmedSecret));
            list.Add(new ConfiguredApiKey(normalizedId, normalizedRole, hash));
        }

        TryAdd("client-default", ApiKeyRoles.Client, configuration["GRAIL_BACKEND_CLIENT_API_KEY"]);
        TryAdd("agentlink-default", ApiKeyRoles.AgentLink, configuration["GRAIL_BACKEND_AGENTLINK_API_KEY"]);

        var multi = configuration["GRAIL_BACKEND_API_KEYS"];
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

        string? explicitSigning = configuration[RemoteCommandSigner.SigningKeyEnvVar];
        byte[]? signingKey = (!string.IsNullOrWhiteSpace(explicitSigning) || !string.IsNullOrWhiteSpace(firstClientSecret))
            ? RemoteCommandSigner.DeriveSigningKey(firstClientSecret, explicitSigning)
            : null;

        return (list, signingKey);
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

