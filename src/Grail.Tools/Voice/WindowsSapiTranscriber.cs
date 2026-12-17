using System.Globalization;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Text;
using Grail.Core.Voice;

namespace Grail.Tools.Voice;

/// <summary>
/// Free, offline local speech-to-text transcriber backed by Windows SAPI <see cref="SpeechRecognitionEngine"/>.
/// Processes PCM 16 kHz, 16-bit mono entirely in memory; no audio leaves the PC or is saved to disk.
/// </summary>
public sealed class WindowsSapiTranscriber : ILocalSpeechTranscriber
{
    private readonly RecognizerInfo? _recognizerInfo;

    public string EngineName => _recognizerInfo is not null
        ? $"Windows SAPI ({_recognizerInfo.Culture.Name}, locale)"
        : "Windows SAPI (non installato)";

    public bool IsAvailable => _recognizerInfo is not null;

    public string AvailabilityNote => _recognizerInfo is not null
        ? $"Trascrizione locale offline pronta ({_recognizerInfo.Culture.Name})."
        : "Nessun pacchetto di riconoscimento vocale desktop Windows installato.";

    public WindowsSapiTranscriber()
    {
        _recognizerInfo = FindBestRecognizer();
    }

    public Task<VoiceCommandTranscriptResult> TranscribeAsync(ReadOnlyMemory<byte> pcm16kMono, CancellationToken cancellationToken)
    {
        if (!IsAvailable || _recognizerInfo is null)
        {
            return Task.FromResult(new VoiceCommandTranscriptResult(false, string.Empty, EngineName, AvailabilityNote));
        }

        if (pcm16kMono.IsEmpty)
        {
            return Task.FromResult(new VoiceCommandTranscriptResult(false, string.Empty, EngineName, "Audio vuoto."));
        }

        byte[] copy = pcm16kMono.ToArray();
        return Task.Run(() =>
        {
            try
            {
                using var ms = new MemoryStream(copy, writable: false);
                using var engine = new SpeechRecognitionEngine(_recognizerInfo.Id);
                engine.LoadGrammar(new DictationGrammar());

                var format = new SpeechAudioFormatInfo(
                    VoiceAudioFormat.InputSampleRate,
                    AudioBitsPerSample.Sixteen,
                    AudioChannel.Mono);
                engine.SetInputToAudioStream(ms, format);

                var sb = new StringBuilder();
                while (!cancellationToken.IsCancellationRequested)
                {
                    RecognitionResult? result = engine.Recognize(TimeSpan.FromSeconds(5));
                    if (result is null)
                    {
                        break;
                    }

                    if (!string.IsNullOrWhiteSpace(result.Text))
                    {
                        if (sb.Length > 0)
                        {
                            sb.Append(' ');
                        }

                        sb.Append(result.Text.Trim());
                    }
                }

                string transcript = sb.ToString().Trim();
                return string.IsNullOrWhiteSpace(transcript)
                    ? new VoiceCommandTranscriptResult(false, string.Empty, EngineName, "Nessuna parola riconosciuta.")
                    : new VoiceCommandTranscriptResult(true, transcript, EngineName);
            }
            catch (Exception ex)
            {
                return new VoiceCommandTranscriptResult(false, string.Empty, EngineName, $"Errore trascrizione locale: {ex.Message}");
            }
            finally
            {
                Array.Clear(copy);
            }
        }, cancellationToken);
    }

    public void Dispose() { }

    private static RecognizerInfo? FindBestRecognizer()
    {
        try
        {
            IReadOnlyCollection<RecognizerInfo> installed = SpeechRecognitionEngine.InstalledRecognizers();
            return installed.FirstOrDefault(r => r.Culture.TwoLetterISOLanguageName.Equals("it", StringComparison.OrdinalIgnoreCase))
                ?? installed.FirstOrDefault(r => r.Culture.Equals(CultureInfo.GetCultureInfo("en-US")))
                ?? installed.FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }
}
