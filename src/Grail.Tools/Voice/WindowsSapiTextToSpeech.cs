using System.Globalization;
using System.Speech.Synthesis;
using System.Text.RegularExpressions;
using Grail.Core.Voice;

namespace Grail.Tools.Voice;

/// <summary>
/// Free, offline Windows SAPI text-to-speech engine. Prefers an Italian voice (e.g. Microsoft Elsa Desktop)
/// when installed, strips basic markdown for natural reading, and supports instant cancellation.
/// </summary>
public sealed partial class WindowsSapiTextToSpeech : ITextToSpeechEngine
{
    private const int MaxSpokenChars = 1200;

    private readonly Lock _gate = new();
    private readonly SpeechSynthesizer _synthesizer = new();
    private bool _disposed;

    public bool IsSpeaking => !_disposed && _synthesizer.State == SynthesizerState.Speaking;

    public WindowsSapiTextToSpeech()
    {
        try
        {
            _synthesizer.SetOutputToDefaultAudioDevice();
            InstalledVoice? italian = _synthesizer.GetInstalledVoices()
                .FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName.Equals("it", StringComparison.OrdinalIgnoreCase));
            if (italian is not null)
            {
                _synthesizer.SelectVoice(italian.VoiceInfo.Name);
            }
            else
            {
                _synthesizer.SelectVoiceByHints(VoiceGender.NotSet, VoiceAge.NotSet, 0, CultureInfo.CurrentUICulture);
            }
        }
        catch
        {
            // Keep default system voice.
        }
    }

    public Task SpeakAsync(string text, CancellationToken cancellationToken)
    {
        if (_disposed || string.IsNullOrWhiteSpace(text) || cancellationToken.IsCancellationRequested)
        {
            return Task.CompletedTask;
        }

        string clean = CleanForSpeech(text);
        if (string.IsNullOrWhiteSpace(clean))
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Prompt? prompt = null;

        void OnCompleted(object? sender, SpeakCompletedEventArgs e)
        {
            if (prompt is not null && !ReferenceEquals(e.Prompt, prompt))
            {
                return;
            }

            _synthesizer.SpeakCompleted -= OnCompleted;
            if (e.Cancelled)
            {
                tcs.TrySetCanceled(cancellationToken);
            }
            else if (e.Error is not null)
            {
                tcs.TrySetException(e.Error);
            }
            else
            {
                tcs.TrySetResult();
            }
        }

        CancellationTokenRegistration reg = cancellationToken.Register(Stop);

        lock (_gate)
        {
            if (_disposed || cancellationToken.IsCancellationRequested)
            {
                reg.Dispose();
                return Task.CompletedTask;
            }

            _synthesizer.SpeakAsyncCancelAll();
            _synthesizer.SpeakCompleted += OnCompleted;
            prompt = _synthesizer.SpeakAsync(clean);
        }

        return tcs.Task.ContinueWith(
            t =>
            {
                reg.Dispose();
                t.GetAwaiter().GetResult();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                _synthesizer.SpeakAsyncCancelAll();
            }
            catch
            {
                // Ignore.
            }
        }
    }

    public static string CleanForSpeech(string markdown)
    {
        string text = CodeBlockRegex().Replace(markdown, " blocco di codice ");
        text = MarkdownLinkRegex().Replace(text, "$1");
        text = MarkdownSymbolsRegex().Replace(text, " ");
        text = WhitespaceRegex().Replace(text, " ").Trim();
        if (text.Length > MaxSpokenChars)
        {
            text = text[..MaxSpokenChars].TrimEnd() + ".";
        }

        return text;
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
            try { _synthesizer.SpeakAsyncCancelAll(); } catch { /* ignore */ }
            _synthesizer.Dispose();
        }
    }

    [GeneratedRegex(@"```[\s\S]*?```", RegexOptions.Compiled)]
    private static partial Regex CodeBlockRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^\)]+\)", RegexOptions.Compiled)]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"[#*_`~>|]", RegexOptions.Compiled)]
    private static partial Regex MarkdownSymbolsRegex();

    [GeneratedRegex(@"\s+", RegexOptions.Compiled)]
    private static partial Regex WhitespaceRegex();
}
