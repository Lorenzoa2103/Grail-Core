using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Grail.Core.Policy;
using Grail.Core.Storage;

namespace Grail.Core.Integrations;

public interface IRustDeskProcessRunner
{
    string? FindRustDeskExecutable();
    string? FindWingetExecutable();
    bool IsRustDeskProcessRunning();
    Task<bool> IsRustDeskServiceRunningAsync(CancellationToken cancellationToken);
    Task<RustDeskCommandOutput> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken);
    bool StartDetached(string fileName, IReadOnlyList<string> arguments);
    (int StoppedCount, bool RemainingElevated) StopUserProcesses();
    bool OpenUrl(string url);
}

public sealed class SystemRustDeskProcessRunner : IRustDeskProcessRunner
{
    public string? FindRustDeskExecutable()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string baseDir = AppContext.BaseDirectory;

        string[] candidates =
        [
            Path.Combine(programFiles, "RustDesk", "rustdesk.exe"),
            Path.Combine(programFilesX86, "RustDesk", "rustdesk.exe"),
            Path.Combine(localAppData, "Programs", "RustDesk", "rustdesk.exe"),
            Path.Combine(localAppData, "RustDesk", "rustdesk.exe"),
            Path.Combine(baseDir, "runtime", "rustdesk", "rustdesk.exe")
        ];

        foreach (string path in candidates)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                return path;
            }
        }

        return FindOnPath("rustdesk.exe");
    }

    public string? FindWingetExecutable() => FindOnPath("winget.exe");

    public bool IsRustDeskProcessRunning()
    {
        try
        {
            Process[] procs = Process.GetProcessesByName("rustdesk");
            bool running = procs.Length > 0;
            foreach (Process p in procs)
            {
                p.Dispose();
            }

            return running;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> IsRustDeskServiceRunningAsync(CancellationToken cancellationToken)
    {
        string? scExe = Path.Combine(Environment.SystemDirectory, "sc.exe");
        if (!File.Exists(scExe))
        {
            return false;
        }

        RustDeskCommandOutput output = await RunAsync(
            scExe,
            ["query", "RustDesk"],
            TimeSpan.FromSeconds(3),
            cancellationToken).ConfigureAwait(false);

        if (!output.Started || output.ExitCode != 0)
        {
            return false;
        }

        return output.StdOut.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<RustDeskCommandOutput> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        try
        {
            using Process? process = Process.Start(psi);
            if (process is null)
            {
                return new RustDeskCommandOutput(false, -1, string.Empty, "Impossibile avviare il processo.");
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);

            Task<string> stdOutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stdErrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Best-effort cleanup.
                }

                return new RustDeskCommandOutput(true, -1, string.Empty, "Comando scaduto (timeout).");
            }

            string stdOut = await stdOutTask.ConfigureAwait(false);
            string stdErr = await stdErrTask.ConfigureAwait(false);
            return new RustDeskCommandOutput(true, process.ExitCode, stdOut, stdErr);
        }
        catch (Exception ex)
        {
            return new RustDeskCommandOutput(false, -1, string.Empty, ex.Message);
        }
    }

    public bool StartDetached(string fileName, IReadOnlyList<string> arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = false
        };

        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        try
        {
            using Process? process = Process.Start(psi);
            return process is not null;
        }
        catch
        {
            return false;
        }
    }

    public (int StoppedCount, bool RemainingElevated) StopUserProcesses()
    {
        int stopped = 0;
        bool remainingElevated = false;

        try
        {
            Process[] procs = Process.GetProcessesByName("rustdesk");
            foreach (Process p in procs)
            {
                using (p)
                {
                    try
                    {
                        if (!p.HasExited)
                        {
                            p.CloseMainWindow();
                            if (!p.WaitForExit(1500))
                            {
                                p.Kill(entireProcessTree: true);
                                p.WaitForExit(1500);
                            }

                            stopped++;
                        }
                    }
                    catch
                    {
                        remainingElevated = true;
                    }
                }
            }
        }
        catch
        {
            remainingElevated = true;
        }

        return (stopped, remainingElevated);
    }

    public bool OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? FindOnPath(string exeName)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                string candidate = Path.Combine(dir, exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // Ignore invalid PATH entries.
            }
        }

        return null;
    }
}

