# GeminiForWindows

Assistente PC personale per Windows: app desktop C#/WPF con agente Gemini via API e strumenti Windows tipizzati e sicuri, backend ASP.NET Core + Angular, report di stato/recovery sincronizzato in cloud.

Progetto personale di Lorenzo, costruito con Antigravity come sviluppatore principale e Adolf Muser come architetto/revisore.

Vedi `PLAN.md` per piano e decisioni, `TASKS.md` per i task, `AGENTS.md` per le regole di lavoro degli agenti.

## Struttura della Solution

Solution: `GeminiForWindows.slnx` (.NET 10 LTS, `Nullable` abilitato, `TreatWarningsAsErrors` attivo in `Directory.Build.props`).

- `src/GeminiForWindows.App` — App desktop WPF (`net10.0-windows`, progetto di avvio).
- `src/GeminiForWindows.Core` — Agent Core, modelli e logica applicativa separata dalla UI (`net10.0`).
- `src/GeminiForWindows.Tools` — Strumenti Windows tipizzati e validati (`net10.0-windows`).
- `src/GeminiForWindows.McpServer` — Server MCP per esporre gli strumenti PC ad Antigravity (`net10.0-windows`, stub per Fase 4).
- `tests/GeminiForWindows.Tests` — Test automatici xUnit (`net10.0-windows`).

## Prerequisiti

- Windows 10/11 (x64)
- .NET 10 SDK (o superiore con runtime Desktop `.NET 10`)
- Visual Studio 2022 (17.13+) o Visual Studio 2026 con workload **.NET desktop development** (opzionale se si usa la CLI `dotnet`)

## Build, Test e Avvio

```powershell
# Compilazione
dotnet build GeminiForWindows.slnx

# Esecuzione test
dotnet test GeminiForWindows.slnx

# Avvio dell'app WPF da CLI
dotnet run --project src/GeminiForWindows.App
```

Da Visual Studio: aprire `GeminiForWindows.slnx`, impostare `GeminiForWindows.App` come progetto di avvio e premere `F5`.
