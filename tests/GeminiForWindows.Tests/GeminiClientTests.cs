using System.Net;
using System.Net.Http.Headers;
using System.Text;
using GeminiForWindows.Core.Config;
using GeminiForWindows.Core.Gemini;
using GeminiForWindows.Tools.Security;

namespace GeminiForWindows.Tests;

public sealed class GeminiClientTests
{
    [Fact]
    public async Task TestConnectionAsync_WhenKeyMissing_ReturnsMissingApiKeyWithoutHttpCall()
    {
        bool called = false;
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
        {
            called = true;
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        var client = new GeminiClient(httpClient);

        GeminiConnectionResult result = await client.TestConnectionAsync(null);

        Assert.False(called);
        Assert.False(result.IsSuccess);
        Assert.Equal(GeminiConnectionErrorKind.MissingApiKey, result.ErrorKind);
        Assert.Contains(GeminiApiKeyStore.ApiKeyEnvVar, result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestConnectionAsync_When200Ok_UsesHeaderNotQueryAndExtractsReply()
    {
        const string fakeKey = "synthetic-test-key-200";
        string? capturedHeaderKey = null;
        string? capturedQuery = null;
        string? capturedBody = null;
        Uri? capturedUri = null;

        using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
        {
            capturedUri = request.RequestUri;
            capturedQuery = request.RequestUri?.Query;
            capturedHeaderKey = request.Headers.TryGetValues("x-goog-api-key", out var values)
                ? values.SingleOrDefault()
                : null;
            capturedBody = request.Content is null
                ? null
                : request.Content.ReadAsStringAsync().GetAwaiter().GetResult();

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"id":"int_1","status":"completed","outputs":[{"type":"text","text":"OK"}]}""",
                    Encoding.UTF8,
                    "application/json")
            };
        }));
        var client = new GeminiClient(httpClient);

        GeminiConnectionResult result = await client.TestConnectionAsync(fakeKey);

        Assert.True(result.IsSuccess);
        Assert.Equal(200, result.HttpStatusCode);
        Assert.Equal(GeminiApiKeyStore.DefaultFreeTierModel, result.Model);
        Assert.Equal("OK", result.ReplyPreview);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/interactions", capturedUri?.ToString());
        Assert.True(string.IsNullOrEmpty(capturedQuery));
        Assert.Equal(fakeKey, capturedHeaderKey);
        Assert.Contains("\"store\":false", capturedBody, StringComparison.Ordinal);
        Assert.Contains($"\"model\":\"{GeminiApiKeyStore.DefaultFreeTierModel}\"", capturedBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestConnectionAsync_When401Unauthorized_ReturnsClearMessageAndRedactsSecret()
    {
        const string fakeKey = "synthetic-unauthorized-key";
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(
                    $"{{\"error\":{{\"message\":\"Invalid key {fakeKey}\"}}}}",
                    Encoding.UTF8,
                    "application/json")
            }));
        var client = new GeminiClient(httpClient);

        GeminiConnectionResult result = await client.TestConnectionAsync(fakeKey);

        Assert.False(result.IsSuccess);
        Assert.Equal(GeminiConnectionErrorKind.Unauthorized, result.ErrorKind);
        Assert.Equal(401, result.HttpStatusCode);
        Assert.Contains("401", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(fakeKey, result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestConnectionAsync_When400ApiKeyInvalid_MapsToUnauthorized()
    {
        const string fakeKey = "synthetic-invalid-400-key";
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    """{"error":{"code":400,"message":"API key not valid. Please pass a valid API key.","status":"INVALID_ARGUMENT","details":[{"reason":"API_KEY_INVALID"}]}}""",
                    Encoding.UTF8,
                    "application/json")
            }));
        var client = new GeminiClient(httpClient);

        GeminiConnectionResult result = await client.TestConnectionAsync(fakeKey);

        Assert.False(result.IsSuccess);
        Assert.Equal(GeminiConnectionErrorKind.Unauthorized, result.ErrorKind);
        Assert.Equal(400, result.HttpStatusCode);
    }

    [Fact]
    public async Task TestConnectionAsync_When429TooManyRequests_ReturnsClearRateLimitMessage()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(12));
            return response;
        }));
        var client = new GeminiClient(httpClient);

        GeminiConnectionResult result = await client.TestConnectionAsync("synthetic-rate-limit-key");

        Assert.False(result.IsSuccess);
        Assert.Equal(GeminiConnectionErrorKind.RateLimited, result.ErrorKind);
        Assert.Equal(429, result.HttpStatusCode);
        Assert.Contains("429", result.Message, StringComparison.Ordinal);
        Assert.Contains("12s", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestConnectionAsync_OptInLiveCheck()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("GEMINI_LIVE_TEST"), "1", StringComparison.Ordinal))
        {
            return;
        }

        var keyStore = new GeminiApiKeyStore(new DpapiByteProtector());
        ApiKeyResolution resolution = keyStore.ResolveApiKey();
        Assert.True(resolution.IsConfigured, "Imposta GEMINI_API_KEY o salva la chiave in DPAPI prima del test live.");

        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var client = new GeminiClient(httpClient);
        GeminiConnectionResult result = await client.TestConnectionAsync(resolution.ApiKey, keyStore.ResolveModel());

        Assert.True(result.IsSuccess, result.Message);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}

