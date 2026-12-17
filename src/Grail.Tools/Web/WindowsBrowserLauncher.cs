using System.Diagnostics;
using Grail.Core.Web;

namespace Grail.Tools.Web;

/// <summary>
/// Opens a strictly validated public http/https URL in the user's default Windows browser.
/// Full headless browser automation (e.g. Playwright/WebView2) is intentionally deferred to avoid heavy NuGet dependencies.
/// </summary>
public sealed class WindowsBrowserLauncher(Action<ProcessStartInfo>? starter = null) : IBrowserLauncher
{
    private readonly Action<ProcessStartInfo> _starter = starter ?? StartDefault;

    public void OpenUrl(string validatedHttpUrl)
    {
        if (!WebUrlValidator.TryValidatePublicHttpUrl(validatedHttpUrl, out Uri? uri, out _, out string? error) || uri is null)
        {
            throw new ArgumentException(error ?? "URL non valido.", nameof(validatedHttpUrl));
        }

        var psi = new ProcessStartInfo
        {
            FileName = uri.AbsoluteUri,
            UseShellExecute = true
        };
        _starter(psi);
    }

    private static void StartDefault(ProcessStartInfo psi)
    {
        using Process? _ = Process.Start(psi);
    }
}

