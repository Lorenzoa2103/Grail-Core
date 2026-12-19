using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;

namespace Grail.Core.Antigravity;

/// <summary>
/// Task 70 — Ponte Grail veloce verso Antigravity CLI per Muse coordinatore da remoto.
///
/// Strada scelta (verifica fattibilità 2026-12-19): CLI ufficiale headless
/// `agy -p --output-format stream-json` (eventi NDJSON init/step_update/result,
/// envelope con conversation_id, ripresa `--continue` / `--conversation &lt;id&gt;`,
/// credenziali in cache dopo un login interattivo una volta, `--mode plan|accept-edits`,
/// `--print-timeout`). Remote Control ufficiale è UI umana, non API programmabile;
/// CDP community è fragile; agy-remote (MIT, sotto 1000 stelle) è un modello, non una
/// dipendenza. Nessun candidato 1000+ stelle per il ponte stesso: ponte sottile sulla
/// CLI ufficiale, riusando guard/runner/audit esistenti. Niente app grafica a ogni prompt.
///
/// Una sessione alla volta (una strada attiva): prompt/continuazione partono in
/// background, eventi in buffer limitato leggibili a blocchi (seq), stop = kill albero
/// processi via runner, timeout dichiarato. Errori onesti: agy assente, non
/// autenticato, quota esaurita, sessione che non risponde. Policy e audit restano
/// quelli esistenti (valutazione nel RemoteCommandExecutor, audit metadata-only qui).
/// La chat Grail non passa da qui: nessun tool chat richiama più AGY.
/// </summary>
public sealed partial class AntigravityBridgeService
{
    public const string PromptCommandName = "antigravity_prompt";
    public const string ContinueCommandName = "antigravity_continue";
    public const string StatusCommandName = "antigravity_status";
    public const string EventsCommandName = "antigravity_events";
    public const string StopCommandName = "antigravity_stop";

    private const int MaxBufferedEvents = 500;
    private const int MaxEventTextChars = 2000;
    private const int BridgeMaxCaptureBytes = 1024 * 1024;
    private const int RunnerGraceSeconds = 15;

    private readonly AntigravityCliConfigStore _configStore;
    private readonly IAntigravityProcessRunner _runner;
    private readonly PolicyEngine _policyEngine;
    private readonly SqliteChatStore _store;
    private readonly AntigravityWorkspaceGuard _guard;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly Func<string?>? _activeApiKeyProvider;

    private readonly object _lock = new();
    private readonly List<AntigravityBridgeEvent> _events = [];
    private long _nextSeq = 1;
    private AntigravityBridgeState _state = AntigravityBridgeState.Idle;
    private AntigravityAuthState _authState = AntigravityAuthState.Unknown;
    private string? _conversationId;
    private string? _workspaceName;
    private DateTimeOffset? _startedUtc;
    private DateTimeOffset? _finishedUtc;
    private int? _exitCode;
    private AntigravityBridgeErrorKind _lastErrorKind = AntigravityBridgeErrorKind.None;
    private string? _lastError;
    private CancellationTokenSource? _runCts;
    private Task? _runTask;
    private bool _stopRequested;

    public event EventHandler<AntigravityBridgeStatus>? StatusChanged;

    public AntigravityBridgeService(
        AntigravityCliConfigStore configStore,
        IAntigravityProcessRunner runner,
        PolicyEngine policyEngine,
        SqliteChatStore store,
        AntigravityWorkspaceGuard? guard = null,
        SharedKillSwitchState? sharedKillSwitch = null,
        Func<string?>? activeApiKeyProvider = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _guard = guard ?? new AntigravityWorkspaceGuard();
        _sharedKillSwitch = sharedKillSwitch;
        _activeApiKeyProvider = activeApiKeyProvider;
    }

    public AntigravityCliSettings LoadSettings() => _configStore.LoadSettings();

    public AntigravityCliSettings SaveSettings(AntigravityCliSettings settings) =>
        _configStore.SaveSettings(settings);

