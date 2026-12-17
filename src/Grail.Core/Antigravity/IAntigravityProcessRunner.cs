namespace Grail.Core.Antigravity;

public sealed record AntigravityProcessOutputChunk(bool IsError, string Text);

public sealed record AntigravityProcessSpec(
    string ExecutablePath,
    string WorkingDirectory,
    IReadOnlyList<string> Arguments,
    TimeSpan Timeout,
    int MaxCaptureBytes = AntigravityCliDefaults.MaxCaptureBytes,
    Action<AntigravityProcessOutputChunk>? OnOutput = null);

public sealed record AntigravityProcessRunResult(
    int? ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut,
    bool Cancelled,
    long DurationMs,
    string? StartError = null);

/// <summary>
/// Executes a validated Antigravity CLI process with no shell, bounded output capture,
/// timeout enforcement, and full process-tree termination on timeout or kill switch.
/// </summary>
public interface IAntigravityProcessRunner
{
    Task<AntigravityProcessRunResult> RunAsync(
        AntigravityProcessSpec spec,
        CancellationToken cancellationToken = default);
}
