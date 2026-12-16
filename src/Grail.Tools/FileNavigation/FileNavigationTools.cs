using System.Text.Json;
using Grail.Core.FileNavigation;
using Grail.Core.Tools;
using Grail.Tools.System;

namespace Grail.Tools.FileNavigation;

/// <summary>
/// Lists immediate entries of an authorized folder in read-only mode (no file contents, bounded and redacted).
/// </summary>
public sealed class ListDirectoryTool(FileNavigationService service) : IAgentTool
{
    private readonly FileNavigationService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "list_directory",
        Description: "Elenca cartelle e file (solo metadati: nome, tipo, dimensione, data) dentro una cartella autorizzata in sola lettura. " +
                     "Accetta un percorso completo autorizzato oppure un nome/alias di cartella autorizzata (es. 'Documenti', 'Desktop', 'Download'). " +
                     "Se 'path' è omesso, elenca le cartelle autorizzate configurate. Non legge mai il contenuto dei file.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "path": {
                  "type": "string",
                  "description": "Percorso o nome della cartella autorizzata da elencare (es. 'Documenti' o 'C:\\Users\\...\\Documents'). Ometti per vedere l'elenco delle cartelle autorizzate."
                },
                "max_entries": {
                  "type": "integer",
                  "description": "Numero massimo di voci da restituire (default 50, massimo 200)."
                }
              }
            }
            """));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetOptionalFilter(arguments, "path", FileNavigationDefaults.MaxPathLength, out string? path, out string? pathErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, pathErr));
        }

        if (!ToolArgumentParser.TryGetClampedInt(
                arguments,
                "max_entries",
                FileNavigationDefaults.DefaultMaxEntries,
                1,
                FileNavigationDefaults.HardMaxEntries,
                out int maxEntries,
                out string? maxErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, maxErr));
        }

        DirectoryListingResult result = _service.ListDirectory(path, maxEntries);
        if (!result.IsSuccess)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, result.ErrorMessage));
        }

        string json = JsonSerializer.Serialize(new
        {
            path = result.ResolvedDisplayPath,
            total_returned = result.TotalReturned,
            truncated = result.Truncated,
            truncation_reason = result.TruncationReason,
            hidden_sensitive_count = result.HiddenSensitiveCount,
            entries = result.Entries.Select(static e => new
            {
                name = e.Name,
                kind = e.Kind,
                size_bytes = e.SizeBytes,
                last_modified_utc = e.LastModifiedUtc.ToString("O"),
                extension = e.Extension,
                relative_path = e.RelativePath,
                path = e.DisplayPath
            })
        });

        return Task.FromResult(new ToolExecutionResult(true, json));
    }
}

/// <summary>
/// Searches files and folders by name (substring or * / ? wildcard) strictly within authorized folders.
/// </summary>
public sealed class SearchFilesTool(FileNavigationService service) : IAgentTool
{
    private readonly FileNavigationService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "search_files",
        Description: "Cerca file o cartelle per nome (sottostringa o pattern con '*'/'?') esclusivamente dentro le cartelle autorizzate in sola lettura. " +
                     "Restituisce solo metadati (nome, percorso, tipo, dimensione, data), con limite massimo e indicazione se troncato. Non legge il contenuto dei file.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "query": {
                  "type": "string",
                  "description": "Testo contenuto nel nome o pattern (es. 'fattura', '*.pdf', 'contratto*')."
                },
                "path": {
                  "type": "string",
                  "description": "Cartella autorizzata opzionale in cui limitare la ricerca (es. 'Documenti'). Se omesso, cerca in tutte le cartelle autorizzate."
                },
                "max_entries": {
                  "type": "integer",
                  "description": "Numero massimo di risultati (default 50, massimo 200)."
                },
                "max_depth": {
                  "type": "integer",
                  "description": "Profondità massima delle sottocartelle (default 4, massimo 8)."
                }
              },
              "required": ["query"]
            }
            """));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "query", FileNavigationDefaults.MaxQueryLength, out string query, out string? qErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, qErr));
        }

        if (!ToolArgumentParser.TryGetOptionalFilter(arguments, "path", FileNavigationDefaults.MaxPathLength, out string? path, out string? pathErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, pathErr));
        }

        if (!ToolArgumentParser.TryGetClampedInt(
                arguments,
                "max_entries",
                FileNavigationDefaults.DefaultMaxEntries,
                1,
                FileNavigationDefaults.HardMaxEntries,
                out int maxEntries,
                out string? maxErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, maxErr));
        }

        if (!ToolArgumentParser.TryGetClampedInt(
                arguments,
                "max_depth",
                FileNavigationDefaults.DefaultMaxSearchDepth,
                0,
                FileNavigationDefaults.HardMaxSearchDepth,
                out int maxDepth,
                out string? depthErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, depthErr));
        }

        FileSearchResult result = _service.SearchFiles(query, path, maxEntries, maxDepth);
        if (!result.IsSuccess)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, result.ErrorMessage));
        }

        string json = JsonSerializer.Serialize(new
        {
            query = result.Query,
            scope = result.ScopeDisplayPath,
            total_returned = result.TotalReturned,
            truncated = result.Truncated,
            truncation_reason = result.TruncationReason,
            hidden_sensitive_count = result.HiddenSensitiveCount,
            matches = result.Matches.Select(static e => new
            {
                name = e.Name,
                kind = e.Kind,
                size_bytes = e.SizeBytes,
                last_modified_utc = e.LastModifiedUtc.ToString("O"),
                extension = e.Extension,
                relative_path = e.RelativePath,
                path = e.DisplayPath
            })
        });

        return Task.FromResult(new ToolExecutionResult(true, json));
    }
}

