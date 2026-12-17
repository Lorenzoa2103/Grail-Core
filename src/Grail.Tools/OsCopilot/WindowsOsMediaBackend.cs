using System.Runtime.InteropServices;
using Grail.Core.OsCopilot;
using Windows.Media.Control;

namespace Grail.Tools.OsCopilot;

/// <summary>
/// Official Windows media backend combining:
/// 1) Windows Runtime SMTC (Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager) for now-playing and playback controls.
/// 2) Windows Core Audio COM API (IMMDeviceEnumerator / IAudioEndpointVolume) for exact master volume and mute.
/// 3) Official Win32 SendInput typed multimedia keys (VK_MEDIA_* / VK_VOLUME_*) strictly as clean fallback when no SMTC session or audio endpoint responds.
/// Zero shell execution, zero third-party packages.
/// </summary>
public sealed class WindowsOsMediaBackend : IOsMediaBackend
{
    public async Task<OsMediaStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        (int? volume, bool? isMuted, bool hasCoreAudio) = TryReadCoreAudioVolume();
        (bool hasSession, string playbackStatus, string? title, string? artist, string? album, string? app, bool hasSmtc) =
            await TryReadSmtcStatusAsync(cancellationToken).ConfigureAwait(false);

        string apiUsed = (hasSmtc, hasCoreAudio) switch
        {
            (true, true) => "winrt_smtc+core_audio_com",
            (true, false) => "winrt_smtc",
            (false, true) => "core_audio_com",
            _ => "winrt_smtc"
        };

