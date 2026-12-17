using System.Collections.Concurrent;

namespace Grail.Backend.Security;

public sealed record DeviceChannelPresence(
    string DeviceId,
    bool IsConnected,
    int ActivePollers,
    DateTimeOffset? LastPollUtc,
    DateTimeOffset? LastCommandUtc);

/// <summary>
/// Thread-safe in-memory notification hub for instant HTTP long polling on Render.
/// Wakes waiting PC pollers immediately when Adolf enqueues a command or reply,
/// and wakes Adolf's result-waiter immediately when the PC posts a command result.
/// Zero background threads, zero open inbound ports on the PC.
/// </summary>
public sealed class RemoteCommandSignalHub
{
    private sealed class DeviceSignalState
    {
        public readonly Lock Sync = new();
        public TaskCompletionSource<bool> NextSignal = CreateTcs();
        public int ActivePollers;
        public DateTimeOffset? LastPollUtc;
        public DateTimeOffset? LastCommandUtc;
    }

    private readonly ConcurrentDictionary<string, DeviceSignalState> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _commandResultWaiters = new(StringComparer.OrdinalIgnoreCase);

    public IDisposable EnterPoller(string deviceId, DateTimeOffset nowUtc)
    {
        DeviceSignalState state = GetOrAddDevice(deviceId);
        lock (state.Sync)
        {
            state.ActivePollers++;
            state.LastPollUtc = nowUtc;
        }

        return new PollerScope(state);
    }

    public void TouchPoll(string deviceId, DateTimeOffset nowUtc)
    {
        DeviceSignalState state = GetOrAddDevice(deviceId);
        lock (state.Sync)
        {
            state.LastPollUtc = nowUtc;
        }
    }

    public void NotifyDevice(string deviceId, DateTimeOffset? commandTimestampUtc = null)
    {
        DeviceSignalState state = GetOrAddDevice(deviceId);
        TaskCompletionSource<bool> toSignal;
        lock (state.Sync)
        {
            if (commandTimestampUtc.HasValue)
            {
                state.LastCommandUtc = commandTimestampUtc.Value;
            }

            toSignal = state.NextSignal;
            state.NextSignal = CreateTcs();
        }

        toSignal.TrySetResult(true);
    }

    public Task<bool> CaptureDeviceSignal(string deviceId)
    {
        DeviceSignalState state = GetOrAddDevice(deviceId);
        lock (state.Sync)
        {
            return state.NextSignal.Task;
        }
    }

    public async Task<bool> WaitForDeviceSignalAsync(
        string deviceId,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        Task<bool>? capturedSignal = null)
    {
        if (timeout <= TimeSpan.Zero)
        {
            return false;
        }

        Task<bool> waitTask = capturedSignal ?? CaptureDeviceSignal(deviceId);

        try
        {
            return await waitTask.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public void NotifyCommandCompleted(string commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            return;
        }

        if (_commandResultWaiters.TryRemove(commandId.Trim(), out TaskCompletionSource<bool>? tcs))
        {
            tcs.TrySetResult(true);
        }
    }

    public async Task<bool> WaitForCommandCompletedAsync(
        string commandId,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (timeout <= TimeSpan.Zero || string.IsNullOrWhiteSpace(commandId))
        {
            return false;
        }

        TaskCompletionSource<bool> tcs = _commandResultWaiters.GetOrAdd(commandId.Trim(), _ => CreateTcs());
        try
        {
            return await tcs.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public DeviceChannelPresence GetPresence(string deviceId, DateTimeOffset nowUtc)
    {
        string norm = string.IsNullOrWhiteSpace(deviceId) ? "primary-pc" : deviceId.Trim();
        if (!_devices.TryGetValue(norm, out DeviceSignalState? state))
        {
            return new DeviceChannelPresence(norm, IsConnected: false, ActivePollers: 0, LastPollUtc: null, LastCommandUtc: null);
        }

        lock (state.Sync)
        {
            bool recentlyPolled = state.LastPollUtc.HasValue && (nowUtc - state.LastPollUtc.Value) <= TimeSpan.FromSeconds(45);
            return new DeviceChannelPresence(
                norm,
                IsConnected: state.ActivePollers > 0 || recentlyPolled,
                ActivePollers: state.ActivePollers,
                LastPollUtc: state.LastPollUtc,
                LastCommandUtc: state.LastCommandUtc);
        }
    }

    private DeviceSignalState GetOrAddDevice(string deviceId)
    {
        string norm = string.IsNullOrWhiteSpace(deviceId) ? "primary-pc" : deviceId.Trim();
        return _devices.GetOrAdd(norm, _ => new DeviceSignalState());
    }

    private static TaskCompletionSource<bool> CreateTcs() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class PollerScope(DeviceSignalState state) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            lock (state.Sync)
            {
                state.ActivePollers = Math.Max(0, state.ActivePollers - 1);
                state.LastPollUtc = DateTimeOffset.UtcNow;
            }
        }
    }
}
