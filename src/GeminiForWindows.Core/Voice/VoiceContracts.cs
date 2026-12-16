namespace GeminiForWindows.Core.Voice;

public static class VoiceAudioFormat
{
    public const int InputSampleRate = 16000;
    public const int OutputSampleRate = 24000;
    public const int BitsPerSample = 16;
    public const int Channels = 1;
    public const string InputMimeType = "audio/pcm;rate=16000";
}

public enum VoiceSessionState
{
    Idle,
    Connecting,
    Listening,
    Stopped,
    Error
}

public sealed record VoiceSessionStartResult(
    bool IsSuccess,
    string? SessionId,
    string Model,
    string Message);

public sealed record VoiceStateSnapshot(
    VoiceSessionState State,
    bool IsMicrophoneActive,
    string StatusMessage);

public interface IAudioInputDevice : IDisposable
{
    bool IsCapturing { get; }
    event EventHandler<ReadOnlyMemory<byte>>? AudioChunkAvailable;
    void Start();
    void Stop();
}

public interface IAudioOutputDevice : IDisposable
{
    void EnqueuePcm(ReadOnlySpan<byte> pcmBytes);
    void Clear();
}

public interface IGeminiLiveTransport : IAsyncDisposable
{
    Task ConnectAsync(Uri endpoint, string apiKey, CancellationToken cancellationToken);
    Task SendTextAsync(string json, CancellationToken cancellationToken);
    Task<string?> ReceiveTextAsync(CancellationToken cancellationToken);
    Task CloseAsync(CancellationToken cancellationToken);
}

