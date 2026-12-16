using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using GeminiForWindows.Core.Config;
using GeminiForWindows.Core.Policy;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Core.Voice;

namespace GeminiForWindows.Tests;

public sealed class VoiceLiveTests
{
    [Fact]
    public async Task VoiceSessionService_DoesNotStartMicrophoneByDefault()
    {
        using var env = new TestVoiceEnvironment();

        Assert.Equal(VoiceSessionState.Idle, env.Service.State);
        Assert.False(env.Service.IsMicrophoneActive);
        Assert.False(env.AudioInput.IsCapturing);
        Assert.Equal(0, env.AudioInput.StartCount);
        Assert.Empty(env.Store.GetRecentVoiceSessionAuditEntries());

        await env.Service.DisposeAsync();
    }

    [Fact]
    public async Task VoiceSessionService_StreamsAudioBidirectionally_AndAuditsMetadataOnly()
    {
        const string fakeSecretKey = "AIzaSyTestSecretKeyVoiceLive999";
        using var env = new TestVoiceEnvironment(apiKey: fakeSecretKey);
        var stateSnapshots = new ConcurrentQueue<VoiceStateSnapshot>();
        env.Service.StateChanged += (_, s) => stateSnapshots.Enqueue(s);

        env.Transport.EnqueueServerMessage("""{"setupComplete":{}}""");

        VoiceSessionStartResult start = await env.Service.StartSessionAsync();
        Assert.True(start.IsSuccess);
        Assert.Equal(VoiceSessionState.Listening, env.Service.State);
        Assert.True(env.Service.IsMicrophoneActive);
        Assert.True(env.AudioInput.IsCapturing);
        Assert.Equal(1, env.AudioInput.StartCount);
        Assert.DoesNotContain(fakeSecretKey, env.Transport.ConnectedEndpoint?.ToString() ?? string.Empty);

        // Verify setup frame sent with AUDIO modality and tool declarations.
        string setupMsg = await env.Transport.WaitForSentMessageAsync(0);
        Assert.Contains("\"responseModalities\":[\"AUDIO\"]", setupMsg);
        Assert.Contains("\"functionDeclarations\"", setupMsg);

        // Simulate microphone PCM chunk -> sent as realtimeInput.
        byte[] micPcm = [1, 2, 3, 4, 5, 6, 7, 8];
        env.AudioInput.EmitChunk(micPcm);
        string audioMsg = await env.Transport.WaitForSentMessageAsync(1);
        Assert.Contains("\"realtimeInput\"", audioMsg);
        Assert.Contains("audio/pcm;rate=16000", audioMsg);
        Assert.Contains(Convert.ToBase64String(micPcm), audioMsg);

        // Simulate server audio output + secret transcript that must NEVER appear in SQLite audit.
        byte[] outPcm = [10, 20, 30, 40];
        string outB64 = Convert.ToBase64String(outPcm);
        env.Transport.EnqueueServerMessage($$"""
            {
              "serverContent": {
                "modelTurn": {
                  "parts": [
                    { "inlineData": { "mimeType": "audio/pcm;rate=24000", "data": "{{outB64}}" } }
                  ]
                },
                "outputTranscription": { "text": "Trascrizione privata riservata" }
              }
            }
            """);

        await WaitUntilAsync(() => env.AudioOutput.ReceivedChunks.Count >= 1);
        Assert.Equal(outPcm, env.AudioOutput.ReceivedChunks[0]);

        // Barge-in interrupted signal clears audio playback buffer.
        env.Transport.EnqueueServerMessage("""{"serverContent":{"interrupted":true}}""");
        await WaitUntilAsync(() => env.AudioOutput.ClearCount >= 1);

        await env.Service.StopSessionAsync("UserStopped");
        Assert.Equal(VoiceSessionState.Stopped, env.Service.State);
        Assert.False(env.Service.IsMicrophoneActive);
        Assert.False(env.AudioInput.IsCapturing);

        // Verify state notifications included an explicit mic-active transition and mic-off transition.
        Assert.Contains(stateSnapshots, s => s.IsMicrophoneActive);
        Assert.Contains(stateSnapshots, s => !s.IsMicrophoneActive && s.State == VoiceSessionState.Stopped);

        // Verify metadata-only audit in SQLite (no audio bytes, no transcripts, no API key).
        IReadOnlyList<VoiceSessionAuditEntry> audits = env.Store.GetRecentVoiceSessionAuditEntries();
        VoiceSessionAuditEntry entry = Assert.Single(audits);
        Assert.Equal(start.SessionId, entry.SessionId);
        Assert.Equal("UserStopped", entry.EndReason);
        Assert.NotNull(entry.EndedUtc);
        Assert.True(entry.AudioChunksSent >= 1);
        Assert.True(entry.AudioChunksReceived >= 1);
        Assert.Equal(0, entry.ToolCallsCount);

        string dbText = Encoding.UTF8.GetString(File.ReadAllBytes(env.DbPath));
        Assert.DoesNotContain("Trascrizione privata riservata", dbText);
        Assert.DoesNotContain(outB64, dbText);
        Assert.DoesNotContain(fakeSecretKey, dbText);

        await env.Service.DisposeAsync();
    }

