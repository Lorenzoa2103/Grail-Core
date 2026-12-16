using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using GeminiForWindows.Core.Elevated;

namespace GeminiForWindows.Tools.Elevated;

/// <summary>
/// Launches the separate elevated helper (UAC prompt, verb "runas") and talks to it over a
/// per-request named pipe. The app process itself never elevates. The helper creates the pipe
/// with an ACL restricted to the current user, serves exactly one request and exits.
/// </summary>
public sealed class NamedPipeElevatedHelperTransport : IElevatedHelperTransport
{
    public const string HelperExecutableName = "GeminiForWindows.ElevatedHelper.exe";

    private readonly string _helperPath;

    public NamedPipeElevatedHelperTransport(string? helperPath = null)
    {
        _helperPath = string.IsNullOrWhiteSpace(helperPath)
            ? Path.Combine(AppContext.BaseDirectory, HelperExecutableName)
            : helperPath;
    }

    public async Task<ElevatedHelperResponse> SendAsync(
        ElevatedHelperRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_helperPath))
        {
            throw new FileNotFoundException("Eseguibile helper elevato non trovato accanto all'app.", HelperExecutableName);
        }

        string pipeName = ElevatedHelperProtocol.BuildPipeName(request.RequestId);
        var startInfo = new ProcessStartInfo
        {
            FileName = _helperPath,
            UseShellExecute = true,
            Verb = "runas",
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        startInfo.ArgumentList.Add("--pipe");
        startInfo.ArgumentList.Add(pipeName);

        Process helper;
        try
        {
            helper = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Avvio helper elevato fallito.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // ERROR_CANCELLED: user declined the UAC prompt.
            throw new OperationCanceledException("Elevazione Windows rifiutata dall'utente.", ex);
        }

        using (helper)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await ConnectWithRetryAsync(pipe, helper, timeout, cancellationToken).ConfigureAwait(false);

                byte[] payload = ElevatedHelperProtocol.SerializeRequest(request);
                await pipe.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);

                string? line = await ReadLineWithCapAsync(pipe, cancellationToken).ConfigureAwait(false);
                if (!ElevatedHelperProtocol.TryParseResponse(line, request.RequestId, out ElevatedHelperResponse? response) ||
                    response is null)
                {
                    throw new InvalidOperationException("Risposta helper elevato non valida.");
                }

                return response;
            }
            finally
            {
                // Clean shutdown: the helper exits after one request; never leave it running.
                try
                {
                    if (!helper.HasExited && !helper.WaitForExit(3000))
                    {
                        helper.Kill(entireProcessTree: true);
                    }
                }
                catch (InvalidOperationException)
                {
                    // Process already gone.
                }
            }
        }
    }

    private static async Task ConnectWithRetryAsync(
        NamedPipeClientStream pipe, Process helper, TimeSpan timeout, CancellationToken cancellationToken)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await pipe.ConnectAsync(1000, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (TimeoutException) when (DateTimeOffset.UtcNow < deadline && !helper.HasExited)
            {
                // Helper may still be waiting for the UAC prompt; keep retrying until the deadline.
            }
        }
    }

    private static async Task<string?> ReadLineWithCapAsync(NamedPipeClientStream pipe, CancellationToken cancellationToken)
    {
        var buffer = new byte[ElevatedHelperProtocol.MaxMessageBytes];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await pipe.ReadAsync(buffer.AsMemory(total, 1), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (buffer[total] == (byte)'\n')
            {
                break;
            }

            total++;
        }

        return total == 0 ? null : Encoding.UTF8.GetString(buffer, 0, total).TrimEnd('\r');
    }
}