/// <summary>
/// Returns metadata (size, dates, type, attributes) for a file or folder inside an authorized folder.
/// Never reads file contents.
/// </summary>
public sealed class GetFileInfoTool(FileNavigationService service) : IAgentTool
{
    private readonly FileNavigationService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "get_file_info",
        Description: "Restituisce solo le informazioni di un file o di una cartella autorizzata (dimensione, date di creazione e modifica, tipo/estensione, sola lettura). " +
                     "Non legge mai il contenuto del file.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "path": {
                  "type": "string",
                  "description": "Percorso del file o della cartella autorizzata (es. 'Documenti/report.pdf' o percorso completo)."
                }
              },
              "required": ["path"]
            }
            """));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "path", FileNavigationDefaults.MaxPathLength, out string path, out string? pathErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, pathErr));
        }

        FileInfoResult result = _service.GetFileInfo(path);
        if (!result.IsSuccess || result.Entry is null)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, result.ErrorMessage));
        }

        FileSystemEntryInfo e = result.Entry;
        string json = JsonSerializer.Serialize(new
        {
            name = e.Name,
            kind = e.Kind,
            size_bytes = e.SizeBytes,
            created_utc = result.CreatedUtc?.ToString("O"),
            last_modified_utc = e.LastModifiedUtc.ToString("O"),
            extension = e.Extension,
            is_read_only = e.IsReadOnly,
            is_hidden = e.IsHidden,
            relative_path = e.RelativePath,
            path = e.DisplayPath
        });

        return Task.FromResult(new ToolExecutionResult(true, json));
    }
}

/// <summary>
/// Opens an authorized folder or selects an authorized file in Windows Explorer.
/// Requires local confirmation via PolicyEngine (ReversibleWrite).
/// </summary>
public sealed class OpenInExplorerTool(FileNavigationService service) : IAgentTool
{
    private readonly FileNavigationService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "open_in_explorer",
        Description: "Apre una cartella autorizzata oppure seleziona un file autorizzato in Esplora file di Windows. " +
                     "Accetta un percorso autorizzato o un alias autorizzato (es. 'Documenti'). Richiede sempre conferma locale prima di aprire Esplora file.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "path": {
                  "type": "string",
                  "description": "Cartella o file autorizzato da aprire/selezionare in Esplora file (es. 'Documenti' o percorso completo)."
                }
              },
              "required": ["path"]
            }
            """));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "path", FileNavigationDefaults.MaxPathLength, out string path, out string? pathErr))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, pathErr));
        }

        ExplorerOpenResult result = _service.OpenInExplorer(path);
        if (!result.IsSuccess)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, result.ErrorMessage));
        }

        string json = JsonSerializer.Serialize(new
        {
            opened = true,
            target_kind = result.TargetKind,
            path = result.DisplayPath,
            pid = result.ProcessId
        });

        return Task.FromResult(new ToolExecutionResult(true, json));
    }
}