    [Fact]
    public async Task KillSwitch_StopsActiveVoiceSessionImmediately_AndBlocksNewSessions()
    {
        using var env = new TestVoiceEnvironment();
        env.Transport.EnqueueServerMessage("""{"setupComplete":{}}""");

        VoiceSessionStartResult start = await env.Service.StartSessionAsync();
        Assert.True(start.IsSuccess);
        Assert.True(env.AudioInput.IsCapturing);

        // Engaging Kill Switch must immediately stop mic, clear playback, close transport, and audit KillSwitch.
        env.KillSwitch.Engage();

        Assert.False(env.AudioInput.IsCapturing);
        await WaitUntilAsync(() =>
            env.Service.State == VoiceSessionState.Stopped &&
            env.Store.GetRecentVoiceSessionAuditEntries().Any(a => a.EndReason == "KillSwitch"));

        Assert.False(env.Service.IsMicrophoneActive);
        Assert.True(env.AudioOutput.ClearCount >= 1);

        // Starting a new voice session while Kill Switch is engaged must fail without opening mic.
        int startsBefore = env.AudioInput.StartCount;
        VoiceSessionStartResult blocked = await env.Service.StartSessionAsync();
        Assert.False(blocked.IsSuccess);
        Assert.Equal(startsBefore, env.AudioInput.StartCount);
        Assert.False(env.AudioInput.IsCapturing);

        IReadOnlyList<PolicyAuditEntry> policyAudits = env.Store.GetRecentPolicyAuditEntries();
        Assert.Contains(policyAudits, p =>
            p.ToolName == "voice_session" &&
            p.Decision == nameof(PolicyDecision.DeniedKillSwitch));

        await env.Service.DisposeAsync();
    }