/// <summary>
/// Genuine integration with the official external RustDesk desktop client
/// (https://github.com/rustdesk/rustdesk, AGPL-3.0, 136k+ stars).
/// Invoked strictly as an external standalone process (never linked or copied into Grail),
/// with typed ArgumentList arguments (no free shell).
/// - Off by default: consumes 0 RAM/CPU when disabled.
/// - Automatic stop when KillSwitch engages.
/// - Permanent password stored encrypted via DPAPI on this PC only; never logged or sent remotely.
/// - Supports optional self-hosted server (hbbs/hbbr) with honest note about default public servers.
/// </summary>
public sealed class RustDeskService : IAsyncDisposable
{
    public const string OfficialDownloadUrl = "https://rustdesk.com/download";
    public const string OfficialReleasesUrl = "https://github.com/rustdesk/rustdesk/releases/latest";
    public const string OfficialAndroidApkReleasesUrl = "https://github.com/rustdesk/rustdesk/releases/latest";
    public const string OfficialIosAppStoreUrl = "https://apps.apple.com/app/rustdesk-remote-desktop/id1588020488";
    public const string WingetPackageId = "RustDesk.RustDesk";

    private readonly RustDeskConfigStore _configStore;
    private readonly IRustDeskProcessRunner _runner;
    private readonly KillSwitch _killSwitch;
    private readonly SqliteChatStore? _auditStore;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();

    private RustDeskStatusSnapshot? _lastStatus;
    private bool _startedByGrail;
    private bool _disposed;

    public event EventHandler<RustDeskStatusSnapshot>? StatusChanged;

    public RustDeskService(
        RustDeskConfigStore configStore,
        KillSwitch killSwitch,
        IRustDeskProcessRunner? runner = null,
        SqliteChatStore? auditStore = null,
        TimeProvider? timeProvider = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _runner = runner ?? new SystemRustDeskProcessRunner();
        _auditStore = auditStore;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _killSwitch.StateChanged += OnKillSwitchStateChanged;
    }

    public RustDeskSettings GetSettings() => _configStore.LoadSettings();

    public bool HasPermanentPassword() => _configStore.HasPermanentPassword();

    public string? LoadPermanentPasswordForLocalCopy() => _configStore.LoadPermanentPassword();

    public RustDeskStatusSnapshot? LastKnownStatus
    {
        get
        {
            lock (_gate)
            {
                return _lastStatus;
            }
        }
    }

    public async Task<RustDeskStatusSnapshot> CheckStatusAsync(CancellationToken cancellationToken = default)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        RustDeskSettings settings = _configStore.LoadSettings();
        bool hasPassword = _configStore.HasPermanentPassword();
        string? customHost = settings.UseCustomServer && !string.IsNullOrWhiteSpace(settings.CustomIdServer)
            ? settings.CustomIdServer
            : null;

        string? exe = _runner.FindRustDeskExecutable();
        if (string.IsNullOrWhiteSpace(exe))
        {
            return PublishStatus(new RustDeskStatusSnapshot(
                IsInstalled: false,
                IsRunning: false,
                IsServiceRunning: false,
                State: RustDeskState.NotInstalled,
                ExecutablePath: null,
                DeviceId: null,
                HasPermanentPassword: hasPassword,
                UsingCustomServer: settings.UseCustomServer,
                CustomIdServerHost: customHost,
                Summary: "RustDesk non è installato su questo PC. Premi 'Installa RustDesk' per il controllo desktop fluido dal telefono.",
                CheckedUtc: nowUtc));
        }

        bool processRunning = _runner.IsRustDeskProcessRunning();
        bool serviceRunning = await _runner.IsRustDeskServiceRunningAsync(cancellationToken).ConfigureAwait(false);
        bool isRunning = processRunning || serviceRunning;

        string? deviceId = null;
        if (isRunning || settings.Enabled)
        {
            RustDeskCommandOutput idOut = await _runner
                .RunAsync(exe, ["--get-id"], TimeSpan.FromSeconds(5), cancellationToken)
                .ConfigureAwait(false);

            if (idOut.Started)
            {
                deviceId = TryNormalizeRustDeskId(idOut.StdOut);
            }
        }

