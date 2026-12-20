using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Grail.Core.UiAutomation;
using Grail.Core.Vision;

namespace Grail.Tools.Vision;

/// <summary>
/// Occhi co-pilota via agent-desktop (albero di accessibilita' Windows).
/// Background: snapshot skeleton leggero. Su richiesta con testo: snapshot
/// completo con timeout lungo, assestamento Electron/VS Code (riletture
/// fino a ~25 s se l'albero e' scarso), drill-down sulle regioni tagliate
/// e get --property text/value sui nodi editor/documento.
/// Limite dichiarato: su Windows get text/value oltre 2048 caratteri
/// fallisce (value_exceeds_read_limit): il limite viene riportato con i
/// numeri, mai inventato il resto del file. Nessuno screenshot, mai.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AgentDesktopCopilotScreenProbe(
    IAgentDesktopRunner runner,
    int? currentProcessId = null,
    Action<TimeSpan, CancellationToken>? settleDelay = null) : ICopilotScreenProbe
{
    private const int MaxVisibleTextChars = 8192;
    private readonly IAgentDesktopRunner _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    private readonly int _currentProcessId = currentProcessId ?? Environment.ProcessId;
    private readonly Action<TimeSpan, CancellationToken> _settleDelay = settleDelay ?? SleepCancellable;
    private readonly Lock _cacheGate = new();
    private RawForegroundScreenSample? _backgroundCache;
    private DateTimeOffset _backgroundCacheUtc;

    public RawForegroundScreenSample? ProbeForeground(
        int maxControls,
        bool includeVisibleText,
        long? fallbackWindowHandle = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Cache breve solo per letture background/sensibilita': la proiezione
        // chiede la sensibilita' a ogni fotogramma e non deve spawnare processi.
        if (!includeVisibleText)
        {
            lock (_cacheGate)
            {
                if (_backgroundCache is not null &&
                    DateTimeOffset.UtcNow - _backgroundCacheUtc < TimeSpan.FromSeconds(2))
                {
                    return _backgroundCache;
                }
            }
        }

        AgentDesktopSnapshot snapshot = includeVisibleText
            ? SnapshotOnDemand(cancellationToken)
            : SnapshotBackground(cancellationToken);

        if (!snapshot.IsSuccess)
        {
            if (snapshot.ErrorCode is "WINDOW_NOT_FOUND" or "APP_NOT_FOUND" or "ELEMENT_NOT_FOUND")
            {
                return null;
            }

            throw new AgentDesktopUnavailableException(
                $"Occhi: agent-desktop non ha letto la finestra attiva ({snapshot.ErrorCode}: {snapshot.ErrorMessage}). " +
                "Nessun ripiego su immagini.");
        }

        // Grail in primo piano (widget/chat) non deve nascondere l'app sotto:
        // si sceglie la prima finestra esterna da list-windows e si legge quella.
        if (AgentDesktopEyes.IsGrailApp(snapshot.App, snapshot.WindowTitle))
        {
            AgentDesktopSnapshot? external = TrySnapshotExternalWindow(includeVisibleText, cancellationToken);
            if (external is null)
            {
                return new RawForegroundScreenSample(
                    WindowHandle: 0,
                    ProcessId: _currentProcessId,
                    ProcessName: "Grail",
                    RawTitle: snapshot.WindowTitle ?? "Grail",
                    WindowClassName: string.Empty,
                    IsMinimized: false,
                    Controls: [],
                    FocusedControl: null,
                    IdleTimeMs: GetIdleTimeMs(),
                    VisibleTextOnDemand: null);
            }

            snapshot = external;
        }

        string? visibleText = null;
        string? readLimitation = null;
        if (includeVisibleText)
        {
            (visibleText, readLimitation) = ReadVisibleText(snapshot, cancellationToken);
            if (!snapshot.Complete && readLimitation is null)
            {
                readLimitation =
                    "Lettura parziale: l'albero di accessibilita' non e' stato letto per intero entro il tempo massimo; " +
                    "il testo sopra puo' essere incompleto.";
            }
        }

        IReadOnlyList<UiControlNode> controls =
            AgentDesktopEyes.ExtractControls(snapshot.Root, Math.Clamp(maxControls * 2, 20, 60));

        var result = new RawForegroundScreenSample(
            WindowHandle: 0,
            ProcessId: 0,
            ProcessName: string.IsNullOrWhiteSpace(snapshot.App) ? "unknown" : snapshot.App.Trim(),
            RawTitle: snapshot.WindowTitle ?? snapshot.Root?.Name ?? string.Empty,
            WindowClassName: string.Empty,
            IsMinimized: false,
            Controls: controls,
            FocusedControl: AgentDesktopEyes.ExtractFocusedControl(snapshot.Root),
            IdleTimeMs: GetIdleTimeMs(),
            VisibleTextOnDemand: visibleText,
            ReadLimitation: readLimitation);
        if (!includeVisibleText)
        {
            lock (_cacheGate)
            {
                _backgroundCache = result;
                _backgroundCacheUtc = DateTimeOffset.UtcNow;
            }
        }

        return result;
    }

    private AgentDesktopSnapshot SnapshotBackground(CancellationToken cancellationToken)
    {
        string json = _runner.Run(
            ["snapshot", "--skeleton", "--compact", "--timeout-ms", AgentDesktopEyes.BackgroundTimeoutMs.ToString()],
            AgentDesktopEyes.BackgroundTimeoutMs,
            cancellationToken);
        return AgentDesktopEyes.ParseSnapshotEnvelope(json);
    }

    private AgentDesktopSnapshot SnapshotOnDemand(CancellationToken cancellationToken)
    {
        AgentDesktopSnapshot snapshot = SnapshotFull(windowId: null, cancellationToken);
        if (!snapshot.IsSuccess)
        {
            return snapshot;
        }

        // Assestamento Electron/VS Code: la prima lettura avvia la costruzione
        // dell'albero del renderer e puo' restituire solo una frazione.
        // Riletture con attese crescenti, totale ~25 s, solo su richiesta utente.
        string? text = AgentDesktopEyes.ExtractVisibleText(snapshot.Root, MaxVisibleTextChars);
        foreach (int delaySeconds in new[] { 2, 5, 8, 10 })
        {
            if (!AgentDesktopEyes.IsSparse(snapshot, text))
            {
                break;
            }

            if (!AgentDesktopEyes.LooksLikeElectronApp(snapshot.App) && snapshot.Complete && snapshot.RefCount >= 5)
            {
                break;
            }

            _settleDelay(TimeSpan.FromSeconds(delaySeconds), cancellationToken);
            AgentDesktopSnapshot retry = SnapshotFull(windowId: snapshot.WindowId, cancellationToken);
            if (!retry.IsSuccess)
            {
                break;
            }

            snapshot = retry;
            text = AgentDesktopEyes.ExtractVisibleText(snapshot.Root, MaxVisibleTextChars);
        }

        return snapshot;
    }

    private AgentDesktopSnapshot SnapshotFull(string? windowId, CancellationToken cancellationToken)
    {
        var args = new List<string> { "snapshot", "--compact", "--timeout-ms", AgentDesktopEyes.OnDemandTimeoutMs.ToString() };
        if (!string.IsNullOrWhiteSpace(windowId))
        {
            args.Add("--window-id");
            args.Add(windowId);
        }

        string json = _runner.Run(args, AgentDesktopEyes.OnDemandTimeoutMs, cancellationToken);
        return AgentDesktopEyes.ParseSnapshotEnvelope(json);
    }

    private AgentDesktopSnapshot? TrySnapshotExternalWindow(bool includeVisibleText, CancellationToken cancellationToken)
    {
        string json = _runner.Run(
            ["list-windows", "--timeout-ms", AgentDesktopEyes.BackgroundTimeoutMs.ToString()],
            AgentDesktopEyes.BackgroundTimeoutMs,
            cancellationToken);
        AgentDesktopWindow? external =
            AgentDesktopEyes.SelectExternalWindow(AgentDesktopEyes.ParseListWindowsEnvelope(json));
        if (external?.Id is null)
        {
            return null;
        }

        AgentDesktopSnapshot snapshot = includeVisibleText
            ? SnapshotFull(external.Id, cancellationToken)
            : AgentDesktopEyes.ParseSnapshotEnvelope(_runner.Run(
                ["snapshot", "--skeleton", "--compact", "--window-id", external.Id,
                 "--timeout-ms", AgentDesktopEyes.BackgroundTimeoutMs.ToString()],
                AgentDesktopEyes.BackgroundTimeoutMs,
                cancellationToken));
        return snapshot.IsSuccess ? snapshot : null;
    }

    private (string? Text, string? Limitation) ReadVisibleText(
        AgentDesktopSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        var texts = new List<string>();
        string? limitation = null;

        string? treeText = AgentDesktopEyes.ExtractVisibleText(snapshot.Root, MaxVisibleTextChars);
        if (!string.IsNullOrWhiteSpace(treeText))
        {
            texts.Add(treeText);
        }

        // Drill-down sulle regioni tagliate (skeleton/incompleto): editor prima.
        if (!snapshot.Complete || AgentDesktopEyes.IsSparse(snapshot, treeText))
        {
            foreach (string refId in AgentDesktopEyes.FindDrillDownRefs(snapshot.Root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    string json = _runner.Run(
                        ["snapshot", "--root", refId, "--compact",
                         "--timeout-ms", AgentDesktopEyes.OnDemandTimeoutMs.ToString()],
                        AgentDesktopEyes.OnDemandTimeoutMs,
                        cancellationToken);
                    AgentDesktopSnapshot drill = AgentDesktopEyes.ParseSnapshotEnvelope(json);
                    string? drillText = AgentDesktopEyes.ExtractVisibleText(drill.Root, MaxVisibleTextChars);
                    if (!string.IsNullOrWhiteSpace(drillText))
                    {
                        texts.Add(drillText);
                    }
                }
                catch (AgentDesktopUnavailableException)
                {
                    limitation ??= "Approfondimento di una regione dell'albero non riuscito entro il tempo massimo.";
                }
            }
        }

        // get text/value sui nodi editor/documento: testo vero o limite dichiarato.
        foreach (string refId in AgentDesktopEyes.FindTextRefs(snapshot.Root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (string property in new[] { "text", "value" })
            {
                string json = _runner.Run(
                    ["get", refId, "--property", property,
                     "--timeout-ms", AgentDesktopEyes.OnDemandTimeoutMs.ToString()],
                    AgentDesktopEyes.OnDemandTimeoutMs,
                    cancellationToken);
                AgentDesktopGetResult get = AgentDesktopEyes.ParseGetEnvelope(json);
                if (get.IsSuccess && !string.IsNullOrWhiteSpace(get.Text))
                {
                    texts.Add(get.Text.Trim());
                    break;
                }

                if (get.ErrorKind == "value_exceeds_read_limit")
                {
                    limitation =
                        $"Limite di lettura dichiarato: il testo dell'editor e' lungo {get.ValueLength?.ToString() ?? "oltre"} caratteri " +
                        $"e agent-desktop/Windows ne legge al massimo {get.ReadLimit?.ToString() ?? AgentDesktopEyes.TextReadLimitChars.ToString()} per lettura; " +
                        "il contenuto completo non e' stato ottenuto e non viene inventato.";
                    break;
                }
            }
        }

        string? joined = AgentDesktopEyes.JoinUnique(texts, MaxVisibleTextChars);
        if (joined is null && limitation is null)
        {
            limitation =
                "L'app non espone testo leggibile nell'albero di accessibilita' (contenuto disegnato dall'app o albero vuoto): " +
                "Grail dichiara il limite e non ripiega su immagini.";
        }

        return (joined, limitation);
    }

    private static void SleepCancellable(TimeSpan delay, CancellationToken cancellationToken)
    {
        // Attesa a fette: Stop emergenza/cancellazione restano reattivi.
        DateTimeOffset deadline = DateTimeOffset.UtcNow + delay;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Thread.Sleep(100);
        }
    }

    private static long GetIdleTimeMs()
    {
        try
        {
            var info = new LastInputInfo { cbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
            if (!GetLastInputInfo(ref info))
            {
                return 0;
            }

            uint nowTick = unchecked((uint)Environment.TickCount);
            return unchecked(nowTick - info.dwTime);
        }
        catch
        {
            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo plii);
}