    [Fact]
    public async Task VoiceToolCalls_ReusePolicyEngineAndConfirmations_AndBlockUnknownTools()
    {
        bool confirmationPrompted = false;
        bool approveRiskyAction = false;
        int riskyExecutedCount = 0;

        var readTool = new StubTool("read_ping", ToolRiskLevel.ReadOnly, _ => new ToolExecutionResult(true, "{\"ok\":true}"));
        var riskyTool = new StubTool("kill_process", ToolRiskLevel.DestructiveOrAdmin, _ =>
        {
            riskyExecutedCount++;
            return new ToolExecutionResult(true, "{\"killed\":true}");
        });

        var confirmationHandler = new DelegateConfirmationHandler(req =>
        {
            confirmationPrompted = true;
            Assert.Equal("kill_process", req.ToolName);
            return Task.FromResult(approveRiskyAction);
        });

        using var env = new TestVoiceEnvironment(
            tools: [readTool, riskyTool],
            confirmationHandler: confirmationHandler);

        env.Transport.EnqueueServerMessage("""{"setupComplete":{}}""");
        VoiceSessionStartResult start = await env.Service.StartSessionAsync();
        Assert.True(start.IsSuccess);

        // 1. ReadOnly tool -> allowed automatically.
        env.Transport.EnqueueServerMessage("""
            {
              "toolCall": {
                "functionCalls": [
                  { "id": "call_read_1", "name": "read_ping", "args": {} }
                ]
              }
            }
            """);

        string readResp = await env.Transport.WaitForSentMessageAsync(1);
        Assert.Contains("\"toolResponse\"", readResp);
        Assert.Contains("call_read_1", readResp);
        Assert.Contains("ok", readResp);

        // 2. DestructiveOrAdmin tool -> requires confirmation; user denies -> blocked!
        env.Transport.EnqueueServerMessage("""
            {
              "toolCall": {
                "functionCalls": [
                  { "id": "call_kill_1", "name": "kill_process", "args": { "pid": 9999 } }
                ]
              }
            }
            """);

        string deniedResp = await env.Transport.WaitForSentMessageAsync(2);
        Assert.True(confirmationPrompted);
        Assert.Equal(0, riskyExecutedCount);
        Assert.Contains("call_kill_1", deniedResp);
        Assert.Contains("rifiutata", deniedResp);

        // 3. Unknown tool (run_powershell) -> blocked fail-closed.
        env.Transport.EnqueueServerMessage("""
            {
              "toolCall": {
                "functionCalls": [
                  { "id": "call_shell_1", "name": "run_powershell", "args": { "cmd": "rm -rf" } }
                ]
              }
            }
            """);

        string blockedShellResp = await env.Transport.WaitForSentMessageAsync(3);
        Assert.Contains("call_shell_1", blockedShellResp);
        Assert.Contains("non consentito", blockedShellResp);

        await env.Service.StopSessionAsync("UserStopped");

        IReadOnlyList<PolicyAuditEntry> policyAudits = env.Store.GetRecentPolicyAuditEntries();
        Assert.Contains(policyAudits, p => p.ToolName == "read_ping" && p.Decision == nameof(PolicyDecision.Allowed));
        Assert.Contains(policyAudits, p => p.ToolName == "kill_process" && p.Decision == nameof(PolicyDecision.DeniedByUser));
        Assert.Contains(policyAudits, p => p.ToolName == "run_powershell" && p.Decision == nameof(PolicyDecision.DeniedToolNotAllowed));

        VoiceSessionAuditEntry voiceAudit = Assert.Single(env.Store.GetRecentVoiceSessionAuditEntries());
        Assert.Equal(3, voiceAudit.ToolCallsCount);

        await env.Service.DisposeAsync();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condizione di test non raggiunta entro il timeout.");
            }

