using System.Diagnostics;
using System.Text;
using Grail.Core.Policy;

namespace Grail.Core.Antigravity;

/// <summary>
/// Launches the validated Antigravity CLI binary directly (UseShellExecute = false, ArgumentList only),
/// captures bounded stdout/stderr, and terminates the entire process tree on timeout or Kill Switch.
/// </summary>
public sealed class ProcessTreeAntigravityRunner(SharedKillSwitchState? sharedKillSwitch = null) : IAntigravityProcessRunner
{
    private readonly SharedKillSwitchState? _sharedKillSwitch = sharedKillSwitch;

    public async Task<AntigravityProcessRunResult> RunAsync(
        AntigravityProcessSpec spec,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var stopwatch = Stopwatch.StartNew();
        if (cancellationToken.IsCancellationRequested || (_sharedKillSwitch?.IsEngaged() ?? false))
        {
            return new AntigravityProcessRunResult(
                ExitCode: null,
                StandardOutput: string.Empty,
                StandardError: string.Empty,
                TimedOut: false,
                Cancelled: true,
                DurationMs: stopwatch.ElapsedMilliseconds);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = spec.ExecutablePath,
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (string arg in spec.Arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new AntigravityProcessRunResult(
                    ExitCode: null,
                    StandardOutput: string.Empty,
                    StandardError: string.Empty,
                    TimedOut: false,
                    Cancelled: false,
                    DurationMs: stopwatch.ElapsedMilliseconds,
                    StartError: "Impossibile avviare il processo Antigravity CLI.");
            }
        }
        catch (Exception ex)
        {
            return new AntigravityProcessRunResult(
                ExitCode: null,
                StandardOutput: string.Empty,
                StandardError: string.Empty,
                TimedOut: false,
                Cancelled: false,
                DurationMs: stopwatch.ElapsedMilliseconds,
                StartError: $"Errore avvio processo Antigravity CLI: {ex.Message}");
        }

        // Close stdin immediately so the child process can never hang waiting for interactive input.
        try
        {
            process.StandardInput.Close();
        }
        catch
        {
            // Ignore if child exited immediately.
        }

        int maxCaptureBytes = Math.Max(1024, spec.MaxCaptureBytes);
        Task<string> stdoutTask = ReadBoundedAsync(process.StandardOutput, maxCaptureBytes, isError: false, spec.OnOutput);
        Task<string> stderrTask = ReadBoundedAsync(process.StandardError, maxCaptureBytes, isError: true, spec.OnOutput);

        using var timeoutCts = new CancellationTokenSource(spec.Timeout);
        using var sharedKillCts = new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeoutCts.Token,
            sharedKillCts.Token);

        Task? sharedPollTask = _sharedKillSwitch is not null
            ? PollSharedKillSwitchAsync(_sharedKillSwitch, sharedKillCts, linkedCts.Token)
            : null;

        bool timedOut = false;
        bool cancelled = false;
        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested || sharedKillCts.IsCancellationRequested)
            {
                cancelled = true;
            }
            else if (timeoutCts.IsCancellationRequested)
            {
                timedOut = true;
            }
            else
            {
                cancelled = true;
            }

            TryKillProcessTree(process);
        }
        finally
        {
            sharedKillCts.Cancel();
            if (sharedPollTask is not null)
            {
                try
                {
                    await sharedPollTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected on completion.
                }
            }
        }

        string stdout = await AwaitReaderSafelyAsync(stdoutTask).ConfigureAwait(false);
        string stderr = await AwaitReaderSafelyAsync(stderrTask).ConfigureAwait(false);
        stopwatch.Stop();

        int? exitCode = null;
        if (!timedOut && !cancelled)
        {
            try
            {
                if (process.HasExited)
                {
                    exitCode = process.ExitCode;
                }
            }
            catch
            {
                exitCode = null;
            }
        }

        return new AntigravityProcessRunResult(
            ExitCode: exitCode,
            StandardOutput: stdout,
            StandardError: stderr,
            TimedOut: timedOut,
            Cancelled: cancelled,
            DurationMs: stopwatch.ElapsedMilliseconds);
    }

    private static async Task PollSharedKillSwitchAsync(
        SharedKillSwitchState sharedKillSwitch,
        CancellationTokenSource sharedKillCts,
        CancellationToken stopPollingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(150));
        while (await timer.WaitForNextTickAsync(stopPollingToken).ConfigureAwait(false))
        {
            if (sharedKillSwitch.IsEngaged())
            {
                sharedKillCts.Cancel();
                return;
            }
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore race if process exited concurrently.
        }

        try
        {
            process.WaitForExit(2000);
        }
        catch
        {
            // Best-effort wait after kill.
        }
    }

    private static async Task<string> ReadBoundedAsync(
        StreamReader reader,
        int maxChars,
        bool isError,
        Action<AntigravityProcessOutputChunk>? onOutput)
    {
        var sb = new StringBuilder();
        char[] buffer = new char[2048];
        try
        {
            while (true)
            {
                int read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                if (sb.Length < maxChars)
                {
                    int toAppend = Math.Min(read, maxChars - sb.Length);
                    sb.Append(buffer, 0, toAppend);

                    if (onOutput is not null && toAppend > 0)
                    {
                        try
                        {
                            onOutput(new AntigravityProcessOutputChunk(isError, new string(buffer, 0, toAppend)));
                        }
                        catch
                        {
                            // Never let a listener error break stdout/stderr draining.
                        }
                    }
                }
                // Continue draining even after reaching maxChars so the child process never deadlocks on a full pipe.
            }
        }
        catch
        {
            // Stream closed on process termination.
        }

        return sb.ToString();
    }

    private static async Task<string> AwaitReaderSafelyAsync(Task<string> readerTask)
    {
        try
        {
            Task completed = await Task.WhenAny(readerTask, Task.Delay(1500)).ConfigureAwait(false);
            return completed == readerTask ? await readerTask.ConfigureAwait(false) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}
