using System.Text;
using GeminiForWindows.Core.Config;
using GeminiForWindows.Core.Security;
using GeminiForWindows.Tools.Security;

namespace GeminiForWindows.Tests;

public sealed class GeminiApiKeyStoreTests
{
    [Fact]
    public void ResolveApiKey_WhenNothingConfigured_ReturnsNone()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-test-{Guid.NewGuid():N}");
        try
        {
            var store = new GeminiApiKeyStore(
                new DpapiByteProtector(),
                Path.Combine(tempDir, "missing.dpapi"),
                _ => null);

            ApiKeyResolution resolution = store.ResolveApiKey();

            Assert.False(resolution.IsConfigured);
            Assert.Equal(ApiKeySource.None, resolution.Source);
            Assert.Null(resolution.ApiKey);
            Assert.Equal(GeminiApiKeyStore.DefaultFreeTierModel, store.ResolveModel());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ResolveApiKey_WhenEnvVarSet_ReturnsEnvVarAndOverridesDpapi()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-test-{Guid.NewGuid():N}");
        string dpapiPath = Path.Combine(tempDir, "key.dpapi");
        try
        {
            const string fakeEnvKey = "synthetic-env-key-123";
            const string fakeDpapiKey = "synthetic-dpapi-key-456";

            var store = new GeminiApiKeyStore(
                new DpapiByteProtector(),
                dpapiPath,
                name => name switch
                {
                    GeminiApiKeyStore.ApiKeyEnvVar => $"  {fakeEnvKey}  ",
                    GeminiApiKeyStore.ModelEnvVar => "gemini-3.5-flash-lite",
                    _ => null
                });

            store.SaveToDpapi(fakeDpapiKey);
            ApiKeyResolution resolution = store.ResolveApiKey();

            Assert.True(resolution.IsConfigured);
            Assert.Equal(ApiKeySource.EnvironmentVariable, resolution.Source);
            Assert.Equal(fakeEnvKey, resolution.ApiKey);
            Assert.Equal("gemini-3.5-flash-lite", store.ResolveModel());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void SaveAndResolveDpapi_RoundTripsEncryptedOnDisk_WithoutPlaintext()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-test-{Guid.NewGuid():N}");
        string dpapiPath = Path.Combine(tempDir, "key.dpapi");
        try
        {
            const string fakeKey = "synthetic-dpapi-secret-xyz";
            var store = new GeminiApiKeyStore(new DpapiByteProtector(), dpapiPath, _ => null);

            store.SaveToDpapi(fakeKey);

            Assert.True(File.Exists(dpapiPath));
            byte[] rawFileBytes = File.ReadAllBytes(dpapiPath);
            byte[] plainBytes = Encoding.UTF8.GetBytes(fakeKey);
            Assert.Equal(-1, rawFileBytes.AsSpan().IndexOf(plainBytes));

            ApiKeyResolution resolution = store.ResolveApiKey();
            Assert.True(resolution.IsConfigured);
            Assert.Equal(ApiKeySource.Dpapi, resolution.Source);
            Assert.Equal(fakeKey, resolution.ApiKey);

            store.ClearDpapi();
            Assert.False(File.Exists(dpapiPath));
            Assert.Equal(ApiKeySource.None, store.ResolveApiKey().Source);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ApiKeyResolution_ToString_And_SecretRedactor_NeverExposeSecret()
    {
        const string fakeKey = "synthetic-secret-never-log";
        var resolution = new ApiKeyResolution(fakeKey, ApiKeySource.Dpapi);

        Assert.DoesNotContain(fakeKey, resolution.ToString(), StringComparison.Ordinal);

        string scrubbed = SecretRedactor.Redact($"Request failed with key={fakeKey}", fakeKey);
        Assert.DoesNotContain(fakeKey, scrubbed, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Placeholder, scrubbed, StringComparison.Ordinal);
    }
}