        if (_killSwitch.IsEngaged)
        {
            return PublishStatus(new RustDeskStatusSnapshot(
                IsInstalled: true,
                IsRunning: isRunning,
                IsServiceRunning: serviceRunning,
                State: RustDeskState.BlockedKillSwitch,
                ExecutablePath: exe,
                DeviceId: deviceId,
                HasPermanentPassword: hasPassword,
                UsingCustomServer: settings.UseCustomServer,
                CustomIdServerHost: customHost,
                Summary: isRunning
                    ? "Stop emergenza attivo: chiudi manualmente il servizio RustDesk se gira come amministratore."
                    : "RustDesk bloccato dallo Stop emergenza.",
                CheckedUtc: nowUtc));
        }

        RustDeskState state = isRunning ? RustDeskState.Running : RustDeskState.Stopped;
        string serverLabel = settings.UseCustomServer
            ? "server proprio"
            : "server pubblici gratuiti RustDesk";
        string summary = state == RustDeskState.Running
            ? (deviceId is not null
                ? $"RustDesk attivo (ID: {deviceId}, {serverLabel}). Apri l'app RustDesk sul telefono per controllare il PC."
                : $"RustDesk attivo ({serverLabel}). Apri l'app RustDesk per leggere l'ID se non è ancora comparso.")
            : $"RustDesk installato ma fermo (0% CPU/RAM). Attivalo quando vuoi controllare il PC dal telefono.";

