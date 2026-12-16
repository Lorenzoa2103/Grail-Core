using System.Runtime.InteropServices;
using GeminiForWindows.Core.Voice;

namespace GeminiForWindows.Tools.Audio;

/// <summary>
/// Opt-in Windows microphone capture (PCM 16 kHz, 16-bit mono) via Win32 winmm waveIn with CALLBACK_EVENT.
/// Never opens the microphone until Start() is explicitly called, and releases it immediately on Stop().
/// </summary>
public sealed class WindowsMicrophoneInput : IAudioInputDevice
{
    private const int BufferCount = 4;
    private const int BufferDurationMs = 100;
    private const int BufferSizeBytes = (VoiceAudioFormat.InputSampleRate * (VoiceAudioFormat.BitsPerSample / 8) * VoiceAudioFormat.Channels * BufferDurationMs) / 1000;

    private readonly Lock _gate = new();
    private nint _hWaveIn;
    private AutoResetEvent? _dataEvent;
    private ManualResetEventSlim? _stopEvent;
    private Thread? _captureThread;
    private BufferSlot[]? _buffers;
    private volatile bool _isCapturing;
    private bool _disposed;

    public bool IsCapturing => _isCapturing;

    public event EventHandler<ReadOnlyMemory<byte>>? AudioChunkAvailable;

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isCapturing)
            {
                return;
            }

            if (WinMmAudioNative.waveInGetNumDevs() == 0)
            {
                throw new InvalidOperationException("Nessun microfono disponibile su Windows.");
            }

            var dataEvent = new AutoResetEvent(false);
            var stopEvent = new ManualResetEventSlim(false);
            var format = WinMmAudioNative.WaveFormatEx.CreatePcm(
                VoiceAudioFormat.InputSampleRate,
                VoiceAudioFormat.BitsPerSample,
                VoiceAudioFormat.Channels);

            uint openResult = WinMmAudioNative.waveInOpen(
                out nint hWaveIn,
                WinMmAudioNative.WaveMapper,
                ref format,
                dataEvent.SafeWaitHandle.DangerousGetHandle(),
                0,
                WinMmAudioNative.CallbackEvent);

            if (openResult != WinMmAudioNative.MmSysErrNoError)
            {
                dataEvent.Dispose();
                stopEvent.Dispose();
                throw new InvalidOperationException($"Impossibile aprire il microfono Windows (codice winmm {openResult}).");
            }

            var buffers = new BufferSlot[BufferCount];
            uint hdrSize = (uint)Marshal.SizeOf<WinMmAudioNative.WaveHdr>();

            try
            {
                for (int i = 0; i < BufferCount; i++)
                {
                    nint dataPtr = Marshal.AllocHGlobal(BufferSizeBytes);
                    nint hdrPtr = Marshal.AllocHGlobal((int)hdrSize);
                    var hdr = new WinMmAudioNative.WaveHdr
                    {
                        LpData = dataPtr,
                        DwBufferLength = BufferSizeBytes
                    };
                    Marshal.StructureToPtr(hdr, hdrPtr, fDeleteOld: false);
                    buffers[i] = new BufferSlot(hdrPtr, dataPtr);

                    uint prep = WinMmAudioNative.waveInPrepareHeader(hWaveIn, hdrPtr, hdrSize);
                    if (prep != WinMmAudioNative.MmSysErrNoError)
                    {
                        throw new InvalidOperationException($"Errore preparazione buffer microfono (winmm {prep}).");
                    }

                    uint add = WinMmAudioNative.waveInAddBuffer(hWaveIn, hdrPtr, hdrSize);
                    if (add != WinMmAudioNative.MmSysErrNoError)
                    {
                        throw new InvalidOperationException($"Errore accodamento buffer microfono (winmm {add}).");
                    }
                }

                uint startResult = WinMmAudioNative.waveInStart(hWaveIn);
                if (startResult != WinMmAudioNative.MmSysErrNoError)
                {
                    throw new InvalidOperationException($"Impossibile avviare la registrazione microfono (winmm {startResult}).");
                }

                _hWaveIn = hWaveIn;
                _dataEvent = dataEvent;
                _stopEvent = stopEvent;
                _buffers = buffers;
                _isCapturing = true;

                _captureThread = new Thread(() => CaptureLoop(hWaveIn, buffers, dataEvent, stopEvent, hdrSize))
                {
                    IsBackground = true,
                    Name = "GeminiForWindows.MicCapture"
                };
                _captureThread.Start();
            }
            catch
            {
                _ = WinMmAudioNative.waveInReset(hWaveIn);
                ReleaseBuffers(hWaveIn, buffers, hdrSize);
                _ = WinMmAudioNative.waveInClose(hWaveIn);
                dataEvent.Dispose();
                stopEvent.Dispose();
                throw;
            }
        }
    }

    public void Stop()
    {
        nint hWaveIn;
        AutoResetEvent? dataEvent;
        ManualResetEventSlim? stopEvent;
        Thread? thread;
        BufferSlot[]? buffers;

        lock (_gate)
        {
            if (!_isCapturing && _hWaveIn == 0)
            {
                return;
            }

            _isCapturing = false;
            hWaveIn = _hWaveIn;
            dataEvent = _dataEvent;
            stopEvent = _stopEvent;
            thread = _captureThread;
            buffers = _buffers;

            _hWaveIn = 0;
            _dataEvent = null;
            _stopEvent = null;
            _captureThread = null;
            _buffers = null;
        }

        stopEvent?.Set();
        if (hWaveIn != 0)
        {
            _ = WinMmAudioNative.waveInStop(hWaveIn);
            _ = WinMmAudioNative.waveInReset(hWaveIn);
        }

        if (thread is not null && thread != Thread.CurrentThread)
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }

        if (hWaveIn != 0)
        {
            uint hdrSize = (uint)Marshal.SizeOf<WinMmAudioNative.WaveHdr>();
            if (buffers is not null)
            {
                ReleaseBuffers(hWaveIn, buffers, hdrSize);
            }

            _ = WinMmAudioNative.waveInClose(hWaveIn);
        }

        dataEvent?.Dispose();
        stopEvent?.Dispose();
    }

    private void CaptureLoop(
        nint hWaveIn,
        BufferSlot[] buffers,
        AutoResetEvent dataEvent,
        ManualResetEventSlim stopEvent,
        uint hdrSize)
    {
        WaitHandle[] handles = [dataEvent, stopEvent.WaitHandle];

        while (!stopEvent.IsSet)
        {
            int signaled = WaitHandle.WaitAny(handles);
            if (signaled != 0 || stopEvent.IsSet || !_isCapturing)
            {
                break;
            }

            foreach (BufferSlot slot in buffers)
            {
                if (stopEvent.IsSet || !_isCapturing)
                {
                    break;
                }

                WinMmAudioNative.WaveHdr hdr = Marshal.PtrToStructure<WinMmAudioNative.WaveHdr>(slot.HeaderPtr);
                if ((hdr.DwFlags & WinMmAudioNative.WhdrDone) == 0)
                {
                    continue;
                }

                if (hdr.DwBytesRecorded > 0 && hdr.DwBytesRecorded <= BufferSizeBytes)
                {
                    byte[] pcmCopy = new byte[hdr.DwBytesRecorded];
                    Marshal.Copy(slot.DataPtr, pcmCopy, 0, (int)hdr.DwBytesRecorded);
                    AudioChunkAvailable?.Invoke(this, pcmCopy);
                }

                if (!stopEvent.IsSet && _isCapturing)
                {
                    _ = WinMmAudioNative.waveInAddBuffer(hWaveIn, slot.HeaderPtr, hdrSize);
                }
            }
        }
    }

    private static void ReleaseBuffers(nint hWaveIn, BufferSlot[] buffers, uint hdrSize)
    {
        foreach (BufferSlot slot in buffers)
        {
            if (slot.HeaderPtr != 0)
            {
                _ = WinMmAudioNative.waveInUnprepareHeader(hWaveIn, slot.HeaderPtr, hdrSize);
                Marshal.FreeHGlobal(slot.HeaderPtr);
            }

            if (slot.DataPtr != 0)
            {
                Marshal.FreeHGlobal(slot.DataPtr);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }

    private readonly record struct BufferSlot(nint HeaderPtr, nint DataPtr);
}

