using System.Text.Json.Serialization;

namespace Grail.Core.Voice;

public enum VoiceReadyState
{
    Off,
    WakeListening,
    CommandListening,
    Processing,
    Speaking,
    Muted,
    BlockedByKillSwitch,
    Error
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WakeWordEngineKind
{
    Auto,
    OpenWakeWord,
    WindowsSapi
}

public sealed record VoiceReadySettings(
    [property: JsonPropertyName("wakeWordEnabled")] bool WakeWordEnabled = false,
    [property: JsonPropertyName("wakeWordPhrase")] string WakeWordPhrase = "Hey Grail",
    [property: JsonPropertyName("preferredEngine")] WakeWordEngineKind PreferredEngine = WakeWordEngineKind.Auto,
    [property: JsonPropertyName("sensitivity")] double Sensitivity = 0.50,
    [property: JsonPropertyName("voiceChatModeEnabled")] bool VoiceChatModeEnabled = false,
    [property: JsonPropertyName("saveAudioRecordings")] bool SaveAudioRecordings = false,
    [property: JsonPropertyName("silenceTimeoutSeconds")] int SilenceTimeoutSeconds = 6,
    [property: JsonPropertyName("openWakeWordPythonPath")] string? OpenWakeWordPythonPath = null,
    [property: JsonPropertyName("openWakeWordModelPath")] string? OpenWakeWordModelPath = null)
{
    public const string DefaultWakeWordPhrase = "Hey Grail";
    public const double MinSensitivity = 0.10;
    public const double MaxSensitivity = 0.95;
    public const int MinSilenceTimeoutSeconds = 2;
    public const int MaxSilenceTimeoutSeconds = 20;

    public static VoiceReadySettings Default { get; } = new();

    /// <summary>
    /// Converts user-facing sensitivity (higher = easier to trigger) into a detection score threshold.
    /// </summary>
    public double DetectionThreshold => Math.Clamp(1.0 - Math.Clamp(Sensitivity, MinSensitivity, MaxSensitivity), 0.05, 0.90);

    public VoiceReadySettings Normalize()
    {
        string phrase = string.IsNullOrWhiteSpace(WakeWordPhrase)
            ? DefaultWakeWordPhrase
            : WakeWordPhrase.Trim();

        if (phrase.Length > 48)
        {
            phrase = phrase[..48].Trim();
        }

        double sensitivity = double.IsFinite(Sensitivity)
            ? Math.Clamp(Sensitivity, MinSensitivity, MaxSensitivity)
            : Default.Sensitivity;

        int timeout = Math.Clamp(SilenceTimeoutSeconds, MinSilenceTimeoutSeconds, MaxSilenceTimeoutSeconds);
        string? pythonPath = string.IsNullOrWhiteSpace(OpenWakeWordPythonPath) ? null : OpenWakeWordPythonPath.Trim();
        string? modelPath = string.IsNullOrWhiteSpace(OpenWakeWordModelPath) ? null : OpenWakeWordModelPath.Trim();

        WakeWordEngineKind engine = Enum.IsDefined(PreferredEngine)
            ? PreferredEngine
            : WakeWordEngineKind.Auto;

        return new VoiceReadySettings(
            WakeWordEnabled: WakeWordEnabled,
            WakeWordPhrase: phrase,
            PreferredEngine: engine,
            Sensitivity: Math.Round(sensitivity, 2),
            VoiceChatModeEnabled: VoiceChatModeEnabled,
            SaveAudioRecordings: false, // Privacy guarantee: never persist raw audio recordings by default.
            SilenceTimeoutSeconds: timeout,
            OpenWakeWordPythonPath: pythonPath,
            OpenWakeWordModelPath: modelPath);
    }
}

public sealed record VoiceReadySnapshot(
    VoiceReadyState State,
    bool IsMicrophoneHardwareActive,
    bool IsWakeWordArmed,
    bool IsVoiceChatModeEnabled,
    bool IsMuted,
    bool IsSendingAudioToCloud,
    string ActiveEngineName,
    string StatusMessage,
    string BadgeText,
    string? LastTranscriptPreview = null,
    double? LastWakeConfidence = null,
    double EstimatedCpuPercent = 0.0)
{
    public bool ShowAlwaysVisibleMicBadge =>
        IsMicrophoneHardwareActive ||
        State is VoiceReadyState.WakeListening or VoiceReadyState.CommandListening or VoiceReadyState.Processing or VoiceReadyState.Speaking;

    public static string FormatBadgeText(VoiceReadyState state, string wakePhrase = VoiceReadySettings.DefaultWakeWordPhrase) =>
        state switch
        {
            VoiceReadyState.WakeListening => $"MICROFONO ATTIVO · {wakePhrase}",
            VoiceReadyState.CommandListening => "IN ASCOLTO",
            VoiceReadyState.Processing => "ELABORAZIONE",
            VoiceReadyState.Speaking => "STA PARLANDO",
            VoiceReadyState.Muted => "MUTO",
            VoiceReadyState.BlockedByKillSwitch => "VOCE BLOCCATA",
            VoiceReadyState.Error => "VOCE NON PRONTA",
            _ => "Microfono spento"
        };
}

public sealed record WakeWordDetectionResult(bool Detected, double Confidence, string EngineName)
{
    public static WakeWordDetectionResult None(string engineName, double confidence = 0.0) =>
        new(false, confidence, engineName);
}

public sealed record VoiceCommandTranscriptResult(
    bool IsSuccess,
    string Transcript,
    string EngineName,
    string? ErrorMessage = null);

public sealed record VoiceReadyAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string EventKind,
    string EngineName,
    string StateAfter,
    double Sensitivity,
    double? Confidence,
    int? DurationMs,
    bool HadTranscript,
    bool VoiceChatMode,
    string ReasonCode);

public sealed record VoiceEngineDiagnostics(
    WakeWordEngineKind Kind,
    string DisplayName,
    bool IsAvailable,
    string Note);

public interface IWakeWordEngine : IDisposable
{
    WakeWordEngineKind Kind { get; }
    string EngineName { get; }
    bool IsAvailable { get; }
    string AvailabilityNote { get; }
    WakeWordDetectionResult ProcessAudioChunk(ReadOnlySpan<byte> pcm16kMono, double threshold);
    void Reset();
    void StopWorker() => Reset();
}

public interface ILocalSpeechTranscriber : IDisposable
{
    string EngineName { get; }
    bool IsAvailable { get; }
    string AvailabilityNote { get; }
    Task<VoiceCommandTranscriptResult> TranscribeAsync(ReadOnlyMemory<byte> pcm16kMono, CancellationToken cancellationToken);
}

public interface ITextToSpeechEngine : IDisposable
{
    bool IsSpeaking { get; }
    Task SpeakAsync(string text, CancellationToken cancellationToken);
    void Stop();
}

public interface IVoiceReadyAuditSink
{
    void AppendVoiceReadyAudit(
        string eventKind,
        string engineName,
        string stateAfter,
        double sensitivity,
        double? confidence,
        int? durationMs,
        bool hadTranscript,
        bool voiceChatMode,
        string reasonCode);
}
