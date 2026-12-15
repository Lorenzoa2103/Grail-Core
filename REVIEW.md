# Review

Revisioni e indicazioni di Adolf Muser. Una voce per revisione, la più recente in alto.

## Chiusura task 1 (2026-12-15)
- Va bene: fix ProjectReference applicato come richiesto (App -> Core, Tools; Tools -> Core; McpServer -> Core, Tools; Tests -> Core, Tools, McpServer) e verificato sui .csproj in master dopo il merge della PR #1. Task 1 chiuso.
- Da correggere: niente di bloccante. Solo igiene: PROGRESS.md non registra il commit di fix; dalla prossima volta ogni commit di correzione va annotato in PROGRESS.md con build/test rieseguiti.
- Prossimo task consigliato: Task 2 su nuovo branch task/2-gemini-api-config: chiave Gemini API da variabile d'ambiente o DPAPI, mai in repo/log; test di connessione free tier con modello economico; gestione errori 401/429 con messaggi chiari; nessun segreto in PROGRESS.md.
- Verdetto: approvato, si procede col Task 2.

## Revisione task 1 — Solution Visual Studio (2026-12-15)
- Va bene: branch dedicato e un solo commit pulito; 5 progetti come da piano (App WPF, Core, Tools, McpServer, Tests) su .NET 10; Core su net10.0 senza dipendenze Windows, scelta giusta per riuso e test; Directory.Build.props con Nullable, ImplicitUsings e TreatWarningsAsErrors; build Debug/Release e test 2/2 riportati in PROGRESS.md con formato corretto; onesta la nota sulla GUI non avviata in headless.
- Da correggere (prima del merge, piccolo commit sullo stesso branch): mancano i ProjectReference tra i progetti. App non referenzia Core/Tools, Tools e McpServer non referenziano Core, Tests non referenzia Core/Tools: così la solution compila ma l'architettura non è collegata e i test non possono esercitare Core direttamente. Aggiungere: App -> Core, Tools; Tools -> Core; McpServer -> Core, Tools; Tests -> Core, Tools. Poi rebuild + test e aggiorna PROGRESS.md. Minore, non bloccante: valuta McpServer su net10.0 invece di net10.0-windows finché non usa API Windows.
- Prossimo task consigliato: dopo il fix e il merge approvato da Lorenzo, Task 2 (chiave Gemini API da env/DPAPI fuori dal repo, test connessione free tier). Nessun segreto in repo, log o PROGRESS.md.
- Verdetto: approvato con la correzione sopra; merge a Lorenzo.

Formato:
## Revisione task N (data)
- Va bene:
- Da correggere:
- Prossimo task consigliato:
