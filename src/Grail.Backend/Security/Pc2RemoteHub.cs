using System.Collections.Concurrent;
using Grail.Backend.Models;

namespace Grail.Backend.Security;

/// <summary>
/// Strictly in-memory relay hub for Dashboard PC2:
/// - Stores ONLY the latest AES-256-GCM encrypted screen frame per device in RAM with a short TTL (60s).
/// - NEVER writes screen pixels or titles to SQLite or disk.
/// - Immediately wipes any cached frame on privacy pause, viewer stop, disconnect, or Kill Switch.
/// - Tracks short renewable viewer leases so the PC only captures when a dashboard is actively viewing.
/// </summary>
public sealed class Pc2RemoteHub
{
    public static readonly TimeSpan FrameTtl = TimeSpan.FromSeconds(60);
    public const int MaxLeaseSeconds = 60;

    private sealed class DevicePc2State
    {
        public readonly Lock Gate = new();
        public DateTimeOffset? ScreenLeaseUntilUtc;
        public Pc2ScreenFrameDto? LatestFrame;
        public DateTimeOffset? FrameStoredUtc;
        public Pc2TelemetryDto? Telemetry;
        public DateTimeOffset? KillSwitchTriggeredUtc;
    }

    private readonly ConcurrentDictionary<string, DevicePc2State> _devices = new(StringComparer.OrdinalIgnoreCase);

    public Pc2ScreenStatusDto SetScreenLease(string deviceId, bool active, int leaseSeconds, DateTimeOffset nowUtc)
    {
        DevicePc2State state = GetOrCreate(deviceId);
        lock (state.Gate)
        {
            if (!active)
            {
                state.ScreenLeaseUntilUtc = null;
                state.LatestFrame = null;
                state.FrameStoredUtc = null;
            }
            else
            {
                int clamped = Math.Clamp(leaseSeconds, 10, MaxLeaseSeconds);
                state.ScreenLeaseUntilUtc = nowUtc.AddSeconds(clamped);
            }

            return BuildScreenStatusLocked(deviceId, state, nowUtc);
        }
    }

    public bool IsScreenLeaseActive(string deviceId, DateTimeOffset nowUtc)
    {
        if (!_devices.TryGetValue(deviceId, out DevicePc2State? state))
        {
            return false;
        }

        lock (state.Gate)
        {
            if (state.Telemetry?.KillSwitchEngaged == true)
            {
                return false;
            }

            return state.ScreenLeaseUntilUtc.HasValue && state.ScreenLeaseUntilUtc.Value > nowUtc;
        }
    }

    public Pc2ScreenStatusDto StoreEncryptedFrame(string deviceId, Pc2ScreenFrameDto frame, DateTimeOffset nowUtc)
    {
        DevicePc2State state = GetOrCreate(deviceId);
        lock (state.Gate)
        {
            if (frame.PrivacyPaused)
            {
                // Privacy pause: immediately wipe any previous encrypted pixels from RAM.
                state.LatestFrame = frame with
                {
                    ActiveWindowTitle = null,
                    NonceBase64 = null,
                    CiphertextBase64 = null,
                    TagBase64 = null,
                    Width = 0,
                    Height = 0
                };
                state.FrameStoredUtc = nowUtc;
            }
            else
            {
                state.LatestFrame = frame;
                state.FrameStoredUtc = nowUtc;
            }

            return BuildScreenStatusLocked(deviceId, state, nowUtc);
        }
    }

    public Pc2ScreenFrameResponseDto GetLatestFrame(string deviceId, DateTimeOffset nowUtc)
    {
        if (!_devices.TryGetValue(deviceId, out DevicePc2State? state))
        {
            return new Pc2ScreenFrameResponseDto(
                DeviceId: deviceId,
                LeaseActive: false,
                FrameAvailable: false,
                PrivacyPaused: false,
                PrivacyReason: null,
                KillSwitchEngaged: false,
                Frame: null);
        }

        lock (state.Gate)
        {
            bool killSwitch = state.Telemetry?.KillSwitchEngaged == true;
            if (killSwitch)
            {
                state.LatestFrame = null;
                state.FrameStoredUtc = null;
                state.ScreenLeaseUntilUtc = null;
                return new Pc2ScreenFrameResponseDto(
                    DeviceId: deviceId,
                    LeaseActive: false,
                    FrameAvailable: false,
                    PrivacyPaused: false,
                    PrivacyReason: null,
                    KillSwitchEngaged: true,
                    Frame: null);
            }

            bool leaseActive = state.ScreenLeaseUntilUtc.HasValue && state.ScreenLeaseUntilUtc.Value > nowUtc;
            if (state.LatestFrame is not null &&
                state.FrameStoredUtc.HasValue &&
                nowUtc - state.FrameStoredUtc.Value > FrameTtl)
            {
                // Auto-expire stale frames from RAM.
                state.LatestFrame = null;
                state.FrameStoredUtc = null;
            }

            Pc2ScreenFrameDto? frame = state.LatestFrame;
            bool privacyPaused = frame?.PrivacyPaused == true;
            bool available = frame is not null && !privacyPaused && !string.IsNullOrEmpty(frame.CiphertextBase64);

            return new Pc2ScreenFrameResponseDto(
                DeviceId: deviceId,
                LeaseActive: leaseActive,
                FrameAvailable: available,
                PrivacyPaused: privacyPaused,
                PrivacyReason: frame?.PrivacyReason,
                KillSwitchEngaged: false,
                Frame: frame);
        }
    }

    public Pc2TelemetryDto StoreTelemetry(string deviceId, Pc2TelemetryDto telemetry, DateTimeOffset nowUtc)
    {
        DevicePc2State state = GetOrCreate(deviceId);
        lock (state.Gate)
        {
            state.Telemetry = telemetry with { DeviceId = deviceId, UpdatedUtc = nowUtc };
            if (telemetry.KillSwitchEngaged)
            {
                state.LatestFrame = null;
                state.FrameStoredUtc = null;
                state.ScreenLeaseUntilUtc = null;
            }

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

    public Pc2ScreenStatusDto GetScreenStatus(string deviceId, DateTimeOffset nowUtc)
    {
        if (!_devices.TryGetValue(deviceId, out DevicePc2State? state))
        {
            return new Pc2ScreenStatusDto(deviceId, false, false, false, null, null, null);
        }

        lock (state.Gate)
        {
            return BuildScreenStatusLocked(deviceId, state, nowUtc);
        }
    }

    public void EngageKillSwitch(string deviceId, DateTimeOffset nowUtc)
    {
        DevicePc2State state = GetOrCreate(deviceId);
        lock (state.Gate)
        {
            state.KillSwitchTriggeredUtc = nowUtc;
            state.ScreenLeaseUntilUtc = null;
            state.LatestFrame = null;
            state.FrameStoredUtc = null;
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

    private static Pc2ScreenStatusDto BuildScreenStatusLocked(string deviceId, DevicePc2State state, DateTimeOffset nowUtc)
    {
        if (state.LatestFrame is not null &&
            state.FrameStoredUtc.HasValue &&
            nowUtc - state.FrameStoredUtc.Value > FrameTtl)
        {
            state.LatestFrame = null;
            state.FrameStoredUtc = null;
        }

        bool leaseActive = state.ScreenLeaseUntilUtc.HasValue && state.ScreenLeaseUntilUtc.Value > nowUtc;
        bool privacyPaused = state.LatestFrame?.PrivacyPaused == true;
        bool frameAvailable = state.LatestFrame is not null && !privacyPaused && !string.IsNullOrEmpty(state.LatestFrame.CiphertextBase64);

        return new Pc2ScreenStatusDto(
            DeviceId: deviceId,
            LeaseActive: leaseActive,
            FrameAvailable: frameAvailable,
            PrivacyPaused: privacyPaused,
            PrivacyReason: state.LatestFrame?.PrivacyReason,
            LastFrameSeq: state.LatestFrame?.FrameSeq,
            LastFrameUtc: state.LatestFrame?.CapturedUtc);
    }

    private DevicePc2State GetOrCreate(string deviceId) =>
        _devices.GetOrAdd(deviceId, static _ => new DevicePc2State());
}
