using System.Globalization;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using Grail.Core.Voice;

namespace Grail.Tools.Voice;

/// <summary>
/// Free, offline Windows SAPI wake-word engine using <see cref="SpeechRecognitionEngine"/>
/// with a restricted grammar for "Hey Grail". Feeds directly from PCM chunks without opening the mic twice.
/// </summary>
public sealed class WindowsSapiWakeWordEngine : IWakeWordEngine
{
    private readonly Lock _gate = new();
    private readonly string _phrase;
    private readonly RecognizerInfo? _recognizerInfo;
    private SpeechRecognitionEngine? _engine;
    private BlockingPcmStream? _stream;
    private double _pendingConfidence;
    private bool _hasPendingMatch;
    private bool _disposed;

    public WakeWordEngineKind Kind => WakeWordEngineKind.WindowsSapi;
    public string EngineName => "Windows SAPI (locale offline)";
    public bool IsAvailable => _recognizerInfo is not null;
    public string AvailabilityNote { get; }

    public WindowsSapiWakeWordEngine(string phrase = VoiceReadySettings.DefaultWakeWordPhrase)
    {
        _phrase = string.IsNullOrWhiteSpace(phrase) ? VoiceReadySettings.DefaultWakeWordPhrase : phrase.Trim();
        _recognizerInfo = FindBestRecognizer();
        AvailabilityNote = _recognizerInfo is not null
            ? $"Pronto ({_recognizerInfo.Culture.Name}, 100% offline su Windows)."
            : "Nessun motore di riconoscimento vocale desktop installato in Windows.";
    }

    public WakeWordDetectionResult ProcessAudioChunk(ReadOnlySpan<byte> pcm16kMono, double threshold)
    {
        if (!IsAvailable || pcm16kMono.IsEmpty)
        {
            return WakeWordDetectionResult.None(EngineName);
        }

        lock (_gate)
        {
            if (_disposed || !EnsureStartedLocked())
            {
                return WakeWordDetectionResult.None(EngineName);
            }

            _stream!.Enqueue(pcm16kMono);

            if (_hasPendingMatch)
            {
                double confidence = _pendingConfidence;
                _hasPendingMatch = false;
                _pendingConfidence = 0.0;
                return new WakeWordDetectionResult(confidence >= threshold, confidence, EngineName);
            }

            return WakeWordDetectionResult.None(EngineName);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _hasPendingMatch = false;
            _pendingConfidence = 0.0;
            _stream?.Clear();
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
            StopLocked();
        }
    }

    private bool EnsureStartedLocked()
    {
        if (_engine is not null)
        {
            return true;
        }

        if (_recognizerInfo is null)
        {
            return false;
        }

        try
        {
            var stream = new BlockingPcmStream();
            var engine = new SpeechRecognitionEngine(_recognizerInfo.Id);

            var choices = new Choices(_phrase, "hey grail", "grail");
            var builder = new GrammarBuilder(choices) { Culture = _recognizerInfo.Culture };
            engine.LoadGrammar(new Grammar(builder));

            var format = new SpeechAudioFormatInfo(
                VoiceAudioFormat.InputSampleRate,
                AudioBitsPerSample.Sixteen,
                AudioChannel.Mono);
            engine.SetInputToAudioStream(stream, format);
            engine.SpeechRecognized += OnSpeechRecognized;
            engine.RecognizeAsync(RecognizeMode.Multiple);

            _stream = stream;
            _engine = engine;
            return true;
        }
        catch
        {
            StopLocked();
            return false;
        }
    }

    private void OnSpeechRecognized(object? sender, SpeechRecognizedEventArgs e)
    {
        if (e.Result is null)
        {
            return;
        }

        string text = e.Result.Text?.Trim() ?? string.Empty;
        if (text.Contains("grail", StringComparison.OrdinalIgnoreCase))
        {
            lock (_gate)
            {
                _pendingConfidence = Math.Max(_pendingConfidence, e.Result.Confidence);
                _hasPendingMatch = true;
            }
        }
    }

    private void StopLocked()
    {
        if (_engine is not null)
        {
            _engine.SpeechRecognized -= OnSpeechRecognized;
            try { _engine.RecognizeAsyncCancel(); } catch { /* ignore */ }
            _engine.Dispose();
            _engine = null;
        }

        _stream?.Dispose();
        _stream = null;
    }

    private static RecognizerInfo? FindBestRecognizer()
    {
        try
        {
            IReadOnlyCollection<RecognizerInfo> installed = SpeechRecognitionEngine.InstalledRecognizers();
            // "Hey Grail" is pronounced in English; prefer en-US/en-* first, then it-IT, then first available.
            return installed.FirstOrDefault(r => r.Culture.Equals(CultureInfo.GetCultureInfo("en-US")))
                ?? installed.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName.Equals("en", StringComparison.OrdinalIgnoreCase))
                ?? installed.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName.Equals("it", StringComparison.OrdinalIgnoreCase))
                ?? installed.FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }
}
