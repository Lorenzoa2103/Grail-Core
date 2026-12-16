namespace Grail.Core.Background;

public interface IManagedProcessHandle : IDisposable
{
    int ProcessId { get; }
    bool HasExited { get; }
    int? ExitCode { get; }
    event EventHandler? Exited;
    Task TerminateTreeAsync(CancellationToken cancellationToken = default);
}

public interface IBackgroundProcessLauncher
{
    IManagedProcessHandle Start(ManagedProcessLaunchSpec spec);
}

public interface IBackgroundHealthProbe
{
    Task<bool> IsHealthyAsync(Uri probeUri, CancellationToken cancellationToken = default);
}

public interface IBackgroundLaunchSpecResolver
{
    ManagedProcessLaunchSpec? Resolve(
        BackgroundServiceKind kind,
        BackgroundServicesSettings settings,
        out string? errorReason);
}

public interface IBackgroundServiceAuditSink
{
    void AppendBackgroundServiceAuditEntry(
        string serviceName,
        string eventType,
        int port,
        int? processId,
        int? exitCode,
        int restartCount,
        string summary);
}

