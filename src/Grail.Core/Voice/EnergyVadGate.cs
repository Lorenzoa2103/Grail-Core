using System.Buffers.Binary;

namespace Grail.Core.Voice;

/// <summary>
/// Zero-allocation RMS voice-activity gate for 16-bit signed PCM mono audio.
/// Used locally to skip wake-word inference on silence (keeping CPU low) and detect command silence timeout.
/// </summary>
public static class EnergyVadGate
{
    public const double DefaultSpeechRmsThreshold = 0.015;

    public static double ComputeRmsNormalized(ReadOnlySpan<byte> pcm16Mono)
    {
        int sampleCount = pcm16Mono.Length / 2;
        if (sampleCount == 0)
        {
            return 0.0;
        }

        double sumSquares = 0.0;
        for (int i = 0; i < sampleCount * 2; i += 2)
        {
            short sample = BinaryPrimitives.ReadInt16LittleEndian(pcm16Mono.Slice(i, 2));
            double normalized = sample / 32768.0;
            sumSquares += normalized * normalized;
        }

        return Math.Sqrt(sumSquares / sampleCount);
    }

    public static bool IsSpeech(ReadOnlySpan<byte> pcm16Mono, double threshold = DefaultSpeechRmsThreshold) =>
        ComputeRmsNormalized(pcm16Mono) >= threshold;
}