        return new OsMediaStatus(
            HasActiveSession: hasSession,
            PlaybackStatus: playbackStatus,
            Title: title,
            Artist: artist,
            Album: album,
            SourceApp: app,
            VolumePercent: volume,
            IsMuted: isMuted,
            OfficialApiUsed: apiUsed);
    }

    public async Task<OsMediaBackendActionResult> ExecuteActionAsync(
        OsMediaAction action,
        int? volumePercent,
        int volumeStep,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        switch (action)
        {
            case OsMediaAction.NextTrack:
            case OsMediaAction.PreviousTrack:
            case OsMediaAction.PlayPause:
            case OsMediaAction.Play:
            case OsMediaAction.Pause:
                return await ExecutePlaybackActionAsync(action, cancellationToken).ConfigureAwait(false);

            case OsMediaAction.VolumeUp:
            case OsMediaAction.VolumeDown:
            case OsMediaAction.SetVolume:
            case OsMediaAction.Mute:
            case OsMediaAction.Unmute:
            case OsMediaAction.ToggleMute:
                return ExecuteAudioVolumeAction(action, volumePercent, volumeStep);

            default:
            {
                OsMediaStatus status = await GetStatusAsync(cancellationToken).ConfigureAwait(false);
                return new OsMediaBackendActionResult(true, status.OfficialApiUsed, status, "Stato multimediale letto.");
            }
        }
    }

    private async Task<OsMediaBackendActionResult> ExecutePlaybackActionAsync(OsMediaAction action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        bool smtcSucceeded = false;

        try
        {
            GlobalSystemMediaTransportControlsSessionManager manager =
                await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            GlobalSystemMediaTransportControlsSession? session = manager?.GetCurrentSession();
            if (session is not null)
            {
                smtcSucceeded = action switch
                {
                    OsMediaAction.NextTrack => await session.TrySkipNextAsync(),
                    OsMediaAction.PreviousTrack => await session.TrySkipPreviousAsync(),
                    OsMediaAction.PlayPause => await session.TryTogglePlayPauseAsync(),
                    OsMediaAction.Play => await session.TryPlayAsync(),
                    OsMediaAction.Pause => await session.TryPauseAsync(),
                    _ => false
                };
            }
        }
        catch
        {
            smtcSucceeded = false;
        }

        if (smtcSucceeded)
        {
            OsMediaStatus updated = await GetStatusAsync(ct).ConfigureAwait(false);
            return new OsMediaBackendActionResult(true, "winrt_smtc", updated, FormatPlaybackSuccess(action, updated));
        }

        // Clean fallback to official Win32 typed multimedia virtual key via SendInput (no shell).
        ushort vk = action switch
        {
            OsMediaAction.NextTrack => NativeMediaWin32.VK_MEDIA_NEXT_TRACK,
            OsMediaAction.PreviousTrack => NativeMediaWin32.VK_MEDIA_PREV_TRACK,
            _ => NativeMediaWin32.VK_MEDIA_PLAY_PAUSE
        };

        bool keySent = NativeMediaWin32.SendMediaVirtualKey(vk);
        OsMediaStatus afterKey = await GetStatusAsync(ct).ConfigureAwait(false);
        return keySent
            ? new OsMediaBackendActionResult(true, "win32_sendinput_media_key", afterKey, FormatPlaybackSuccess(action, afterKey))
            : new OsMediaBackendActionResult(false, "win32_sendinput_media_key", afterKey, "Nessun lettore multimediale attivo ha risposto al comando.");
    }

    private static OsMediaBackendActionResult ExecuteAudioVolumeAction(OsMediaAction action, int? volumePercent, int volumeStep)
    {
        if (TryExecuteCoreAudio(action, volumePercent, volumeStep, out int newVolume, out bool newMuted))
        {
            var status = new OsMediaStatus(false, "None", null, null, null, null, newVolume, newMuted, "core_audio_com");
            string msg = action switch
            {
                OsMediaAction.Mute => $"Audio silenziato (volume: {newVolume}%).",
                OsMediaAction.Unmute => $"Audio riattivato (volume: {newVolume}%).",
                OsMediaAction.ToggleMute => newMuted ? $"Audio silenziato (volume: {newVolume}%)." : $"Audio riattivato (volume: {newVolume}%).",
                _ => $"Volume impostato al **{newVolume}%**{(newMuted ? " (muto)" : string.Empty)}."
            };
            return new OsMediaBackendActionResult(true, "core_audio_com", status, msg);
        }

        // Fallback to official Win32 typed volume key if Core Audio endpoint is unavailable.
        ushort? fallbackVk = action switch
        {
            OsMediaAction.VolumeUp => NativeMediaWin32.VK_VOLUME_UP,
            OsMediaAction.VolumeDown => NativeMediaWin32.VK_VOLUME_DOWN,
            OsMediaAction.Mute or OsMediaAction.Unmute or OsMediaAction.ToggleMute => NativeMediaWin32.VK_VOLUME_MUTE,
            _ => null
        };

        if (fallbackVk.HasValue && NativeMediaWin32.SendMediaVirtualKey(fallbackVk.Value))
        {
            return new OsMediaBackendActionResult(true, "win32_sendinput_media_key", null, "Comando volume inviato tramite tasto multimediale Windows.");
        }

        return new OsMediaBackendActionResult(false, "core_audio_com", null, "Dispositivo audio predefinito di Windows non disponibile.");
    }

    private static async Task<(bool HasSession, string PlaybackStatus, string? Title, string? Artist, string? Album, string? App, bool HasSmtc)>
        TryReadSmtcStatusAsync(CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            GlobalSystemMediaTransportControlsSessionManager manager =
                await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (manager is null)
            {
                return (false, "None", null, null, null, null, false);
            }

            GlobalSystemMediaTransportControlsSession? session = manager.GetCurrentSession();
            if (session is null)
            {
                return (false, "None", null, null, null, null, true);
            }

            GlobalSystemMediaTransportControlsSessionPlaybackInfo? playback = session.GetPlaybackInfo();
            string status = playback?.PlaybackStatus.ToString() ?? "Unknown";
            GlobalSystemMediaTransportControlsSessionMediaProperties? props = await session.TryGetMediaPropertiesAsync();

            string? title = string.IsNullOrWhiteSpace(props?.Title) ? null : props.Title.Trim();
            string? artist = string.IsNullOrWhiteSpace(props?.Artist) ? null : props.Artist.Trim();
            string? album = string.IsNullOrWhiteSpace(props?.AlbumTitle) ? null : props.AlbumTitle.Trim();
            string? app = FormatSourceAppName(session.SourceAppUserModelId);

            return (true, status, title, artist, album, app, true);
        }
        catch
        {
            return (false, "None", null, null, null, null, false);
        }
    }

    private static string? FormatSourceAppName(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid))
        {
            return null;
        }

        string clean = aumid.Trim();
        int bang = clean.IndexOf('!');
        if (bang > 0)
        {
            clean = clean[..bang];
        }

        if (clean.Contains("Spotify", StringComparison.OrdinalIgnoreCase)) return "Spotify";
        if (clean.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return "Chrome";
        if (clean.Contains("MSEdge", StringComparison.OrdinalIgnoreCase) || clean.Contains("Edge", StringComparison.OrdinalIgnoreCase)) return "Edge";
        if (clean.Contains("VLC", StringComparison.OrdinalIgnoreCase)) return "VLC";
        if (clean.Contains("ZuneMusic", StringComparison.OrdinalIgnoreCase) || clean.Contains("MediaPlayer", StringComparison.OrdinalIgnoreCase)) return "Media Player";
        if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) clean = clean[..^4];
        return clean;
    }

    private static string FormatPlaybackSuccess(OsMediaAction action, OsMediaStatus? status)
    {
        string baseMsg = action switch
        {
            OsMediaAction.NextTrack => "Passato alla prossima traccia.",
            OsMediaAction.PreviousTrack => "Tornato alla traccia precedente.",
            OsMediaAction.Play => "Riproduzione avviata.",
            OsMediaAction.Pause => "Riproduzione messa in pausa.",
            _ => "Stato play/pausa commutato."
        };

        if (status is { HasActiveSession: true } && !string.IsNullOrWhiteSpace(status.Title))
        {
            string artistPart = string.IsNullOrWhiteSpace(status.Artist) ? string.Empty : $" — {status.Artist}";
            return $"{baseMsg} Ora: **{status.Title}**{artistPart}.";
        }

        return baseMsg;
    }

    private static (int? Volume, bool? IsMuted, bool Ok) TryReadCoreAudioVolume()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? endpoint = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            int hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device);
            if (hr != 0 || device is null)
            {
                return (null, null, false);
            }

            Guid iid = typeof(IAudioEndpointVolume).GUID;
            hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object obj);
            if (hr != 0 || obj is not IAudioEndpointVolume vol)
            {
                return (null, null, false);
            }

            endpoint = vol;
            if (endpoint.GetMasterVolumeLevelScalar(out float scalar) != 0)
            {
                return (null, null, false);
            }

            _ = endpoint.GetMute(out bool muted);
            int percent = Math.Clamp((int)Math.Round(scalar * 100f), 0, 100);
            return (percent, muted, true);
        }
        catch
        {
            return (null, null, false);
        }
        finally
        {
            if (endpoint is not null) Marshal.ReleaseComObject(endpoint);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    private static bool TryExecuteCoreAudio(OsMediaAction action, int? volumePercent, int volumeStep, out int newVolume, out bool newMuted)
    {
        newVolume = 0;
        newMuted = false;

        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? endpoint = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            int hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device);
            if (hr != 0 || device is null)
            {
                return false;
            }

            Guid iid = typeof(IAudioEndpointVolume).GUID;
            hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out object obj);
            if (hr != 0 || obj is not IAudioEndpointVolume vol)
            {
                return false;
            }

            endpoint = vol;
            if (endpoint.GetMasterVolumeLevelScalar(out float currentScalar) != 0)
            {
                return false;
            }

            _ = endpoint.GetMute(out bool currentMuted);
            int currentPct = Math.Clamp((int)Math.Round(currentScalar * 100f), 0, 100);
            Guid ctx = Guid.Empty;

            switch (action)
            {
                case OsMediaAction.SetVolume:
                    int targetPct = Math.Clamp(volumePercent ?? currentPct, 0, 100);
                    if (endpoint.SetMasterVolumeLevelScalar(targetPct / 100f, ref ctx) != 0) return false;
                    if (targetPct > 0 && currentMuted) _ = endpoint.SetMute(false, ref ctx);
                    break;

                case OsMediaAction.VolumeUp:
                    int upPct = Math.Clamp(currentPct + volumeStep, 0, 100);
                    if (endpoint.SetMasterVolumeLevelScalar(upPct / 100f, ref ctx) != 0) return false;
                    if (currentMuted) _ = endpoint.SetMute(false, ref ctx);
                    break;

                case OsMediaAction.VolumeDown:
                    int downPct = Math.Clamp(currentPct - volumeStep, 0, 100);
                    if (endpoint.SetMasterVolumeLevelScalar(downPct / 100f, ref ctx) != 0) return false;
                    break;

                case OsMediaAction.Mute:
                    if (endpoint.SetMute(true, ref ctx) != 0) return false;
                    break;

                case OsMediaAction.Unmute:
                    if (endpoint.SetMute(false, ref ctx) != 0) return false;
                    break;

                case OsMediaAction.ToggleMute:
                    if (endpoint.SetMute(!currentMuted, ref ctx) != 0) return false;
                    break;
            }

            _ = endpoint.GetMasterVolumeLevelScalar(out float afterScalar);
            _ = endpoint.GetMute(out bool afterMuted);
            newVolume = Math.Clamp((int)Math.Round(afterScalar * 100f), 0, 100);
            newMuted = afterMuted;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (endpoint is not null) Marshal.ReleaseComObject(endpoint);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (enumerator is not null) Marshal.ReleaseComObject(enumerator);
        }
    }

    // -------------------------------------------------------------------------
    // Official Windows Core Audio COM interfaces (mmdeviceapi.h / endpointvolume.h)
    // -------------------------------------------------------------------------
    private const uint ClsCtxAll = 23;

    private enum EDataFlow
    {
        eRender = 0,
        eCapture = 1,
        eAll = 2
    }

    private enum ERole
    {
        eConsole = 0,
        eMultimedia = 1,
        eCommunications = 2
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IntPtr ppDevices);
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr pNotify);
        int UnregisterControlChangeNotify(IntPtr pNotify);
        int GetChannelCount(out uint pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    private static class NativeMediaWin32
    {
        public const ushort VK_VOLUME_MUTE = 0xAD;
        public const ushort VK_VOLUME_DOWN = 0xAE;
        public const ushort VK_VOLUME_UP = 0xAF;
        public const ushort VK_MEDIA_NEXT_TRACK = 0xB0;
        public const ushort VK_MEDIA_PREV_TRACK = 0xB1;
        public const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx, dy;
            public uint mouseData, dwFlags, time;
            public nint dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk, wScan;
            public uint dwFlags, time;
            public nint dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL, wParamH;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        public static bool SendMediaVirtualKey(ushort vk)
        {
            var inputs = new INPUT[2];
            inputs[0] = new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion { ki = new KEYBDINPUT { wVk = vk } }
            };
            inputs[1] = new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = KEYEVENTF_KEYUP } }
            };
            return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
        }
    }
}
