# Progress

Diario di Antigravity. Una voce per task, la più recente in alto.

Formato:
## Task N — titolo (data)
- Fatto:
- File toccati:
- Test:
- Problemi aperti:
- Prossima mossa proposta:

## Task 1 (fix revisione) — ProjectReference tra progetti (2026-12-15)
- Fatto: Letto `REVIEW.md` (commit `7b4bda7`) e applicate le correzioni richieste da Adolf Muser: aggiunti i `ProjectReference` mancanti in `App` (`-> Core, Tools`), `Tools` (`-> Core`), `McpServer` (`-> Core, Tools`) e `Tests` (`-> Core, Tools, McpServer`). Causa della perdita nel primo commit: l'auto-save dei tab `.csproj` nell'IDE aveva sovrascritto le modifiche fatte da CLI `dotnet add reference` prima del commit. Valutata anche la nota minore su `McpServer` (`net10.0` vs `net10.0-windows`): mantenuto `net10.0-windows` perché `McpServer` referenzia `Tools` (`net10.0-windows`) e NuGet/MSBuild (`NU1201`) non consente a un progetto `net10.0` di referenziare un target `net10.0-windows`.
- File toccati: `src/GeminiForWindows.App/GeminiForWindows.App.csproj`, `src/GeminiForWindows.Tools/GeminiForWindows.Tools.csproj`, `src/GeminiForWindows.McpServer/GeminiForWindows.McpServer.csproj`, `tests/GeminiForWindows.Tests/GeminiForWindows.Tests.csproj`, `PROGRESS.md`.
- Test: `dotnet build GeminiForWindows.slnx -c Debug --no-incremental` (0 warning, 0 errori); `dotnet build GeminiForWindows.slnx -c Release --no-incremental` (0 warning, 0 errori); `dotnet test GeminiForWindows.slnx -c Release --no-build` (`2/2` passati). Verificata presenza effettiva dei `ProjectReference` nel commit via `git show HEAD`.
- Problemi aperti: Nessuno.
- Prossima mossa proposta: Push/merge di `task/1-solution-setup` approvato da Lorenzo, poi apertura nuovo branch per Task 2 (chiave Gemini API fuori dal repo via env/DPAPI + test connessione free tier).

## Task 1 — Solution Visual Studio (2026-12-15)
- Fatto: Letti `PLAN.md`, `AGENTS.md`, `TASKS.md` e `REVIEW.md` (nessuna indicazione pregressa in `REVIEW.md`). Creato branch dedicato `task/1-solution-setup`. Creato `Directory.Build.props` (`Nullable`, `ImplicitUsings`, `TreatWarningsAsErrors`). Creati e collegati in `GeminiForWindows.slnx` i 5 progetti su `.NET 10 LTS` (`Core` su `net10.0`, `App`, `Tools`, `McpServer`, `Tests` su `net10.0-windows`): `App` (WPF shell minima), `Core` (`AppInfo`), `Tools` (`ToolsCatalog`), `McpServer` (`Program` stub su stderr), `Tests` (`SolutionSmokeTests` xUnit con verifica metadati e separazione `Core` da assembly WPF). Aggiornato `README.md` con struttura, prerequisiti e comandi di build/test/avvio, e stato Task 1 portato a `review` in `TASKS.md`.
- File toccati: `Directory.Build.props`, `GeminiForWindows.slnx`, `README.md`, `TASKS.md`, `PROGRESS.md`, `src/GeminiForWindows.App/*`, `src/GeminiForWindows.Core/*`, `src/GeminiForWindows.Tools/*`, `src/GeminiForWindows.McpServer/*`, `tests/GeminiForWindows.Tests/*`.
- Test: `dotnet build GeminiForWindows.slnx -c Debug` (0 warning, 0 errori); `dotnet build GeminiForWindows.slnx -c Release` (0 warning, 0 errori); `dotnet test GeminiForWindows.slnx -c Release --no-build` (`2/2` passati in `SolutionSmokeTests`).
- Problemi aperti: Nessuno bloccante. (Nota: `src/GeminiForWindows.App` non ha eseguito un avvio finestra GUI interattivo in sessione headless; verificata compilazione XAML/BAML in Debug e Release).
- Prossima mossa proposta: Revisione di Adolf Muser su `task/1-solution-setup`, approvazione merge di Lorenzo, poi avvio Task 2 (configurazione chiave Gemini API da env/DPAPI e test connessione free tier).
