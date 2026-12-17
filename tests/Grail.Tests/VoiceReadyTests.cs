using System.Buffers.Binary;
using System.Diagnostics;
using Grail.Core.Policy;
using Grail.Core.Storage;
using Grail.Core.Voice;
using Grail.Tools.Voice;
using Xunit.Abstractions;

namespace Grail.Tests;

public sealed class VoiceReadyTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _tempDir;
    private readonly string _configPath;
    private readonly string _dbPath;

    public VoiceReadyTests(ITestOutputHelper output)
    {
        _output = output;
        _tempDir = Path.Combine(Path.GetTempPath(), $"grail-voice-ready-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _configPath = Path.Combine(_tempDir, "voice-ready.json");
        _dbPath = Path.Combine(_tempDir, "voice.db");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Defaults_AreOptInOff_NoMicOpened_NoRecordings_NoCloudAudio()
    {
        var store = new VoiceReadyConfigStore(_configPath);
        var mic = new FakeAudioInput();
        var wake = new FakeWakeWordEngine();
        var stt = new FakeTranscriber();
        var tts = new FakeTts();
        using var ks = new KillSwitch();

        await using var coord = new VoiceReadyCoordinator(
            store, mic, wake, stt, tts, ks,
            commandExecutor: (_, _) => Task.FromResult<string?>("ok"));

        VoiceReadySnapshot snap = coord.InitializeIfEnabled();

        Assert.False(coord.Settings.WakeWordEnabled);
        Assert.False(coord.Settings.VoiceChatModeEnabled);
        Assert.False(coord.Settings.SaveAudioRecordings);
        Assert.Equal(VoiceReadyState.Off, snap.State);
        Assert.False(mic.IsCapturing);
        Assert.Equal(0, mic.StartCount);
        Assert.False(snap.IsMicrophoneHardwareActive);
        Assert.False(snap.IsSendingAudioToCloud);
        Assert.False(snap.ShowAlwaysVisibleMicBadge);
        Assert.Equal("Microfono spento", snap.BadgeText);
    }

    [Fact]
    public void ConfigStore_RoundTripsAndNormalizesBoundsAndPrivacyFlag()
    {
        var store = new VoiceReadyConfigStore(_configPath);
        VoiceReadySettings saved = store.Save(new VoiceReadySettings(
            WakeWordEnabled: true,
            WakeWordPhrase: "   Hey Grail   ",
            PreferredEngine: WakeWordEngineKind.OpenWakeWord,
            Sensitivity: 5.0,
            VoiceChatModeEnabled: true,
            SaveAudioRecordings: true, // Must be forced back to false by privacy invariant
            SilenceTimeoutSeconds: 99));

        Assert.True(saved.WakeWordEnabled);
        Assert.Equal("Hey Grail", saved.WakeWordPhrase);
        Assert.Equal(VoiceReadySettings.MaxSensitivity, saved.Sensitivity);
        Assert.False(saved.SaveAudioRecordings);
        Assert.Equal(VoiceReadySettings.MaxSilenceTimeoutSeconds, saved.SilenceTimeoutSeconds);

        VoiceReadySettings reloaded = store.Load();
        Assert.Equal(saved, reloaded);
    }

    [Fact]
    public async Task WakeWord_NoAudioForwardedBeforeTrigger_AndSensitivityControlsThreshold()
    {
        var store = new VoiceReadyConfigStore(_configPath);
        var mic = new FakeAudioInput();
        var wake = new FakeWakeWordEngine { NextConfidence = 0.65 };
        var stt = new FakeTranscriber();
        var tts = new FakeTts();
        using var ks = new KillSwitch();

        await using var coord = new VoiceReadyCoordinator(
            store, mic, wake, stt, tts, ks,
            commandExecutor: (_, _) => Task.FromResult<string?>("ok"));

        // Low sensitivity (0.20 => threshold 0.80): confidence 0.65 must NOT trigger.
        VoiceReadySnapshot armed = coord.UpdateSettings(VoiceReadySettings.Default with
        {
            WakeWordEnabled = true,
            Sensitivity = 0.20
        });
        Assert.Equal(VoiceReadyState.WakeListening, armed.State);
        Assert.True(armed.ShowAlwaysVisibleMicBadge);
        Assert.Contains("Hey Grail", armed.BadgeText);
        Assert.True(mic.IsCapturing);

        mic.EmitSpeechChunk(100);
        Assert.Equal(VoiceReadyState.WakeListening, coord.State);
        Assert.Equal(0, stt.CallCount);
        Assert.False(coord.CurrentSnapshot.IsSendingAudioToCloud);

        // Higher sensitivity (0.60 => threshold 0.40): confidence 0.65 MUST trigger.
        coord.UpdateSettings(coord.Settings with { Sensitivity = 0.60 });
        mic.EmitSpeechChunk(100);

        Assert.Equal(VoiceReadyState.CommandListening, coord.State);
        Assert.Equal("IN ASCOLTO", coord.CurrentSnapshot.BadgeText);
        Assert.True(coord.CurrentSnapshot.ShowAlwaysVisibleMicBadge);
    }

    [Fact]
    public async Task WakeWord_CommandFlow_ExecutesAgentLoop_AndRespectsVoiceChatMode()
    {
        var store = new VoiceReadyConfigStore(_configPath);
        var mic = new FakeAudioInput();
        var wake = new FakeWakeWordEngine { NextConfidence = 0.90 };
        var stt = new FakeTranscriber { NextTranscript = "apri il blocco note" };
        var tts = new FakeTts();
        using var ks = new KillSwitch();
        var chatStore = new SqliteChatStore(_dbPath);

        string? executedCommand = null;
        string? shownTranscript = null;
        var completedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var coord = new VoiceReadyCoordinator(
            store, mic, wake, stt, tts, ks,
            commandExecutor: (cmd, _) =>
            {
                executedCommand = cmd;
                return Task.FromResult<string?>("Blocco note aperto.");
            },
            auditSink: chatStore);

        coord.TranscriptReady += (_, t) => shownTranscript = t;
        coord.StateChanged += (_, snap) =>
        {
            if (executedCommand is not null && snap.State == VoiceReadyState.WakeListening)
            {
                completedTcs.TrySetResult();
            }
        };

        coord.UpdateSettings(VoiceReadySettings.Default with
        {
            WakeWordEnabled = true,
            VoiceChatModeEnabled = true,
            SilenceTimeoutSeconds = VoiceReadySettings.MinSilenceTimeoutSeconds
        });

        // Trigger wake word
        mic.EmitSpeechChunk(100);
        Assert.Equal(VoiceReadyState.CommandListening, coord.State);

        // Emit speech for command, then wait for silence timeout (2s)
        mic.EmitSpeechChunk(100);
        wake.NextConfidence = 0.0; // don't re-trigger after return
        await completedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("apri il blocco note", shownTranscript);
        Assert.Equal("apri il blocco note", executedCommand);
        Assert.Equal(1, stt.CallCount);
        Assert.Single(tts.SpokenTexts);
        Assert.Equal("Blocco note aperto.", tts.SpokenTexts[0]);

        // Audit log must contain ONLY metadata — never the transcript text!
        IReadOnlyList<VoiceReadyAuditEntry> audits = chatStore.GetRecentVoiceReadyAuditEntries(20);
        Assert.NotEmpty(audits);
        Assert.Contains(audits, a => a.EventKind == "command_transcribed" && a.HadTranscript);
        Assert.Contains(audits, a => a.EventKind == "command_completed" && a.ReasonCode == "VoiceAndText");
        string rawDbText = string.Join(" ", audits.Select(a => $"{a.EventKind} {a.EngineName} {a.StateAfter} {a.ReasonCode}"));
        Assert.DoesNotContain("blocco note", rawDbText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SilenceTimeout_WithoutSpeech_ClosesCleanlyWithoutCallingTranscriber()
    {
        var store = new VoiceReadyConfigStore(_configPath);
        var mic = new FakeAudioInput();
        var wake = new FakeWakeWordEngine();
        var stt = new FakeTranscriber();
        var tts = new FakeTts();
        using var ks = new KillSwitch();
        var chatStore = new SqliteChatStore(_dbPath);

        var returnedOff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var coord = new VoiceReadyCoordinator(
            store, mic, wake, stt, tts, ks,
            commandExecutor: (_, _) => Task.FromResult<string?>("should not run"),
            auditSink: chatStore);

        coord.UpdateSettings(VoiceReadySettings.Default with { SilenceTimeoutSeconds = 2 });
        coord.StateChanged += (_, snap) =>
        {
            if (snap.State == VoiceReadyState.Off && snap.StatusMessage.Contains("silenzio", StringComparison.OrdinalIgnoreCase))
            {
                returnedOff.TrySetResult();
            }
        };

        VoiceReadySnapshot listening = coord.StartCommandListening("Test");
        Assert.Equal(VoiceReadyState.CommandListening, listening.State);
        mic.EmitSilenceChunk(100);

        await returnedOff.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(0, stt.CallCount);
        Assert.False(mic.IsCapturing);
        Assert.Contains(chatStore.GetRecentVoiceReadyAuditEntries(10), a => a.EventKind == "silence_timeout");
    }

    [Fact]
    public async Task KillSwitch_CutsMicrophoneAndTtsImmediately_AndBlocksRestart()
    {
        var store = new VoiceReadyConfigStore(_configPath);
        var mic = new FakeAudioInput();
        var wake = new FakeWakeWordEngine();
        var stt = new FakeTranscriber();
        var tts = new FakeTts();
        using var ks = new KillSwitch();

        await using var coord = new VoiceReadyCoordinator(
            store, mic, wake, stt, tts, ks,
            commandExecutor: (_, _) => Task.FromResult<string?>("ok"));

        coord.UpdateSettings(VoiceReadySettings.Default with { WakeWordEnabled = true });
        Assert.True(mic.IsCapturing);

        ks.Engage();

        Assert.False(mic.IsCapturing);
        Assert.True(tts.StopCount >= 1);
        Assert.Equal(VoiceReadyState.BlockedByKillSwitch, coord.State);
        Assert.Equal("VOCE BLOCCATA", coord.CurrentSnapshot.BadgeText);
        Assert.False(coord.CurrentSnapshot.ShowAlwaysVisibleMicBadge);

        // Attempting to start voice while kill switch is engaged must stay blocked.
        VoiceReadySnapshot blocked = coord.ToggleVoiceChat();
        Assert.Equal(VoiceReadyState.BlockedByKillSwitch, blocked.State);
        Assert.False(mic.IsCapturing);

        // Resetting kill switch restores wake listening because opt-in was enabled.
        ks.Reset();
        Assert.Equal(VoiceReadyState.WakeListening, coord.State);
        Assert.True(mic.IsCapturing);
    }

    [Fact]
    public async Task MuteAndVoiceChatMode_TransitionsAndBadgesAreAccurate()
    {
        var store = new VoiceReadyConfigStore(_configPath);
        var mic = new FakeAudioInput();
        var wake = new FakeWakeWordEngine();
        var stt = new FakeTranscriber();
        var tts = new FakeTts();
        using var ks = new KillSwitch();

        await using var coord = new VoiceReadyCoordinator(
            store, mic, wake, stt, tts, ks,
            commandExecutor: (_, _) => Task.FromResult<string?>("ok"));

        coord.UpdateSettings(VoiceReadySettings.Default with { WakeWordEnabled = true });
        Assert.True(mic.IsCapturing);

        VoiceReadySnapshot muted = coord.ToggleMute();
        Assert.Equal(VoiceReadyState.Muted, muted.State);
        Assert.Equal("MUTO", muted.BadgeText);
        Assert.False(mic.IsCapturing);

        // In text-only mode (default), HandleChatReplyAsync does not speak.
        ChatReplyDelivery textOnly = await coord.HandleChatReplyAsync("Ciao mondo");
        Assert.True(textOnly.ShowText);
        Assert.False(textOnly.SpeakVoice);
        Assert.False(textOnly.ShowWindowsNotification);
        Assert.Empty(tts.SpokenTexts);

        // Unmute and enable voicechat mode => voice + text, still no toast duplicate.
        coord.ToggleMute();
        coord.SetVoiceChatMode(true);
        ChatReplyDelivery voiceAndText = await coord.HandleChatReplyAsync("Ciao a voce");
        Assert.True(voiceAndText.ShowText);
        Assert.True(voiceAndText.SpeakVoice);
        Assert.False(voiceAndText.ShowWindowsNotification);
        Assert.Single(tts.SpokenTexts);
    }

    [Fact]
    public void ResponseRouter_NeverDuplicatesVoiceAndNotification()
    {
        // Foreground, non-background: no notification at all.
        NotificationDelivery fg = VoiceResponseRouter.DecideNotification(
            isBackgroundActivity: false,
            isWindowClosedOrHidden: false,
            voiceChatModeEnabled: true,
            isMuted: false,
            isAlreadySpeaking: false,
            isKillSwitchEngaged: false);
        Assert.False(fg.SpeakVoice);
        Assert.False(fg.ShowWindowsNotification);

        // Background + voicechat ON: voice ONLY, never toast duplicate.
        NotificationDelivery bgVoice = VoiceResponseRouter.DecideNotification(
            isBackgroundActivity: true,
            isWindowClosedOrHidden: false,
            voiceChatModeEnabled: true,
            isMuted: false,
            isAlreadySpeaking: false,
            isKillSwitchEngaged: false);
        Assert.True(bgVoice.SpeakVoice);
        Assert.False(bgVoice.ShowWindowsNotification);

        // Window closed + voicechat OFF: toast ONLY, no voice.
        NotificationDelivery hiddenText = VoiceResponseRouter.DecideNotification(
            isBackgroundActivity: false,
            isWindowClosedOrHidden: true,
            voiceChatModeEnabled: false,
            isMuted: false,
            isAlreadySpeaking: false,
            isKillSwitchEngaged: false);
        Assert.False(hiddenText.SpeakVoice);
        Assert.True(hiddenText.ShowWindowsNotification);

        // Already speaking: falls back to toast, never interrupts/duplicates.
        NotificationDelivery busy = VoiceResponseRouter.DecideNotification(
            isBackgroundActivity: true,
            isWindowClosedOrHidden: true,
            voiceChatModeEnabled: true,
            isMuted: false,
            isAlreadySpeaking: true,
            isKillSwitchEngaged: false);
        Assert.False(busy.SpeakVoice);
        Assert.True(busy.ShowWindowsNotification);

        // Kill switch engaged: both suppressed.
        NotificationDelivery killed = VoiceResponseRouter.DecideNotification(
            isBackgroundActivity: true,
            isWindowClosedOrHidden: true,
            voiceChatModeEnabled: true,
            isMuted: false,
            isAlreadySpeaking: false,
            isKillSwitchEngaged: true);
        Assert.False(killed.SpeakVoice);
        Assert.False(killed.ShowWindowsNotification);
    }

    [Fact]
    public void EnergyVadGate_CpuOverheadOnSilence_IsMeasuredAndVeryLow()
    {
        // 10 seconds of 16 kHz, 16-bit mono PCM silence in 100 ms chunks (100 chunks x 3200 bytes).
        const int chunkBytes = 3200;
        const int chunkCount = 100;
        byte[] silence = new byte[chunkBytes];

        // Warmup
        _ = EnergyVadGate.IsSpeech(silence);

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < chunkCount; i++)
        {
            Assert.False(EnergyVadGate.IsSpeech(silence));
        }

        sw.Stop();
        double audioDurationMs = chunkCount * 100.0; // 10,000 ms
        double cpuPercent = (sw.Elapsed.TotalMilliseconds / audioDurationMs) * 100.0;
        _output.WriteLine($"EnergyVadGate measured CPU over 10s silence: {sw.Elapsed.TotalMilliseconds:F3} ms ({cpuPercent:F4}% of 1 core)");

        // Must stay well under 2% of a single core even on loaded CI machines.
        Assert.True(cpuPercent < 2.0, $"CPU overhead too high: {cpuPercent:F2}%");
    }

    [Fact]
    public void TtsCleanForSpeech_StripsMarkdownAndLinks()
    {
        string cleaned = WindowsSapiTextToSpeech.CleanForSpeech("## Titolo\nCiao **Lorenzo**, vedi [qui](https://example.com) e `codice`.");
        Assert.DoesNotContain("**", cleaned);
        Assert.DoesNotContain("##", cleaned);
        Assert.DoesNotContain("https://", cleaned);
        Assert.Contains("Lorenzo", cleaned);
        Assert.Contains("qui", cleaned);
    }

    private sealed class FakeAudioInput : IAudioInputDevice
    {
        public bool IsCapturing { get; private set; }
        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public event EventHandler<ReadOnlyMemory<byte>>? AudioChunkAvailable;

        public void Start()
        {
            IsCapturing = true;
            StartCount++;
        }

        public void Stop()
        {
            IsCapturing = false;
            StopCount++;
        }

        public void EmitSilenceChunk(int durationMs)
        {
            int bytes = (VoiceAudioFormat.InputSampleRate * 2 * durationMs) / 1000;
            AudioChunkAvailable?.Invoke(this, new byte[bytes]);
        }

        public void EmitSpeechChunk(int durationMs)
        {
            int samples = (VoiceAudioFormat.InputSampleRate * durationMs) / 1000;
            byte[] buf = new byte[samples * 2];
            for (int i = 0; i < samples; i++)
            {
                short val = (short)(Math.Sin(2.0 * Math.PI * 440.0 * i / VoiceAudioFormat.InputSampleRate) * 12000);
                BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(i * 2, 2), val);
            }

            AudioChunkAvailable?.Invoke(this, buf);
        }

        public void Dispose() => Stop();
    }

    private sealed class FakeWakeWordEngine : IWakeWordEngine
    {
        public WakeWordEngineKind Kind => WakeWordEngineKind.OpenWakeWord;
        public string EngineName => "FakeWake (locale)";
        public bool IsAvailable { get; set; } = true;
        public string AvailabilityNote => "OK";
        public double NextConfidence { get; set; }

        public WakeWordDetectionResult ProcessAudioChunk(ReadOnlySpan<byte> pcm16kMono, double threshold) =>
            new(NextConfidence >= threshold, NextConfidence, EngineName);

        public void Reset() { }
        public void Dispose() { }
    }

    private sealed class FakeTranscriber : ILocalSpeechTranscriber
    {
        public string EngineName => "FakeSTT (locale)";
        public bool IsAvailable { get; set; } = true;
        public string AvailabilityNote => "OK";
        public string NextTranscript { get; set; } = string.Empty;
        public int CallCount { get; private set; }

        public Task<VoiceCommandTranscriptResult> TranscribeAsync(ReadOnlyMemory<byte> pcm16kMono, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new VoiceCommandTranscriptResult(!string.IsNullOrWhiteSpace(NextTranscript), NextTranscript, EngineName));
        }

        public void Dispose() { }
    }

    private sealed class FakeTts : ITextToSpeechEngine
    {
        public bool IsSpeaking { get; private set; }
        public int StopCount { get; private set; }
        public List<string> SpokenTexts { get; } = [];

        public Task SpeakAsync(string text, CancellationToken cancellationToken)
        {
            IsSpeaking = true;
            SpokenTexts.Add(text);
            IsSpeaking = false;
            return Task.CompletedTask;
        }

        public void Stop()
        {
            StopCount++;
            IsSpeaking = false;
        }

        public void Dispose() => Stop();
    }
}
