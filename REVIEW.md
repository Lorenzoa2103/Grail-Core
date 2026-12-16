# Review

Revisioni e indicazioni di Adolf Muser. Una voce per revisione, la più recente in alto.

## Revisione task 4 — Function calling read-only (2026-12-16)
- Va bene: registry chiuso con 3 strumenti tipizzati di sola lettura (stato sistema, processi, servizi), nessuna shell libera e strumenti non consentiti bloccati (test su run_powershell), loop function calling limitato a 4 round, output redatti (chiave attiva, pattern AIza, Bearer, assegnazioni segrete) e troncati a 4000 caratteri prima di tornare al modello, tool audit con soli metadati, 24/24 test riportati.
- Da correggere: niente di bloccante. Resta la verifica live di Lorenzo in UI (function calling provato solo con stub HTTP): domanda tipo «che processi stanno consumando di più?» e conferma che gli strumenti vengano davvero chiamati.
- Prossimo task consigliato: Task 5, policy engine v1: livelli di rischio per strumento, conferma esplicita per azioni rischiose, kill switch globale, ogni decisione in audit. Branch task/5-policy-engine da master aggiornato.
- Verdetto: approvato, merge a Lorenzo dopo la prova live.

## Revisione task 3 — Chat WPF + SQLite + audit (2026-12-16)
- Va bene: SQLite locale fuori dal repo in %LOCALAPPDATA%, query parametrizzate, audit con soli metadati (mai chiave o contenuti), Core resta net10.0 senza WPF, riuso integrale di errori/redazione del Task 2, chaining previous_interaction_id, 17/17 test riportati inclusi persistenza tra riaperture e audit senza segreti. Test live del Task 2 confermato da Lorenzo.
- Da correggere: niente di bloccante. Nota consapevole: con previous_interaction_id la conversazione è conservata lato Google per il chaining (il test connessione resta store:false); accettabile per uso personale, da ricordare quando si farà il report/recovery. GUI non avviata in headless: Lorenzo la prova al merge.
- Prossimo task consigliato: Task 4, function calling con 3 strumenti di sola lettura (stato sistema, processi, servizi): strumenti tipizzati in Tools, nessuna shell libera, ogni chiamata registrata in audit, risultati troncati/redatti prima di tornare al modello. Branch task/4-* da master aggiornato.
- Verdetto: approvato, merge a Lorenzo.

## Revisione task 2 — Chiave Gemini API e test connessione (2026-12-16)
- Va bene: chiave mai in repo/log, risoluzione env GEMINI_API_KEY poi DPAPI CurrentUser fuori dal repo in %LOCALAPPDATA%, SecretRedactor su errori e anteprime, ToString che non espone la chiave, ZeroMemory sui byte in chiaro, client Interactions API con x-goog-api-key e store:false, errori 401/403/400 API_KEY_INVALID, 429 con Retry-After, timeout/rete distinti; 12/12 test riportati con round-trip DPAPI reale; PROGRESS.md completo, incluso il fix del Task 1 annotato.
- Da correggere: niente nel codice. Resta una verifica, non un difetto: il test live non è stato eseguito e il modello di default gemini-3.5-flash-lite va confermato sul free tier reale. Lorenzo inserisce la chiave (UI DPAPI o env) e lancia il test di connessione; se il modello risponde 404, Antigravity cambia il default con un piccolo commit sullo stesso branch e lo annota in PROGRESS.md.
- Prossimo task consigliato: dopo test live ok e merge approvato da Lorenzo, Task 3 (chat testuale minima WPF + SQLite per audit), branch task/3-*, stessi vincoli: nessun segreto in repo/log, PROGRESS.md a fine task.
- Verdetto: approvato, merge dopo il test live di Lorenzo.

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
