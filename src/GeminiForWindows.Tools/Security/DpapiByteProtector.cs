using System.Security.Cryptography;
using GeminiForWindows.Core.Config;

namespace GeminiForWindows.Tools.Security;

/// <summary>
/// Encrypts and decrypts byte payloads scoped to the current Windows user via DPAPI.
/// </summary>
public sealed class DpapiByteProtector : IByteProtector
{
    private static readonly byte[] Entropy = "GeminiForWindows.ApiKey.v1"u8.ToArray();

    public byte[] Protect(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        return ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);
    }

    public byte[] Unprotect(byte[] ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        return ProtectedData.Unprotect(ciphertext, Entropy, DataProtectionScope.CurrentUser);
    }
}

