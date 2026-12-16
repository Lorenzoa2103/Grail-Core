using System.Runtime.InteropServices;

namespace GeminiForWindows.Tools.Audio;

internal static class WinMmAudioNative
{
    public const uint WaveMapper = unchecked((uint)-1);
    public const ushort WaveFormatPcm = 1;
    public const uint CallbackEvent = 0x00050000;
    public const uint WhdrDone = 0x00000001;
    public const uint WhdrPrepared = 0x00000002;
    public const uint MmSysErrNoError = 0;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    public struct WaveFormatEx
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort CbSize;

        public static WaveFormatEx CreatePcm(int sampleRate, int bitsPerSample, int channels)
        {
            ushort blockAlign = (ushort)(channels * (bitsPerSample / 8));
            return new WaveFormatEx
            {
                FormatTag = WaveFormatPcm,
                Channels = (ushort)channels,
                SamplesPerSec = (uint)sampleRate,
                AvgBytesPerSec = (uint)(sampleRate * blockAlign),
                BlockAlign = blockAlign,
                BitsPerSample = (ushort)bitsPerSample,
                CbSize = 0
            };
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WaveHdr
    {
        public nint LpData;
        public uint DwBufferLength;
        public uint DwBytesRecorded;
        public nint DwUser;
        public uint DwFlags;
        public uint DwLoops;
        public nint LpNext;
        public nint Reserved;
    }

    [DllImport("winmm.dll")]
    public static extern uint waveInGetNumDevs();

    [DllImport("winmm.dll")]
    public static extern uint waveInOpen(
        out nint hWaveIn,
        uint uDeviceId,
        ref WaveFormatEx lpFormat,
        nint dwCallback,
        nint dwInstance,
        uint fdwOpen);

    [DllImport("winmm.dll")]
    public static extern uint waveInPrepareHeader(nint hWaveIn, nint lpWaveInHdr, uint uSize);

    [DllImport("winmm.dll")]
    public static extern uint waveInUnprepareHeader(nint hWaveIn, nint lpWaveInHdr, uint uSize);

    [DllImport("winmm.dll")]
    public static extern uint waveInAddBuffer(nint hWaveIn, nint lpWaveInHdr, uint uSize);

    [DllImport("winmm.dll")]
    public static extern uint waveInStart(nint hWaveIn);

    [DllImport("winmm.dll")]
    public static extern uint waveInStop(nint hWaveIn);

    [DllImport("winmm.dll")]
    public static extern uint waveInReset(nint hWaveIn);

    [DllImport("winmm.dll")]
    public static extern uint waveInClose(nint hWaveIn);

    [DllImport("winmm.dll")]
    public static extern uint waveOutGetNumDevs();

    [DllImport("winmm.dll")]
    public static extern uint waveOutOpen(
        out nint hWaveOut,
        uint uDeviceId,
        ref WaveFormatEx lpFormat,
        nint dwCallback,
        nint dwInstance,
        uint fdwOpen);

    [DllImport("winmm.dll")]
    public static extern uint waveOutPrepareHeader(nint hWaveOut, nint lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll")]
    public static extern uint waveOutUnprepareHeader(nint hWaveOut, nint lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll")]
    public static extern uint waveOutWrite(nint hWaveOut, nint lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll")]
    public static extern uint waveOutReset(nint hWaveOut);

    [DllImport("winmm.dll")]
    public static extern uint waveOutClose(nint hWaveOut);
}

