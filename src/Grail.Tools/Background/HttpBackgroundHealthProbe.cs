using System.Net.Http;
using Grail.Core.Background;

namespace Grail.Tools.Background;

/// <summary>
/// Lightweight local loopback HTTP health probe for supervised background services.
/// </summary>
public sealed class HttpBackgroundHealthProbe(HttpClient httpClient) : IBackgroundHealthProbe
{
    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

    public async Task<bool> IsHealthyAsync(Uri probeUri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(probeUri);

        if (!probeUri.IsLoopback)
        {
            return false;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, probeUri);
            using HttpResponseMessage response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }
}