            await Task.Delay(15);
        }
    }

    private sealed class TestVoiceEnvironment : IDisposable
    {
        public string TempDir { get; }
        public string DbPath { get; }
        public SqliteChatStore Store { get; }
        public KillSwitch KillSwitch { get; }
        public FakeAudioInput AudioInput { get; } = new();
        public FakeAudioOutput AudioOutput { get; } = new();
        public FakeLiveTransport Transport { get; } = new();
        public VoiceSessionService Service { get; }

        public TestVoiceEnvironment(
            string apiKey = "AIzaSyStubLiveKey123",
            IEnumerable<IAgentTool>? tools = null,
            IActionConfirmationHandler? confirmationHandler = null)
        {
            TempDir = Path.Combine(Path.GetTempPath(), $"gfw-voice-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(TempDir);
            DbPath = Path.Combine(TempDir, "test.db");

            Store = new SqliteChatStore(DbPath);
            KillSwitch = new KillSwitch();
            var keyStore = new GeminiApiKeyStore(
                new PassThroughProtector(),
                dpapiFilePath: Path.Combine(TempDir, "key.dpapi"),
                envReader: name => name == GeminiApiKeyStore.ApiKeyEnvVar ? apiKey : null);
            var policyEngine = new PolicyEngine(KillSwitch, confirmationHandler);
            var registry = new ToolRegistry(tools ?? [new StubTool("get_system_status", ToolRiskLevel.ReadOnly, _ => new ToolExecutionResult(true, "{}"))]);

            Service = new VoiceSessionService(
                keyStore,
                Store,
                policyEngine,
                registry,
                AudioInput,
                AudioOutput,
                () => Transport);
        }

        public void Dispose()
        {
            KillSwitch.Dispose();
            try
            {
                if (Directory.Exists(TempDir))
                {
                    Directory.Delete(TempDir, recursive: true);
                }
            }
            catch
            {
                // Ignore temp cleanup errors on Windows file handles.
            }
        }
    }

    private sealed class PassThroughProtector : IByteProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.ToArray();
        public byte[] Unprotect(byte[] ciphertext) => ciphertext.ToArray();
    }

    private sealed class FakeAudioInput : IAudioInputDevice
    {
        public bool IsCapturing { get; private set; }
        public int StartCount { get; private set; }
        public event EventHandler<ReadOnlyMemory<byte>>? AudioChunkAvailable;

        public void Start()
        {
            StartCount++;
            IsCapturing = true;
        }

        public void Stop() => IsCapturing = false;

        public void EmitChunk(byte[] pcm) => AudioChunkAvailable?.Invoke(this, pcm);

        public void Dispose() => Stop();
    }

    private sealed class FakeAudioOutput : IAudioOutputDevice
    {
        private readonly Lock _gate = new();
        private readonly List<byte[]> _chunks = [];
        public int ClearCount { get; private set; }

        public IReadOnlyList<byte[]> ReceivedChunks
        {
            get
            {
                lock (_gate)
                {
                    return [.. _chunks];
                }
            }
        }

        public void EnqueuePcm(ReadOnlySpan<byte> pcmBytes)
        {
            lock (_gate)
            {
                _chunks.Add(pcmBytes.ToArray());
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                ClearCount++;
            }
        }

        public void Dispose() => Clear();
    }

    private sealed class FakeLiveTransport : IGeminiLiveTransport
    {
        private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();
        private readonly List<string> _sent = [];
        private readonly Lock _sentGate = new();

        public Uri? ConnectedEndpoint { get; private set; }

        public void EnqueueServerMessage(string json) => _incoming.Writer.TryWrite(json);

        public Task ConnectAsync(Uri endpoint, string apiKey, CancellationToken cancellationToken)
        {
            ConnectedEndpoint = endpoint;
            return Task.CompletedTask;
        }

        public Task SendTextAsync(string json, CancellationToken cancellationToken)
        {
            lock (_sentGate)
            {
                _sent.Add(json);
            }

            return Task.CompletedTask;
        }

        public async Task<string?> ReceiveTextAsync(CancellationToken cancellationToken)
        {
            try
            {
                return await _incoming.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ChannelClosedException)
            {
                return null;
            }
        }

        public Task CloseAsync(CancellationToken cancellationToken)
        {
            _incoming.Writer.TryComplete();
            return Task.CompletedTask;
        }

        public async Task<string> WaitForSentMessageAsync(int index, int timeoutMs = 3000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                lock (_sentGate)
                {
                    if (_sent.Count > index)
                    {
                        return _sent[index];
                    }
                }

                if (DateTime.UtcNow > deadline)
                {
                    throw new TimeoutException($"Messaggio inviato #{index} non ricevuto entro il timeout.");
                }

                await Task.Delay(15);
            }
        }

        public ValueTask DisposeAsync()
        {
            _incoming.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StubTool(string name, ToolRiskLevel riskLevel, Func<JsonElement, ToolExecutionResult> handler) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(
            name,
            $"Stub tool {name}",
            riskLevel,
            JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement.Clone());

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(arguments));
    }

    private sealed class DelegateConfirmationHandler(Func<ToolConfirmationRequest, Task<bool>> handler) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            handler(request);
    }
}

