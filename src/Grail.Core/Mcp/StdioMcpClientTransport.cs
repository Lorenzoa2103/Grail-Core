using System.Diagnostics;
using System.Text;

namespace Grail.Core.Mcp;

/// <summary>
/// Launches a local MCP server over stdio using <see cref="ProcessStartInfo.ArgumentList"/> (UseShellExecute = false).
/// Uses UTF-8 without BOM for reliable newline-delimited JSON-RPC 2.0 on Windows.
/// </summary>
public sealed class StdioMcpClientTransport : IMcpClientTransport
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _command;
    private readonly IReadOnlyList<string> _arguments;
    private readonly string? _workingDirectory;
    private readonly IReadOnlyDictionary<string, string> _environmentVariables;
    private Process? _process;
    private StreamWriter? _stdin;
    private StreamReader? _stdout;
    private bool _disposed;

    public bool IsConnected => !_disposed && _process is { HasExited: false } && _stdin is not null && _stdout is not null;

    public StdioMcpClientTransport(
        string command,
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environmentVariables = null)
    {
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _arguments = arguments ?? throw new ArgumentNullException(nameof(arguments));
        _workingDirectory = workingDirectory;
        _environmentVariables = environmentVariables ?? new Dictionary<string, string>();
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (_process is not null)
        {
            return Task.CompletedTask;
        }

        var psi = new ProcessStartInfo
        {
            FileName = _command,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        if (!string.IsNullOrWhiteSpace(_workingDirectory))
        {
            psi.WorkingDirectory = _workingDirectory;
        }

        foreach (string arg in _arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        // Official secret channel for child MCP servers (Task 67 Playwright
        // token): environment of this process only, never arguments/URLs/logs.
        foreach ((string name, string value) in _environmentVariables)
        {
            if (!string.IsNullOrWhiteSpace(name) &&
                !name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '='))
            {
                psi.Environment[name] = value;
            }
        }

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException("Impossibile avviare il processo del server MCP.");
        }

        _process = process;
        _stdin = new StreamWriter(process.StandardInput.BaseStream, Utf8NoBom, bufferSize: 4096, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };
        _stdout = new StreamReader(process.StandardOutput.BaseStream, Utf8NoBom, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);

        // Drain stderr asynchronously so the child process cannot deadlock on a full pipe buffer.
        _ = Task.Run(async () =>
        {
            try
            {
                while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is not null)
                {
                    // Intentionally discarded (never log raw external server stderr that might contain sensitive data).
                }
            }
            catch
            {
                // Ignore teardown errors.
            }
        }, CancellationToken.None);

        return Task.CompletedTask;
    }

    public async Task SendLineAsync(string jsonLine, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_stdin is null || _process is null || _process.HasExited)
        {
            throw new InvalidOperationException("Connessione stdio MCP non attiva.");
        }

        await _stdin.WriteLineAsync(jsonLine.AsMemory(), cancellationToken).ConfigureAwait(false);
        await _stdin.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> ReadLineAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_stdout is null)
        {
            return null;
        }

        string? line = await _stdout.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        if (line is { Length: > McpClientDefaults.MaxResponseLineChars })
        {
            throw new InvalidOperationException("Risposta JSON-RPC MCP oltre il limite massimo consentito.");
        }

        return line;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        try { _stdin?.Dispose(); } catch { }
        try { _stdout?.Dispose(); } catch { }

        if (_process is not null)
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore already-exited or permission race.
            }

            try { _process.Dispose(); } catch { }
            _process = null;
        }

        _stdin = null;
        _stdout = null;
        return ValueTask.CompletedTask;
    }
}

