# Progress

Diario di Antigravity. Una voce per task, la più recente in alto.

Formato:
## Task N — titolo (data)
- Fatto:
- File toccati:
- Test:
- Problemi aperti:
- Prossima mossa proposta:

## Task 2 — Configurazione chiave Gemini API e test connessione free tier (2026-12-16)
- Fatto: Letti `REVIEW.md` (commit `44ae8c3`) e `TASKS.md`, allineato `master` locale e creato il branch dedicato `task/2-gemini-api-config`. Implementato `SecretRedactor` (redazione segreti da messaggi/errori), `GeminiApiKeyStore` (`Core`) con risoluzione prioritaria da `GEMINI_API_KEY` (processo/utente) oppure file DPAPI fuori dal repo (`%LOCALAPPDATA%\GeminiForWindows\gemini_api_key.dpapi`), `DpapiByteProtector` (`Tools`, pacchetto `System.Security.Cryptography.ProtectedData` `10.0.15`, `DataProtectionScope.CurrentUser`), e `GeminiClient` REST su Interactions API (`POST /v1beta/interactions` con header `x-goog-api-key`, `store: false`, modello economico di default `gemini-3.5-flash-lite` sovrascrivibile con `GEMINI_MODEL`, gestione chiara di chiave mancante, `401`/`403`/`400 API_KEY_INVALID`, `429` con eventuale `Retry-After` e timeout/rete). Aggiunta UI minima in `MainWindow` WPF per salvare/rimuovere la chiave in DPAPI e lanciare il test di connessione free tier, aggiornati `README.md` e `TASKS.md` (Task 1 `done`, Task 2 `review`). Nessun segreto in codice, repo, test o log.
- File toccati: `src/GeminiForWindows.Core/Security/SecretRedactor.cs`, `src/GeminiForWindows.Core/Config/GeminiApiKeyStore.cs`, `src/GeminiForWindows.Core/Gemini/GeminiClient.cs`, `src/GeminiForWindows.Tools/GeminiForWindows.Tools.csproj`, `src/GeminiForWindows.Tools/Security/DpapiByteProtector.cs`, `src/GeminiForWindows.App/MainWindow.xaml`, `src/GeminiForWindows.App/MainWindow.xaml.cs`, `tests/GeminiForWindows.Tests/GeminiApiKeyStoreTests.cs`, `tests/GeminiForWindows.Tests/GeminiClientTests.cs`, `README.md`, `TASKS.md`, `PROGRESS.md`.
- Test: `dotnet build GeminiForWindows.slnx -c Debug --no-incremental` (0 warning, 0 errori); `dotnet build GeminiForWindows.slnx -c Release --no-incremental` (0 warning, 0 errori); `dotnet test GeminiForWindows.slnx -c Release --no-build` (`12/12` passati: `SolutionSmokeTests` 2, `GeminiApiKeyStoreTests` 4 con round-trip DPAPI reale su file temporaneo, `GeminiClientTests` 5 unit/stub + 1 test live opt-in `OptInLiveCheck` inattivo perché `GEMINI_LIVE_TEST` non impostato).
- Problemi aperti: Il test di connessione live verso Google AI Studio non è stato eseguito perché la chiave reale verrà inserita localmente da Lorenzo.
- Prossima mossa proposta: Lorenzo inserisce la propria chiave Gemini (via app WPF in DPAPI o `GEMINI_API_KEY`) e verifica il test live (`OptInLiveCheck` o pulsante UI), quindi push di `task/2-gemini-api-config` per la revisione di Adolf Muser e merge su `master` approvato da Lorenzo; poi Task 3 (chat testuale minima in WPF + SQLite).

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
