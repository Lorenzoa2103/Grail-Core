using System.Collections.Concurrent;
using Grail.Backend.Models;

namespace Grail.Backend.Security;

/// <summary>
/// In-memory PC2 telemetry/kill-switch state for the Render backend.
/// Screen projection is Tailscale-direct only on the PC: no screen lease,
/// frame storage or frame relay exists here anymore.
/// </summary>
public sealed class Pc2RemoteHub
{
    private sealed class DevicePc2State
    {
        public readonly Lock Gate = new();
        public Pc2TelemetryDto? Telemetry;
        public DateTimeOffset? KillSwitchTriggeredUtc;
    }

    private readonly ConcurrentDictionary<string, DevicePc2State> _devices = new(StringComparer.OrdinalIgnoreCase);

    public Pc2TelemetryDto StoreTelemetry(string deviceId, Pc2TelemetryDto telemetry, DateTimeOffset nowUtc)
    {
        DevicePc2State state = GetOrCreate(deviceId);
        lock (state.Gate)
        {
            state.Telemetry = telemetry with { DeviceId = deviceId, UpdatedUtc = nowUtc };
            return state.Telemetry;
        }
    }

    public Pc2TelemetryDto? GetTelemetry(string deviceId)
    {
        if (!_devices.TryGetValue(deviceId, out DevicePc2State? state))
        {
            return null;
        }

        lock (state.Gate)
        {
            return state.Telemetry;
        }
    }

    public void EngageKillSwitch(string deviceId, DateTimeOffset nowUtc)
    {
        DevicePc2State state = GetOrCreate(deviceId);
        lock (state.Gate)
        {
            state.KillSwitchTriggeredUtc = nowUtc;
            if (state.Telemetry is not null)
            {
                state.Telemetry = state.Telemetry with
                {
                    KillSwitchEngaged = true,
                    ScreenProjectionActive = false,
                    UpdatedUtc = nowUtc
                };
            }
        }
    }

    private DevicePc2State GetOrCreate(string deviceId) =>
        _devices.GetOrAdd(deviceId, static _ => new DevicePc2State());
}
