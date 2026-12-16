using System.Runtime.InteropServices;
using GeminiForWindows.Core.Voice;

namespace GeminiForWindows.Tools.Audio;

/// <summary>
/// Windows PCM audio playback (24 kHz, 16-bit mono) via Win32 winmm waveOut with immediate Clear() on barge-in or Kill Switch.
/// </summary>
public sealed class WindowsPcmAudioOutput : IAudioOutputDevice
{
    private readonly Lock _gate = new();
    private readonly Queue<PendingBuffer> _activeBuffers = new();
    private nint _hWaveOut;
    private bool _disposed;

    public void EnqueuePcm(ReadOnlySpan<byte> pcmBytes)
    {
        if (pcmBytes.IsEmpty)
        {
            return;
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureOpened();
            ReclaimCompletedBuffersLocked();

            uint hdrSize = (uint)Marshal.SizeOf<WinMmAudioNative.WaveHdr>();
            nint dataPtr = Marshal.AllocHGlobal(pcmBytes.Length);
            nint hdrPtr = Marshal.AllocHGlobal((int)hdrSize);

            try
            {
                byte[] managedCopy = pcmBytes.ToArray();
                Marshal.Copy(managedCopy, 0, dataPtr, managedCopy.Length);

                var hdr = new WinMmAudioNative.WaveHdr
                {
                    LpData = dataPtr,
                    DwBufferLength = (uint)managedCopy.Length
                };
                Marshal.StructureToPtr(hdr, hdrPtr, fDeleteOld: false);

                uint prep = WinMmAudioNative.waveOutPrepareHeader(_hWaveOut, hdrPtr, hdrSize);
                if (prep != WinMmAudioNative.MmSysErrNoError)
                {
                    throw new InvalidOperationException($"Errore preparazione buffer audio in uscita (winmm {prep}).");
                }

                uint write = WinMmAudioNative.waveOutWrite(_hWaveOut, hdrPtr, hdrSize);
                if (write != WinMmAudioNative.MmSysErrNoError)
                {
                    _ = WinMmAudioNative.waveOutUnprepareHeader(_hWaveOut, hdrPtr, hdrSize);
                    throw new InvalidOperationException($"Errore riproduzione audio in uscita (winmm {write}).");
                }

                _activeBuffers.Enqueue(new PendingBuffer(hdrPtr, dataPtr));
            }
            catch
            {
                Marshal.FreeHGlobal(hdrPtr);
                Marshal.FreeHGlobal(dataPtr);
                throw;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            if (_hWaveOut == 0)
            {
                return;
            }

            _ = WinMmAudioNative.waveOutReset(_hWaveOut);
            FreeAllBuffersLocked();
        }
    }

    private void EnsureOpened()
    {
        if (_hWaveOut != 0)
        {
            return;
        }

        if (WinMmAudioNative.waveOutGetNumDevs() == 0)
        {
            throw new InvalidOperationException("Nessun dispositivo di riproduzione audio disponibile su Windows.");
        }

        var format = WinMmAudioNative.WaveFormatEx.CreatePcm(
            VoiceAudioFormat.OutputSampleRate,
            VoiceAudioFormat.BitsPerSample,
            VoiceAudioFormat.Channels);

        uint openResult = WinMmAudioNative.waveOutOpen(
            out nint hWaveOut,
            WinMmAudioNative.WaveMapper,
            ref format,
            0,
            0,
            0);

        if (openResult != WinMmAudioNative.MmSysErrNoError)
        {
            throw new InvalidOperationException($"Impossibile aprire l'uscita audio Windows (winmm {openResult}).");
        }

        _hWaveOut = hWaveOut;
    }

    private void ReclaimCompletedBuffersLocked()
    {
        uint hdrSize = (uint)Marshal.SizeOf<WinMmAudioNative.WaveHdr>();
        while (_activeBuffers.Count > 0)
        {
            PendingBuffer head = _activeBuffers.Peek();
            WinMmAudioNative.WaveHdr hdr = Marshal.PtrToStructure<WinMmAudioNative.WaveHdr>(head.HeaderPtr);
            if ((hdr.DwFlags & WinMmAudioNative.WhdrDone) == 0)
            {
                break;
            }

            _activeBuffers.Dequeue();
            _ = WinMmAudioNative.waveOutUnprepareHeader(_hWaveOut, head.HeaderPtr, hdrSize);
            Marshal.FreeHGlobal(head.HeaderPtr);
            Marshal.FreeHGlobal(head.DataPtr);
        }
    }

    private void FreeAllBuffersLocked()
    {
        uint hdrSize = (uint)Marshal.SizeOf<WinMmAudioNative.WaveHdr>();
        while (_activeBuffers.Count > 0)
        {
            PendingBuffer buf = _activeBuffers.Dequeue();
            _ = WinMmAudioNative.waveOutUnprepareHeader(_hWaveOut, buf.HeaderPtr, hdrSize);
            Marshal.FreeHGlobal(buf.HeaderPtr);
            Marshal.FreeHGlobal(buf.DataPtr);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_hWaveOut != 0)
            {
                _ = WinMmAudioNative.waveOutReset(_hWaveOut);
                FreeAllBuffersLocked();
                _ = WinMmAudioNative.waveOutClose(_hWaveOut);
                _hWaveOut = 0;
            }
        }
    }

    private readonly record struct PendingBuffer(nint HeaderPtr, nint DataPtr);
}

