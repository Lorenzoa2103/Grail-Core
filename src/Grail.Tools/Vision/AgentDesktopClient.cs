using System.Diagnostics;
using Grail.Core.Vision;

namespace Grail.Tools.Vision;

/// <summary>
/// Esegue il binario nativo agent-desktop incluso nel pacchetto Grail
/// (Vercel Labs, Apache-2.0). Silenzioso: nessun account, nessuna
/// installazione separata, niente Node/npm, niente PATH di sistema:
/// si cerca solo il binario incluso accanto a Grail (o override esplicito
/// per sviluppo/test). Argomenti solo via ArgumentList, mai shell libera.
/// Il binario upstream e' non firmato: SmartScreen puo' avvisare e
/// Smart App Control su Windows 11 pulito puo' bloccarlo; in quel caso
/// l'errore viene dichiarato, senza ripiegare su screenshot.
/// </summary>
public interface IAgentDesktopRunner
{
    string Run(IReadOnlyList<string> arguments, int timeoutMs, CancellationToken cancellationToken);
}

public sealed class AgentDesktopClient : IAgentDesktopRunner
{
    public const string BinaryFileName = "agent-desktop.exe";
    public const string OverrideEnvVar = "GRAIL_AGENT_DESKTOP_PATH";
    private const int MaxOutputChars = 4_000_000;

    private readonly string? _explicitPath;
    private readonly string _baseDirectory;

    public AgentDesktopClient(string? explicitPath = null, string? baseDirectory = null)
    {
        _explicitPath = explicitPath;
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
    }

    /// <summary>Percorsi inclusi cercati, in ordine. Mai PATH/npm.</summary>
    public IReadOnlyList<string> CandidatePaths()
    {
        var candidates = new List<string>();
        string? overridePath = _explicitPath ?? Environment.GetEnvironmentVariable(OverrideEnvVar);
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            candidates.Add(overridePath.Trim());
        }

        candidates.Add(Path.Combine(_baseDirectory, "agent-desktop", BinaryFileName));
        candidates.Add(Path.Combine(_baseDirectory, BinaryFileName));
        candidates.Add(Path.Combine(_baseDirectory, "runtime", "agent-desktop", BinaryFileName));
        return candidates;
    }

    public string? ResolveBinaryPath() => CandidatePaths().FirstOrDefault(File.Exists);

    public string Run(IReadOnlyList<string> arguments, int timeoutMs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string? binary = ResolveBinaryPath();
        if (binary is null)
        {
            throw new AgentDesktopUnavailableException(
                "Occhi non disponibili: il componente incluso agent-desktop non e' presente nel pacchetto Grail " +
                "(atteso in agent-desktop/agent-desktop.exe accanto a Grail). Nessuna lettura schermo possibile; " +
                "nessun ripiego su immagini.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = binary,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(binary) ?? _baseDirectory
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new AgentDesktopUnavailableException(
                    "Occhi non disponibili: agent-desktop incluso non si e' avviato.");
            }
        }
        catch (AgentDesktopUnavailableException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Blocco tipico: Smart App Control / antivirus sul binario non firmato.
            throw new AgentDesktopUnavailableException(
                $"Occhi non disponibili: Windows ha impedito l'avvio di agent-desktop incluso ({ex.GetType().Name}). " +
                "Il binario upstream e' non firmato: su Windows 11 pulito Smart App Control puo' bloccarlo. " +
                "Nessun ripiego su immagini.");
        }

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        int effectiveTimeout = Math.Clamp(timeoutMs, 500, 60_000) + 5_000;
        try
        {
            if (!process.WaitForExit(effectiveTimeout))
            {
                TryKill(process);
                throw new AgentDesktopUnavailableException(
                    $"Occhi: agent-desktop non ha risposto entro {effectiveTimeout / 1000} s; lettura interrotta e dichiarata.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            string stdout = stdoutTask.GetAwaiter().GetResult();
            _ = stderrTask.GetAwaiter().GetResult();
            if (stdout.Length > MaxOutputChars)
            {
                stdout = stdout[..MaxOutputChars];
            }

            if (string.IsNullOrWhiteSpace(stdout))
            {
                throw new AgentDesktopUnavailableException(
                    $"Occhi: agent-desktop e' uscito senza output (codice {process.ExitCode}); possibile blocco Smart App Control/antivirus sul binario non firmato.");
            }

            return stdout;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
    }

    private static void TryKill(Process process)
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
            // Best effort: il timeout e' gia' dichiarato al chiamante.
        }
    }
}
