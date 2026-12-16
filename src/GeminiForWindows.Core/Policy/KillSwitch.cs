namespace GeminiForWindows.Core.Policy;

/// <summary>
/// Thread-safe global kill switch that immediately cancels active work and blocks further agent actions until reset.
/// </summary>
public sealed class KillSwitch : IDisposable
{
    private readonly Lock _gate = new();
    private CancellationTokenSource _cts = new();
    private bool _isEngaged;
    private bool _disposed;

    public bool IsEngaged
    {
        get
        {
            lock (_gate)
            {
                return _isEngaged;
            }
        }
    }

    public DateTimeOffset? EngagedAtUtc
    {
        get
        {
            lock (_gate)
            {
                return _engagedAtUtc;
            }
        }
    }

    private DateTimeOffset? _engagedAtUtc;

    public CancellationToken Token
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _cts.Token;
            }
        }
    }

    public event EventHandler<bool>? StateChanged;

    public bool Engage()
    {
        CancellationTokenSource toCancel;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isEngaged)
            {
                return false;
            }

            _isEngaged = true;
            _engagedAtUtc = DateTimeOffset.UtcNow;
            toCancel = _cts;
        }

        toCancel.Cancel();
        StateChanged?.Invoke(this, true);
        return true;
    }

    public bool Reset()
    {
        CancellationTokenSource oldCts;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_isEngaged)
            {
                return false;
            }

            oldCts = _cts;
            _cts = new CancellationTokenSource();
            _isEngaged = false;
            _engagedAtUtc = null;
        }

        oldCts.Dispose();
        StateChanged?.Invoke(this, false);
        return true;
    }

    public void Dispose()
    {
        CancellationTokenSource toDispose;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            toDispose = _cts;
        }

        toDispose.Dispose();
    }
}

