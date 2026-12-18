namespace Grail.Core.Voice;

/// <summary>
/// Selects the best available local wake-word engine (openWakeWord first in Auto mode, then Windows SAPI),
/// degrading honestly to an unavailable engine when neither is installed.
/// </summary>
public sealed class CompositeWakeWordEngine : IWakeWordEngine
{
    private readonly IReadOnlyList<IWakeWordEngine> _engines;
    private readonly IWakeWordEngine _fallbackUnavailable;
    private WakeWordEngineKind _preferred = WakeWordEngineKind.Auto;
    private IWakeWordEngine _active;

    public CompositeWakeWordEngine(IEnumerable<IWakeWordEngine> engines, WakeWordEngineKind preferred = WakeWordEngineKind.Auto)
    {
        _engines = engines.ToArray();
        _fallbackUnavailable = new UnavailableWakeWordEngine(
            "Nessun motore wake word locale disponibile. Installa openWakeWord (pip install openwakeword) oppure abilita il riconoscimento vocale offline di Windows.");
        _preferred = preferred;
        _active = ResolveEngine(preferred);
    }

    public WakeWordEngineKind Kind => _active.Kind;
    public string EngineName => _active.EngineName;
    public bool IsAvailable => _active.IsAvailable;
    public string AvailabilityNote => _active.AvailabilityNote;

    public void SetPreferred(WakeWordEngineKind preferred)
    {
        if (_preferred == preferred)
        {
            return;
        }

        _active.Reset();
        _preferred = preferred;
        _active = ResolveEngine(preferred);
    }

    public IReadOnlyList<VoiceEngineDiagnostics> GetDiagnostics() =>
        _engines
            .Select(e => new VoiceEngineDiagnostics(e.Kind, e.EngineName, e.IsAvailable, e.AvailabilityNote))
            .ToArray();

    public WakeWordDetectionResult ProcessAudioChunk(ReadOnlySpan<byte> pcm16kMono, double threshold)
    {
        if (!_active.IsAvailable)
        {
            return WakeWordDetectionResult.None(_active.EngineName);
        }

        return _active.ProcessAudioChunk(pcm16kMono, threshold);
    }

    public void Reset() => _active.Reset();
    public void StopWorker() => _active.StopWorker();

    public void Dispose()
    {
        foreach (IWakeWordEngine engine in _engines)
        {
            engine.Dispose();
        }
    }

    private IWakeWordEngine ResolveEngine(WakeWordEngineKind preferred)
    {
        if (preferred != WakeWordEngineKind.Auto)
        {
            IWakeWordEngine? exact = _engines.FirstOrDefault(e => e.Kind == preferred);
            return exact ?? _fallbackUnavailable;
        }

        return _engines.FirstOrDefault(e => e.Kind == WakeWordEngineKind.OpenWakeWord && e.IsAvailable)
            ?? _engines.FirstOrDefault(e => e.Kind == WakeWordEngineKind.WindowsSapi && e.IsAvailable)
            ?? _engines.FirstOrDefault()
            ?? _fallbackUnavailable;
    }

    private sealed class UnavailableWakeWordEngine(string note) : IWakeWordEngine
    {
        public WakeWordEngineKind Kind => WakeWordEngineKind.Auto;
        public string EngineName => "Nessun motore locale";
        public bool IsAvailable => false;
        public string AvailabilityNote => note;
        public WakeWordDetectionResult ProcessAudioChunk(ReadOnlySpan<byte> pcm16kMono, double threshold) =>
            WakeWordDetectionResult.None(EngineName);
        public void Reset() { }
        public void Dispose() { }
    }
}