    public IReadOnlyList<AntigravityCliAuditEntry> GetRecentAuditEntries(int limit = 20) =>
        _store.GetRecentAntigravityCliAuditEntries(limit);

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _state == AntigravityBridgeState.Running;
            }
        }
    }

    public AntigravityBridgeStatus GetStatus()
    {
        AntigravityCliSettings settings = _configStore.LoadSettings();
        bool installed = !string.IsNullOrWhiteSpace(settings.ExecutablePath) &&
                         File.Exists(settings.ExecutablePath.Trim());
        lock (_lock)
        {
            return BuildStatusLocked(settings, installed);
        }
    }

    /// <summary>Workspace predefinito del ponte: richiesto, altrimenti cartella predefinita, altrimenti prima autorizzata.</summary>
    public static string ResolveDefaultWorkspace(AntigravityCliSettings settings, string? requestedWorkspace = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string requested = (requestedWorkspace ?? string.Empty).Trim();
        if (requested.Length > 0)
        {
            return requested;
        }

        string preferred = (settings.ChatDefaultWorkspace ?? string.Empty).Trim();
        if (preferred.Length > 0)
        {
            return preferred;
        }

        return settings.EffectiveAllowedWorkspaces.FirstOrDefault() ?? string.Empty;
    }

    public static string EnsureDefaultWorkspace(string? customPath = null)
    {
        string target = string.IsNullOrWhiteSpace(customPath)
            ? AntigravityCliConfigStore.GetDefaultChatWorkspacePath()
            : customPath.Trim();

        if (!Path.IsPathFullyQualified(target) || target.Any(char.IsControl))
        {
            throw new ArgumentException("Il percorso della cartella predefinita del ponte deve essere assoluto e valido.", nameof(customPath));
        }

        string fullPath = Path.GetFullPath(target);
        Directory.CreateDirectory(fullPath);
        return fullPath;
    }

    /// <summary>Avvia un prompt (nuova conversazione, salvo conversation_id esplicito). Ritorna subito: output via eventi.</summary>
    public AntigravityBridgeStartResult StartPrompt(AntigravityBridgePromptRequest request) =>
        StartInternal(request, continueSession: false);

    /// <summary>
    /// Continua una sessione: conversation_id esplicito, altrimenti ultima conversazione
    /// nota al ponte, altrimenti `--continue` (ultima conversazione di agy).
    /// </summary>
    public AntigravityBridgeStartResult ContinuePrompt(AntigravityBridgePromptRequest request) =>
        StartInternal(request, continueSession: true);

    private AntigravityBridgeStartResult StartInternal(AntigravityBridgePromptRequest request, bool continueSession)
    {
        ArgumentNullException.ThrowIfNull(request);
        string trigger = NormalizeTrigger(request.TriggerSource);
        AntigravityCliSettings settings = _configStore.LoadSettings();

        lock (_lock)
        {
            if (_state == AntigravityBridgeState.Running)
            {
                return FailStartLocked(
                    settings,
                    AntigravityBridgeErrorKind.SessionBusy,
                    "Sessione Antigravity già in corso sul ponte: leggi gli eventi o fermala prima di mandare un altro prompt.");
            }
        }

        if (IsKillSwitchEngaged())
        {
            return FailStart(settings, AntigravityBridgeErrorKind.KillSwitch,
                "Ponte Antigravity bloccato dal kill switch globale.");
        }

        if (!settings.Enabled)
        {
            return FailStart(settings, AntigravityBridgeErrorKind.Disabled,
                "Ponte Antigravity spento: attivalo nella scheda Ponte Antigravity di Grail.");
        }

        string workspace = ResolveDefaultWorkspace(settings, request.WorkspacePath);
        if (workspace.Length == 0)
        {
            return FailStart(settings, AntigravityBridgeErrorKind.WorkspaceNotAllowed,
                "Nessuna cartella di progetto autorizzata per il ponte: aggiungine una nella scheda Ponte Antigravity.");
        }

        int timeoutSeconds = request.TimeoutSeconds is int requested
            ? Math.Clamp(requested, AntigravityCliDefaults.MinTimeoutSeconds, AntigravityCliDefaults.MaxTimeoutSeconds)
            : settings.DefaultTimeoutSeconds;

        string? conversationId = string.IsNullOrWhiteSpace(request.ConversationId)
            ? null
            : request.ConversationId.Trim();
        bool continueLatest = false;
        if (continueSession && conversationId is null)
        {
            lock (_lock)
            {
                conversationId = _conversationId;
            }

            continueLatest = conversationId is null;
        }

        var cliRequest = new AntigravityCliRequest(
            Prompt: request.Prompt ?? string.Empty,
            WorkspacePath: workspace,
            WorkingSubdirectory: request.WorkingSubdirectory,
            Mode: request.Mode,
            TimeoutSeconds: timeoutSeconds,
            TriggerSource: trigger);

        AntigravityValidationResult validation = _guard.ValidateBridge(
            settings, cliRequest, conversationId, continueLatest, timeoutSeconds);
        if (!validation.IsValid)
        {
            AntigravityBridgeErrorKind kind = validation.FailureOutcome switch
            {
                AntigravityCliOutcome.BlockedExecutableNotAllowed => AntigravityBridgeErrorKind.NotInstalled,
                AntigravityCliOutcome.BlockedWorkspaceNotAllowed => AntigravityBridgeErrorKind.WorkspaceNotAllowed,
                _ => AntigravityBridgeErrorKind.InvalidArguments
            };
            string message = kind == AntigravityBridgeErrorKind.NotInstalled
                ? "Antigravity CLI (agy) non trovata o non configurata: installala, fai login una volta dall'app/CLI e indica il percorso di agy.exe nella scheda Ponte Antigravity."
                : validation.ErrorMessage ?? "Richiesta ponte Antigravity non valida.";
            return FailStart(settings, kind, message);
        }

        string workspaceName = ExtractSafeBasename(validation.CanonicalWorkspaceRoot);
        string executableName = ExtractSafeBasename(validation.CanonicalExecutablePath);
        string modeLabel = request.Mode == AntigravityTaskMode.Ask ? "plan" : "accept-edits";
        string? activeApiKey = TryResolveActiveApiKey();

        var runCts = new CancellationTokenSource();
        lock (_lock)
        {
            if (_state == AntigravityBridgeState.Running)
            {
                runCts.Dispose();
                return FailStartLocked(settings, AntigravityBridgeErrorKind.SessionBusy,
                    "Sessione Antigravity già in corso sul ponte.");
            }

            _state = AntigravityBridgeState.Running;
            _workspaceName = workspaceName;
            _startedUtc = DateTimeOffset.UtcNow;
            _finishedUtc = null;
            _exitCode = null;
            _lastErrorKind = AntigravityBridgeErrorKind.None;
            _lastError = null;
            _stopRequested = false;
            if (conversationId is not null)
            {
                _conversationId = conversationId;
            }

            _runCts = runCts;
            AppendEventLocked("bridge_started", _conversationId,
                $"Prompt inviato ad Antigravity ({modeLabel}, {workspaceName}, limite {timeoutSeconds}s).", isError: false);
        }

        EmitStatusChanged();

        var spec = new AntigravityProcessSpec(
            ExecutablePath: validation.CanonicalExecutablePath!,
            WorkingDirectory: validation.CanonicalWorkingDirectory!,
            Arguments: validation.Arguments,
            Timeout: TimeSpan.FromSeconds(timeoutSeconds + RunnerGraceSeconds),
            MaxCaptureBytes: BridgeMaxCaptureBytes,
            OnOutput: chunk => HandleOutputChunk(chunk, activeApiKey));

        Task runTask = RunSessionAsync(spec, runCts, trigger, modeLabel, workspaceName, executableName, timeoutSeconds, activeApiKey);
        lock (_lock)
        {
            _runTask = runTask;
        }

        string startedMessage = continueSession
            ? "Continuazione sessione Antigravity avviata sul ponte: leggi gli eventi a blocchi."
            : "Prompt Antigravity avviato sul ponte: leggi gli eventi a blocchi.";
        return new AntigravityBridgeStartResult(true, AntigravityBridgeErrorKind.None, startedMessage, GetStatus());
    }

    public AntigravityBridgeEventsPage GetEvents(long sinceSeq = 0, int maxEvents = 20)
    {
        int cap = Math.Clamp(maxEvents, 1, 50);
        lock (_lock)
        {
            List<AntigravityBridgeEvent> page = _events
                .Where(e => e.Seq > sinceSeq)
                .Take(cap)
                .ToList();
            long nextSeq = page.Count > 0 ? page[^1].Seq : sinceSeq;
            bool hasMore = _events.Any(e => e.Seq > nextSeq);
            AntigravityCliSettings settings = _configStore.LoadSettings();
            bool installed = !string.IsNullOrWhiteSpace(settings.ExecutablePath) &&
                             File.Exists(settings.ExecutablePath.Trim());
            return new AntigravityBridgeEventsPage(page, nextSeq, hasMore, BuildStatusLocked(settings, installed));
        }
    }

    /// <summary>Stop generazione: cancella il runner, che termina l'intero albero processi agy.</summary>
    public bool Stop()
    {
        CancellationTokenSource? cts;
        lock (_lock)
        {
            if (_state != AntigravityBridgeState.Running || _runCts is null)
            {
                return false;
            }

            _stopRequested = true;
            cts = _runCts;
        }

        try
        {
            cts.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>Attende la fine della sessione in corso (per blocchi wait_seconds e test).</summary>
    public async Task<AntigravityBridgeStatus> WaitForIdleAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        Task? runTask;
        lock (_lock)
        {
            runTask = _runTask;
        }

        if (runTask is null || runTask.IsCompleted)
        {
            return GetStatus();
        }

        try
        {
            await runTask.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Sessione ancora in corso: lo stato lo dichiara, gli eventi restano leggibili.
        }

        return GetStatus();
    }

    private async Task RunSessionAsync(
        AntigravityProcessSpec spec,
        CancellationTokenSource runCts,
        string trigger,
        string modeLabel,
        string workspaceName,
        string executableName,
        int timeoutSeconds,
        string? activeApiKey)
    {
        var elapsed = Stopwatch.StartNew();
        AntigravityProcessRunResult runResult;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            runCts.Token, _policyEngine.KillSwitch.Token);
        try
        {
            runResult = await _runner.RunAsync(spec, linkedCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            runResult = new AntigravityProcessRunResult(
                ExitCode: null, StandardOutput: string.Empty, StandardError: string.Empty,
                TimedOut: false, Cancelled: false, DurationMs: elapsed.ElapsedMilliseconds,
                StartError: ex.Message);
        }
        finally
        {
            FlushLineBuffers(activeApiKey);
        }

        bool stopRequested;
        bool sawResultEvent;
        int eventCount;
        lock (_lock)
        {
            stopRequested = _stopRequested;
            sawResultEvent = _events.Any(e =>
                string.Equals(e.Type, "result", StringComparison.OrdinalIgnoreCase) &&
                _startedUtc is not null && e.TimestampUtc >= _startedUtc);
            eventCount = _events.Count(e => _startedUtc is not null && e.TimestampUtc >= _startedUtc);
        }

        string combinedErrorText = string.Join("\n",
            new[] { runResult.StartError ?? string.Empty, runResult.StandardError ?? string.Empty }
                .Where(s => s.Length > 0));
        AntigravityBridgeErrorKind classified = AntigravityStreamJsonParser.ClassifyErrorText(combinedErrorText);
        if (classified == AntigravityBridgeErrorKind.None)
        {
            lock (_lock)
            {
                string errorEvents = string.Join("\n", _events
                    .Where(e => e.IsError && _startedUtc is not null && e.TimestampUtc >= _startedUtc)
                    .Select(e => e.Text));
                classified = AntigravityStreamJsonParser.ClassifyErrorText(errorEvents);
            }
        }

        AntigravityBridgeState finalState;
        AntigravityBridgeErrorKind errorKind;
        string? errorMessage;

        if (!string.IsNullOrWhiteSpace(runResult.StartError))
        {
            finalState = AntigravityBridgeState.Failed;
            errorKind = AntigravityBridgeErrorKind.StartFailed;
            errorMessage = "Impossibile avviare agy: " +
                           ToolOutputSanitizer.Sanitize(runResult.StartError, activeApiKey, maxChars: 400).Text;
        }
        else if (runResult.Cancelled || stopRequested || IsKillSwitchEngaged())
        {
            finalState = AntigravityBridgeState.Stopped;
            errorKind = IsKillSwitchEngaged()
                ? AntigravityBridgeErrorKind.KillSwitch
                : AntigravityBridgeErrorKind.Stopped;
            errorMessage = errorKind == AntigravityBridgeErrorKind.KillSwitch
                ? "Sessione Antigravity interrotta dal kill switch globale (albero processi terminato)."
                : "Generazione Antigravity fermata su richiesta (albero processi terminato).";
        }
        else if (runResult.TimedOut)
        {
            finalState = AntigravityBridgeState.TimedOut;
            errorKind = eventCount <= 1
                ? AntigravityBridgeErrorKind.SessionNotResponding
                : AntigravityBridgeErrorKind.TimedOut;
            errorMessage = errorKind == AntigravityBridgeErrorKind.SessionNotResponding
                ? $"Sessione Antigravity non risponde: nessun evento entro {timeoutSeconds}s, processo terminato."
                : $"Timeout ({timeoutSeconds}s) superato: sessione Antigravity terminata, eventi parziali conservati.";
        }
        else if (classified == AntigravityBridgeErrorKind.NotAuthenticated)
        {
            finalState = AntigravityBridgeState.Failed;
            errorKind = classified;
            errorMessage = "agy non autenticata: fai login una volta dall'app Antigravity o da CLI (le credenziali restano in cache), poi riprova.";
        }
        else if (classified == AntigravityBridgeErrorKind.QuotaExhausted)
        {
            finalState = AntigravityBridgeState.Failed;
            errorKind = classified;
            errorMessage = "Quota Antigravity esaurita o limite raggiunto: riprova più tardi o controlla il piano/crediti.";
        }
        else if (runResult.ExitCode == 0 && sawResultEvent)
        {
            finalState = AntigravityBridgeState.Completed;
            errorKind = AntigravityBridgeErrorKind.None;
            errorMessage = null;
        }
        else if (runResult.ExitCode == 0)
        {
            // Exit pulito senza evento result: dichiarato, non finto successo pieno.
            finalState = AntigravityBridgeState.Completed;
            errorKind = AntigravityBridgeErrorKind.None;
            errorMessage = null;
            AppendEvent("bridge_note", null,
                "agy terminata con codice 0 senza evento result stream-json: output negli eventi precedenti.",
                isError: false, activeApiKey);
        }
        else
        {
            finalState = AntigravityBridgeState.Failed;
            errorKind = AntigravityBridgeErrorKind.ProcessFailed;
            string tail = ToolOutputSanitizer.Sanitize(
                (runResult.StandardError ?? string.Empty).Trim(), activeApiKey, maxChars: 400).Text;
            errorMessage = tail.Length > 0
                ? $"agy terminata con errore (codice {runResult.ExitCode}): {tail}"
                : $"agy terminata con errore (codice {runResult.ExitCode}) senza dettaglio.";
        }

        lock (_lock)
        {
            _state = finalState;
            _finishedUtc = DateTimeOffset.UtcNow;
            _exitCode = runResult.ExitCode;
            _lastErrorKind = errorKind;
            _lastError = errorMessage;
            if (errorKind == AntigravityBridgeErrorKind.NotAuthenticated)
            {
                _authState = AntigravityAuthState.NotAuthenticated;
            }
            else if (errorKind == AntigravityBridgeErrorKind.QuotaExhausted)
            {
                _authState = AntigravityAuthState.QuotaExhausted;
            }
            else if (finalState == AntigravityBridgeState.Completed)
            {
                _authState = AntigravityAuthState.Authenticated;
            }

            AppendEventLocked(
                finalState == AntigravityBridgeState.Completed ? "bridge_completed" : "bridge_failed",
                _conversationId,
                errorMessage ?? $"Sessione Antigravity completata in {runResult.DurationMs} ms.",
                isError: finalState != AntigravityBridgeState.Completed);
            if (ReferenceEquals(_runCts, runCts))
            {
                _runCts = null;
            }
        }

        _store.AppendAntigravityCliAuditEntry(
            trigger,
            modeLabel,
            workspaceName,
            executableName,
            finalState.ToString(),
            runResult.ExitCode,
            runResult.DurationMs,
            wasTruncated: false,
            outputLength: (runResult.StandardOutput?.Length ?? 0) + (runResult.StandardError?.Length ?? 0),
            summary: errorKind.ToString());

        runCts.Dispose();
        EmitStatusChanged();
    }

    private readonly StringBuilder _stdoutLineBuffer = new();
    private readonly StringBuilder _stderrLineBuffer = new();
    private readonly object _lineBufferLock = new();

    private void HandleOutputChunk(AntigravityProcessOutputChunk chunk, string? activeApiKey)
    {
        if (string.IsNullOrEmpty(chunk.Text))
        {
            return;
        }

        List<string> lines;
        lock (_lineBufferLock)
        {
            StringBuilder buffer = chunk.IsError ? _stderrLineBuffer : _stdoutLineBuffer;
            buffer.Append(chunk.Text);
            lines = ExtractCompleteLines(buffer);
        }

        foreach (string line in lines)
        {
            AppendParsedLine(line, chunk.IsError, activeApiKey);
        }
    }

    private void FlushLineBuffers(string? activeApiKey)
    {
        string stdoutTail;
        string stderrTail;
        lock (_lineBufferLock)
        {
            stdoutTail = _stdoutLineBuffer.ToString();
            stderrTail = _stderrLineBuffer.ToString();
            _stdoutLineBuffer.Clear();
            _stderrLineBuffer.Clear();
        }

        if (stdoutTail.Trim().Length > 0)
        {
            AppendParsedLine(stdoutTail, isErrorStream: false, activeApiKey);
        }

        if (stderrTail.Trim().Length > 0)
        {
            AppendParsedLine(stderrTail, isErrorStream: true, activeApiKey);
        }
    }

    private static List<string> ExtractCompleteLines(StringBuilder buffer)
    {
        var lines = new List<string>();
        string all = buffer.ToString();
        int start = 0;
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] != '\n')
            {
                continue;
            }

            lines.Add(all[start..i].TrimEnd('\r'));
            start = i + 1;
        }

        buffer.Clear();
        if (start < all.Length)
        {
            buffer.Append(all[start..]);
        }

        return lines;
    }

    private void AppendParsedLine(string line, bool isErrorStream, string? activeApiKey)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        AntigravityParsedEvent parsed = AntigravityStreamJsonParser.ParseLine(line);
        string type = isErrorStream && parsed.Type == "output" ? "stderr" : parsed.Type;
        bool isError = isErrorStream || parsed.IsError;
        string text = parsed.Text.Length > 0 ? parsed.Text : (isError ? line.Trim() : string.Empty);
        AppendEvent(type, parsed.ConversationId, text, isError, activeApiKey);
    }

    private void AppendEvent(string type, string? conversationId, string text, bool isError, string? activeApiKey)
    {
        string scrubbed = PemPrivateKeyRegex().Replace(text ?? string.Empty, SecretRedactor.Placeholder);
        string safeText = ToolOutputSanitizer.Sanitize(scrubbed, activeApiKey, MaxEventTextChars).Text;
        lock (_lock)
        {
            AppendEventLocked(type, conversationId, safeText, isError);
        }
    }

    private void AppendEventLocked(string type, string? conversationId, string text, bool isError)
    {
        if (!string.IsNullOrWhiteSpace(conversationId))
        {
            _conversationId = conversationId.Trim();
        }

        _events.Add(new AntigravityBridgeEvent(
            Seq: _nextSeq++,
            TimestampUtc: DateTimeOffset.UtcNow,
            Type: string.IsNullOrWhiteSpace(type) ? "event" : type.Trim(),
            ConversationId: _conversationId,
            Text: text ?? string.Empty,
            IsError: isError));

        while (_events.Count > MaxBufferedEvents)
        {
            _events.RemoveAt(0);
        }
    }

    private AntigravityBridgeStartResult FailStart(
        AntigravityCliSettings settings,
        AntigravityBridgeErrorKind kind,
        string message)
    {
        lock (_lock)
        {
            return FailStartLocked(settings, kind, message);
        }
    }

    private AntigravityBridgeStartResult FailStartLocked(
        AntigravityCliSettings settings,
        AntigravityBridgeErrorKind kind,
        string message)
    {
        if (_state != AntigravityBridgeState.Running)
        {
            _lastErrorKind = kind;
            _lastError = message;
        }

        bool installed = !string.IsNullOrWhiteSpace(settings.ExecutablePath) &&
                         File.Exists(settings.ExecutablePath.Trim());
        return new AntigravityBridgeStartResult(false, kind, message, BuildStatusLocked(settings, installed));
    }

    private AntigravityBridgeStatus BuildStatusLocked(AntigravityCliSettings settings, bool installed)
    {
        string authMessage = _authState switch
        {
            AntigravityAuthState.Authenticated => "Autenticata (ultima sessione riuscita).",
            AntigravityAuthState.NotAuthenticated => "Non autenticata: login una volta dall'app/CLI, credenziali in cache.",
            AntigravityAuthState.QuotaExhausted => "Quota esaurita o limite raggiunto all'ultima sessione.",
            _ => installed
                ? "Autenticazione da verificare al primo prompt (login una volta, poi credenziali in cache)."
                : "agy non trovata: installala e indica il percorso di agy.exe."
        };

        return new AntigravityBridgeStatus(
            Enabled: settings.Enabled,
            Installed: installed,
            ExecutableName: ExtractSafeBasename(settings.ExecutablePath),
            AuthState: _authState,
            AuthMessage: authMessage,
            State: _state,
            IsRunning: _state == AntigravityBridgeState.Running,
            ConversationId: _conversationId,
            WorkspaceName: _workspaceName,
            StartedUtc: _startedUtc,
            FinishedUtc: _finishedUtc,
            ExitCode: _exitCode,
            LastErrorKind: _lastErrorKind,
            LastError: _lastError,
            LastEventSeq: _nextSeq - 1,
            AllowedWorkspaceNames: settings.EffectiveAllowedWorkspaces
                .Select(ExtractSafeBasename)
                .ToList(),
            DefaultTimeoutSeconds: settings.DefaultTimeoutSeconds);
    }

    private void EmitStatusChanged()
    {
        try
        {
            StatusChanged?.Invoke(this, GetStatus());
        }
        catch
        {
            // Listener errors never break the bridge.
        }
    }

    private bool IsKillSwitchEngaged() =>
        _policyEngine.KillSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private string? TryResolveActiveApiKey()
    {
        try
        {
            return _activeApiKeyProvider?.Invoke();
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeTrigger(string? trigger)
    {
        string trimmed = (trigger ?? string.Empty).Trim().ToLowerInvariant();
        return trimmed is "muse" or "ui" or "tailscale" ? trimmed : "muse";
    }

    private static string ExtractSafeBasename(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "none";
        }

        try
        {
            string trimmed = path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileName(trimmed);
            return string.IsNullOrWhiteSpace(name) ? "root" : name;
        }
        catch
        {
            return "invalid";
        }
    }

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.CultureInvariant)]
    private static partial Regex PemPrivateKeyRegex();
}