        return PublishStatus(new RustDeskStatusSnapshot(
            IsInstalled: true,
            IsRunning: isRunning,
            IsServiceRunning: serviceRunning,
            State: state,
            ExecutablePath: exe,
            DeviceId: deviceId,
            HasPermanentPassword: hasPassword,
            UsingCustomServer: settings.UseCustomServer,
            CustomIdServerHost: customHost,
            Summary: summary,
            CheckedUtc: nowUtc));
    }

    public async Task<RustDeskOperationResult> InstallGuidedAsync(CancellationToken cancellationToken = default)
    {
        string? existing = _runner.FindRustDeskExecutable();
        if (!string.IsNullOrWhiteSpace(existing))
        {
            await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
            return new RustDeskOperationResult(
                IsSuccess: true,
                Method: "already_installed",
                Message: "RustDesk è già installato su questo PC.");
        }

        string? winget = _runner.FindWingetExecutable();
        if (!string.IsNullOrWhiteSpace(winget))
        {
            RustDeskCommandOutput installOut = await _runner.RunAsync(
                winget,
                [
                    "install",
                    "--id", WingetPackageId,
                    "--exact",
                    "--accept-package-agreements",
                    "--accept-source-agreements"
                ],
                TimeSpan.FromMinutes(4),
                cancellationToken).ConfigureAwait(false);

            if (installOut.Started && installOut.ExitCode == 0)
            {
                await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
                RecordAudit("rustdesk_install", "ui", true, "installed_winget", "Method=winget");
                return new RustDeskOperationResult(
                    IsSuccess: true,
                    Method: "winget",
                    Message: "RustDesk installato con successo tramite winget. Attiva il toggle per avviarlo e ottenere l'ID.");
            }
        }

        bool opened = _runner.OpenUrl(OfficialDownloadUrl);
        RecordAudit("rustdesk_install", "ui", opened, opened ? "opened_download_page" : "manual_required", "Method=browser");
        return new RustDeskOperationResult(
            IsSuccess: opened,
            Method: opened ? "official_download_page" : "manual_required",
            LaunchedExternalBrowser: opened,
            Message: opened
                ? $"Installazione automatica non completata: ho aperto la pagina ufficiale {OfficialDownloadUrl} per scaricare RustDesk gratuito."
                : $"Impossibile avviare l'installazione automatica. Scarica RustDesk gratuito da {OfficialDownloadUrl}.");
    }

    /// <summary>
    /// Immediate toggle: starts RustDesk when enabled, stops it immediately when disabled (zero idle RAM).
    /// </summary>
    public async Task<RustDeskOperationResult> SetEnabledAsync(
        bool enabled,
        string triggerSource = "ui",
        CancellationToken cancellationToken = default)
    {
        RustDeskSettings current = _configStore.LoadSettings();

        if (!enabled)
        {
            // Spegnimento manuale esplicito: salvato e rispettato ai riavvii.
            _configStore.SaveSettings(current with { Enabled = false, ManuallyDisabled = true });
            RustDeskOperationResult stopRes = await StopAsync(triggerSource, cancellationToken).ConfigureAwait(false);
            return stopRes;
        }

        if (_killSwitch.IsEngaged)
        {
            RecordAudit("rustdesk_toggle", triggerSource, false, "denied_kill_switch", "Enabled=true");
            return new RustDeskOperationResult(
                IsSuccess: false,
                Method: "blocked_kill_switch",
                Message: "Impossibile attivare RustDesk: lo Stop emergenza è attivo.");
        }

        _configStore.SaveSettings(current with { Enabled = true, ManuallyDisabled = false });
        return await StartAsync(triggerSource, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Task 68: apri Grail e non ci pensi più. Se RustDesk è installato e
    /// l'utente non l'ha spento a mano in modo esplicito, all'avvio risulta
    /// attivo da solo (ID e stato in scheda Strumenti/dashboard). Se non è
    /// installato o non parte, il motivo viene dichiarato senza bloccare
    /// il resto dell'app; mai configurato e non installato resta guidato.
    /// </summary>
    public async Task<RustDeskOperationResult> AutoStartIfInstalledAsync(
        CancellationToken cancellationToken = default)
    {
        RustDeskSettings settings = _configStore.LoadSettings();
        if (settings.ManuallyDisabled)
        {
            RustDeskStatusSnapshot stopped = await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
            return new RustDeskOperationResult(
                IsSuccess: true,
                Method: "manually_disabled",
                Message: stopped.Summary);
        }

        string? exe = _runner.FindRustDeskExecutable();
        if (string.IsNullOrWhiteSpace(exe))
        {
            RustDeskStatusSnapshot missing = await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
            return new RustDeskOperationResult(
                IsSuccess: false,
                Method: "not_installed",
                Message: missing.Summary);
        }

        return await SetEnabledAsync(true, "auto_start", cancellationToken).ConfigureAwait(false);
    }

    public async Task<RustDeskOperationResult> StartAsync(
        string triggerSource = "ui",
        CancellationToken cancellationToken = default)
    {
        if (_killSwitch.IsEngaged)
        {
            RecordAudit("rustdesk_start", triggerSource, false, "denied_kill_switch", "KillSwitchEngaged");
            return new RustDeskOperationResult(
                IsSuccess: false,
                Method: "blocked_kill_switch",
                Message: "Impossibile avviare RustDesk: lo Stop emergenza è attivo.");
        }

        string? exe = _runner.FindRustDeskExecutable();
        if (string.IsNullOrWhiteSpace(exe))
        {
            await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
            return new RustDeskOperationResult(
                IsSuccess: false,
                Method: "not_installed",
                Message: "RustDesk non è installato. Installalo prima con il pulsante 'Installa RustDesk'.");
        }

        if (!_runner.IsRustDeskProcessRunning())
        {
            bool started = _runner.StartDetached(exe, []);
            if (!started)
            {
                RecordAudit("rustdesk_start", triggerSource, false, "start_failed", "ProcessStartFailed");
                return new RustDeskOperationResult(
                    IsSuccess: false,
                    Method: "start_failed",
                    Message: "Impossibile avviare rustdesk.exe.");
            }

            lock (_gate)
            {
                _startedByGrail = true;
            }

            // Brief wait so RustDesk initializes its ID file/socket before --get-id.
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(900), _timeProvider, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Continue to status check.
            }
        }

        RustDeskStatusSnapshot snapshot = await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
        RecordAudit("rustdesk_start", triggerSource, snapshot.IsRunning, snapshot.IsRunning ? "started" : "pending", $"HasId={snapshot.DeviceId is not null}");
        return new RustDeskOperationResult(
            IsSuccess: true,
            Method: "process_started",
            Message: snapshot.DeviceId is not null
                ? $"RustDesk avviato. ID: {snapshot.DeviceId}"
                : "RustDesk avviato. Premi 'Verifica stato' tra qualche secondo se l'ID non compare subito.");
    }

    /// <summary>
    /// Opens the installed RustDesk desktop window (without changing the background auto-start preference).
    /// </summary>
    public async Task<RustDeskOperationResult> OpenAppAsync(
        string triggerSource = "ui_open",
        CancellationToken cancellationToken = default)
    {
        if (_killSwitch.IsEngaged)
        {
            RecordAudit("rustdesk_open", triggerSource, false, "denied_kill_switch", "KillSwitchEngaged");
            return new RustDeskOperationResult(
                IsSuccess: false,
                Method: "blocked_kill_switch",
                Message: "Impossibile aprire RustDesk: lo Stop emergenza è attivo.");
        }

        string? exe = _runner.FindRustDeskExecutable();
        if (string.IsNullOrWhiteSpace(exe))
        {
            await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
            return new RustDeskOperationResult(
                IsSuccess: false,
                Method: "not_installed",
                Message: "RustDesk non è ancora installato su questo PC. Premi 'Installa RustDesk (automatico)' per installarlo.");
        }

        bool started = _runner.StartDetached(exe, []);
        if (!started)
        {
            RecordAudit("rustdesk_open", triggerSource, false, "open_failed", "ProcessStartFailed");
            return new RustDeskOperationResult(
                IsSuccess: false,
                Method: "open_failed",
                Message: "Impossibile aprire la finestra di RustDesk.");
        }

        RustDeskStatusSnapshot snapshot = await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
        RecordAudit("rustdesk_open", triggerSource, true, "opened", $"HasId={snapshot.DeviceId is not null}");
        return new RustDeskOperationResult(
            IsSuccess: true,
            Method: "app_opened",
            Message: snapshot.DeviceId is not null
                ? $"RustDesk aperto. ID di questo PC: {snapshot.DeviceId}"
                : "RustDesk aperto. Controlla l'ID nella finestra di RustDesk.");
    }

    public bool OpenOfficialMobileLink(string url, string triggerSource = "ui_mobile_guide")
    {
        if (!string.Equals(url, OfficialAndroidApkReleasesUrl, StringComparison.Ordinal) &&
            !string.Equals(url, OfficialIosAppStoreUrl, StringComparison.Ordinal))
        {
            return false;
        }

        bool opened = _runner.OpenUrl(url);
        RecordAudit("rustdesk_mobile_link", triggerSource, opened, opened ? "opened" : "failed", "ExternalOfficialUrl");
        return opened;
    }

    public async Task<RustDeskOperationResult> StopAsync(
        string triggerSource = "ui",
        CancellationToken cancellationToken = default)
    {
        (int stoppedCount, bool remainingElevated) = _runner.StopUserProcesses();
        lock (_gate)
        {
            _startedByGrail = false;
        }

        bool serviceStillRunning = await _runner.IsRustDeskServiceRunningAsync(cancellationToken).ConfigureAwait(false);
        await CheckStatusAsync(cancellationToken).ConfigureAwait(false);

        if (serviceStillRunning || remainingElevated)
        {
            RecordAudit("rustdesk_stop", triggerSource, true, "partial_service_running", $"Stopped={stoppedCount};ServiceRunning={serviceStillRunning}");
            return new RustDeskOperationResult(
                IsSuccess: true,
                Method: "partial_elevation_required",
                RequiresElevation: true,
                Message: "Interfaccia RustDesk chiusa, ma il servizio di sistema RustDesk è ancora attivo (richiede privilegi amministratore Windows per fermarlo da Servizi o dall'app RustDesk).");
        }

        RecordAudit("rustdesk_stop", triggerSource, true, "stopped", $"Stopped={stoppedCount}");
        return new RustDeskOperationResult(
            IsSuccess: true,
            Method: "stopped",
            Message: stoppedCount > 0
                ? "RustDesk fermato: nessun processo attivo in memoria."
                : "RustDesk era già fermo.");
    }

    public async Task<RustDeskOperationResult> ApplyPermanentPasswordAsync(
        string password,
        CancellationToken cancellationToken = default)
    {
        (bool isValid, string? error) = _configStore.ValidatePassword(password);
        if (!isValid)
        {
            return new RustDeskOperationResult(false, "validation_error", error!);
        }

        _configStore.SavePermanentPassword(password);

        string? exe = _runner.FindRustDeskExecutable();
        if (string.IsNullOrWhiteSpace(exe))
        {
            await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
            RecordAudit("rustdesk_password", "ui", true, "saved_dpapi_only", "RustDeskNotInstalled");
            return new RustDeskOperationResult(
                IsSuccess: true,
                Method: "saved_dpapi_only",
                Message: "Password permanente salvata in modo cifrato su questo PC. Verrà applicata dopo l'installazione di RustDesk.");
        }

        RustDeskCommandOutput output = await _runner
            .RunAsync(exe, ["--password", password], TimeSpan.FromSeconds(10), cancellationToken)
            .ConfigureAwait(false);

        await CheckStatusAsync(cancellationToken).ConfigureAwait(false);

        string combined = $"{output.StdOut} {output.StdErr}";
        bool permissionIssue = combined.Contains("access", StringComparison.OrdinalIgnoreCase) &&
                               combined.Contains("denied", StringComparison.OrdinalIgnoreCase) ||
                               combined.Contains("admin", StringComparison.OrdinalIgnoreCase) ||
                               combined.Contains("elevation", StringComparison.OrdinalIgnoreCase);

        if (output.Started && output.ExitCode == 0 && !permissionIssue)
        {
            RecordAudit("rustdesk_password", "ui", true, "applied", "AppliedViaCli=true");
            return new RustDeskOperationResult(
                IsSuccess: true,
                Method: "cli_applied",
                Message: "Password permanente cifrata su questo PC e applicata a RustDesk. Non viene mai inviata alla dashboard.");
        }

        RecordAudit("rustdesk_password", "ui", true, "saved_needs_manual_or_uac", $"ExitCode={output.ExitCode}");
        return new RustDeskOperationResult(
            IsSuccess: true,
            Method: "saved_needs_elevation",
            RequiresElevation: true,
            Message: "Password salvata in modo cifrato in Grail, ma RustDesk richiede privilegi amministratore per aggiornarla da riga di comando. Copiala con 'Copia password' e incollala in RustDesk → Impostazioni → Sicurezza → Imposta password permanente.");
    }

    public async Task<RustDeskOperationResult> ClearPermanentPasswordAsync(CancellationToken cancellationToken = default)
    {
        _configStore.ClearPermanentPassword();
        await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
        RecordAudit("rustdesk_password", "ui", true, "cleared_local", "RemovedDpapi=true");
        return new RustDeskOperationResult(
            IsSuccess: true,
            Method: "cleared",
            Message: "Password rimossa da Grail. Se vuoi disabilitare l'accesso non presidiato, rimuovila anche nelle impostazioni di RustDesk.");
    }

    public async Task<RustDeskOperationResult> ApplyServerConfigAsync(
        bool useCustomServer,
        string? idServer,
        string? relayServer,
        string? publicKey,
        CancellationToken cancellationToken = default)
    {
        string normalizedId = (idServer ?? string.Empty).Trim();
        string normalizedRelay = (relayServer ?? string.Empty).Trim();
        string normalizedKey = (publicKey ?? string.Empty).Trim();

        if (useCustomServer)
        {
            (bool idOk, string? idErr) = RustDeskConfigStore.ValidateServerHost(normalizedId, "l'ID server (hbbs)", required: true);
            if (!idOk)
            {
                return new RustDeskOperationResult(false, "validation_error", idErr!);
            }

            (bool relayOk, string? relayErr) = RustDeskConfigStore.ValidateServerHost(normalizedRelay, "il Relay server (hbbr)", required: false);
            if (!relayOk)
            {
                return new RustDeskOperationResult(false, "validation_error", relayErr!);
            }
        }

        RustDeskSettings current = _configStore.LoadSettings();
        RustDeskSettings updated = current with
        {
            UseCustomServer = useCustomServer,
            CustomIdServer = normalizedId,
            CustomRelayServer = normalizedRelay,
            CustomServerKey = normalizedKey
        };
        _configStore.SaveSettings(updated);

        string? exe = _runner.FindRustDeskExecutable();
        if (string.IsNullOrWhiteSpace(exe))
        {
            await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
            return new RustDeskOperationResult(
                IsSuccess: true,
                Method: "saved_only",
                Message: useCustomServer
                    ? "Impostazioni server proprio salvate. Installa RustDesk per applicarle."
                    : "Ripristinato l'uso dei server pubblici gratuiti RustDesk.");
        }

        // RustDesk official CLI --config accepts a reversed base64-encoded JSON string or config token.
        // We encode standard JSON {host, relay, key, api} and report honestly if manual paste is needed.
        string configJson = JsonSerializer.Serialize(new
        {
            host = useCustomServer ? normalizedId : string.Empty,
            relay = useCustomServer ? normalizedRelay : string.Empty,
            key = useCustomServer ? normalizedKey : string.Empty,
            api = string.Empty
        });
        string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(configJson));

        RustDeskCommandOutput output = await _runner
            .RunAsync(exe, ["--config", b64], TimeSpan.FromSeconds(8), cancellationToken)
            .ConfigureAwait(false);

        await CheckStatusAsync(cancellationToken).ConfigureAwait(false);
        RecordAudit("rustdesk_server_config", "ui", true, useCustomServer ? "custom_saved" : "public_saved", $"CliExit={output.ExitCode}");

        if (output.Started && output.ExitCode == 0)
        {
            return new RustDeskOperationResult(
                IsSuccess: true,
                Method: "cli_applied",
                Message: useCustomServer
                    ? $"Server proprio configurato ({normalizedId}). Ricorda di impostare lo stesso server anche nell'app RustDesk sul telefono."
                    : "Ripristinati i server pubblici gratuiti RustDesk.");
        }

        return new RustDeskOperationResult(
            IsSuccess: true,
            Method: "saved_manual_hint",
            Message: useCustomServer
                ? $"Preferenza salvata in Grail ({normalizedId}), ma RustDesk non ha accettato --config automaticamente. Inserisci gli stessi valori in RustDesk → Impostazioni → Rete → Server ID/Relay (e sul telefono)."
                : "Preferenza salvata in Grail. Se avevi impostato un server proprio in RustDesk, svuota i campi in RustDesk → Impostazioni → Rete → Server ID/Relay.");
    }

    public static string? TryNormalizeRustDeskId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string? bestLine = null;
        foreach (string line in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string compact = line.Replace(" ", string.Empty, StringComparison.Ordinal);
            if (compact.Length is < 6 or > 32)
            {
                continue;
            }

            bool allSafe = true;
            foreach (char c in compact)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c != '-')
                {
                    allSafe = false;
                    break;
                }
            }

            if (allSafe)
            {
                bestLine = compact;
                break;
            }
        }

        return bestLine;
    }

    private void OnKillSwitchStateChanged(object? sender, bool isEngaged)
    {
        if (_disposed || !isEngaged)
        {
            return;
        }

        _runner.StopUserProcesses();
        lock (_gate)
        {
            _startedByGrail = false;
        }

        RecordAudit("rustdesk_kill_switch", "kill_switch", true, "stopped_emergency", "StoppedOnKillSwitch");
        _ = CheckStatusAsync();
    }

    private RustDeskStatusSnapshot PublishStatus(RustDeskStatusSnapshot snapshot)
    {
        lock (_gate)
        {
            _lastStatus = snapshot;
        }

        StatusChanged?.Invoke(this, snapshot);
        return snapshot;
    }

    private void RecordAudit(string operation, string triggerSource, bool isSuccess, string outcome, string summary)
    {
        _auditStore?.RecordAgentLinkAudit(
            operation: operation,
            triggerSource: triggerSource,
            isSuccess: isSuccess,
            httpStatusCode: null,
            messageId: null,
            outcome: outcome,
            itemsCount: 0,
            summary: summary);
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _killSwitch.StateChanged -= OnKillSwitchStateChanged;

        bool shouldStop;
        lock (_gate)
        {
            shouldStop = _startedByGrail;
            _startedByGrail = false;
        }

        if (shouldStop)
        {
            _runner.StopUserProcesses();
        }

        return ValueTask.CompletedTask;
    }
}
