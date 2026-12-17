using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Grail.Core.AgentLink;

/// <summary>
/// HMAC-SHA256 signer and constant-time verifier for AgentLink remote tool commands.
/// Uses an optional dedicated signing key (GRAIL_AGENTLINK_COMMAND_SIGNING_KEY) or deterministically
/// derives a 32-byte subkey from the shared client API key so existing Render deploys work without extra setup.
/// </summary>
public static class RemoteCommandSigner
{
    public const string SigningKeyEnvVar = "GRAIL_AGENTLINK_COMMAND_SIGNING_KEY";
    public const string SignatureVersion = "v1";
    private const string KeyDerivationContext = "grail:agentlink:command-signing:v1";

    public static byte[] DeriveSigningKey(string? clientApiKey, string? explicitSigningKey = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitSigningKey))
        {
            return SHA256.HashData(Encoding.UTF8.GetBytes(explicitSigningKey.Trim()));
        }

        if (string.IsNullOrWhiteSpace(clientApiKey))
        {
            throw new ArgumentException("Client API key or explicit signing key is required.", nameof(clientApiKey));
        }

        byte[] keyBytes = Encoding.UTF8.GetBytes(clientApiKey.Trim());
        byte[] contextBytes = Encoding.UTF8.GetBytes(KeyDerivationContext);
        return HMACSHA256.HashData(keyBytes, contextBytes);
    }

    public static string ComputeArgumentsSha256(string argumentsJson)
    {
        string normalized = string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson.Trim();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string BuildCanonicalPayload(
        string id,
        string deviceId,
        string toolName,
        string argumentsSha256,
        string nonce,
        DateTimeOffset issuedUtc,
        DateTimeOffset expiresUtc,
        bool whatsAppConfirmed)
    {
        return string.Join(
            '|',
            SignatureVersion,
            id.Trim(),
            deviceId.Trim(),
            toolName.Trim().ToLowerInvariant(),
            argumentsSha256.Trim().ToLowerInvariant(),
            nonce.Trim(),
            issuedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            expiresUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            whatsAppConfirmed ? "1" : "0");
    }

    public static string ComputeSignature(
        byte[] signingKey,
        string id,
        string deviceId,
        string toolName,
        string argumentsSha256,
        string nonce,
        DateTimeOffset issuedUtc,
        DateTimeOffset expiresUtc,
        bool whatsAppConfirmed)
    {
        ArgumentNullException.ThrowIfNull(signingKey);
        if (signingKey.Length == 0)
        {
            throw new ArgumentException("Signing key cannot be empty.", nameof(signingKey));
        }

        string canonical = BuildCanonicalPayload(
            id, deviceId, toolName, argumentsSha256, nonce, issuedUtc, expiresUtc, whatsAppConfirmed);
        byte[] mac = HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    public static bool VerifyEnvelope(RemoteCommandEnvelope? envelope, byte[] signingKey)
    {
        if (envelope is null ||
            signingKey is null ||
            signingKey.Length == 0 ||
            string.IsNullOrWhiteSpace(envelope.Id) ||
            string.IsNullOrWhiteSpace(envelope.DeviceId) ||
            string.IsNullOrWhiteSpace(envelope.ToolName) ||
            string.IsNullOrWhiteSpace(envelope.Nonce) ||
            string.IsNullOrWhiteSpace(envelope.Signature) ||
            string.IsNullOrWhiteSpace(envelope.ArgumentsSha256))
        {
            return false;
        }

        string actualArgsHash = ComputeArgumentsSha256(envelope.ArgumentsJson);
        if (!FixedTimeStringEquals(actualArgsHash, envelope.ArgumentsSha256.Trim().ToLowerInvariant()))
        {
            return false;
        }

        string expectedSig = ComputeSignature(
            signingKey,
            envelope.Id,
            envelope.DeviceId,
            envelope.ToolName,
            actualArgsHash,
            envelope.Nonce,
            envelope.IssuedUtc,
            envelope.ExpiresUtc,
            envelope.WhatsAppConfirmed);

        return FixedTimeStringEquals(expectedSig, envelope.Signature.Trim().ToLowerInvariant());
    }

    private static bool FixedTimeStringEquals(string a, string b)
    {
        byte[] bytesA = Encoding.UTF8.GetBytes(a);
        byte[] bytesB = Encoding.UTF8.GetBytes(b);
        return bytesA.Length == bytesB.Length && CryptographicOperations.FixedTimeEquals(bytesA, bytesB);
    }
}
