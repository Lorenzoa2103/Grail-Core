using System.Security.Cryptography;
using Grail.Core.Config;

namespace Grail.Tools.Security;

/// <summary>
/// Encrypts and decrypts byte payloads scoped to the current Windows user via DPAPI.
/// </summary>
public sealed class DpapiByteProtector : IByteProtector
{
    private static readonly byte[] Entropy = "Grail.ApiKey.v1"u8.ToArray();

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

