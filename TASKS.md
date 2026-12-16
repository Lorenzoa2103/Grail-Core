# Task

Stati: `todo`, `doing`, `review`, `done`.

## Fase 0 — Fondamenta
- [x] 1. `done` — Solution Visual Studio: progetti App (WPF), Core, Tools, McpServer, Tests. Build pulita, README con istruzioni di avvio.
- [x] 2. `done` — Configurazione chiave Gemini API da variabile d'ambiente/DPAPI, mai nel repo. Test di connessione con modello free tier.
- [x] 3. `done` — Chat testuale minima nell'app WPF collegata a Gemini API, con storico in SQLite.
- [x] 4. `done` — Function calling con 3 strumenti di sola lettura: stato sistema (CPU/RAM/dischi), lista processi, lista servizi.
- [x] 5. `done` — Policy engine v1: livelli di rischio, conferma per azioni rischiose, audit log in SQLite, kill switch.

## Fase 1 — Assistente utile
- [x] 6. `done` — Strumenti: avvio app da allowlist, kill processo con conferma, Event Log, app installate, startup.
- [x] 7. `done` — Tray icon, hotkey globale, avvio con Windows opzionale.
- [x] 8. `done` — Voce in entrata e uscita (Gemini Live API).

## Fase 2 — Report e recovery
- [x] 9. `done` — Snapshot di stato (hardware, build Windows, driver, app, servizi, rete, dischi, errori) in JSON.
- [x] 10. `done` — Diff tra snapshot e hash chain dei report.
- [x] 11. `done` — Sync cifrata del report su cloud gratuito.

## Fase 3 — Backend e dashboard
- [x] 12. `done` — Backend ASP.NET Core: autenticazione, ricezione report, API AgentLink.
- [x] 13. `done` — Dashboard Angular: stato PC, report, diff, audit.

## Fase 4 — Collegamenti
- [x] 14. `done` — Server MCP che espone gli strumenti PC ad Antigravity.
- [x] 15. `done` — Ponte AgentLink con Adolf Muser (report in uscita, indicazioni in entrata).
- [x] 16. `done` — Chiamata ad Antigravity CLI (`agy`) per compiti di codice, con permessi stretti.

## Fase 5 — Potenza con cautela
- [ ] 17. `review` — Impostazioni Windows reversibili con undo.
- [ ] 18. `todo` — Helper elevato separato via named pipe con ACL.
- [ ] 19. `todo` — UI Automation (FlaUI); Computer Use con screenshot solo come fallback con conferma.

## Fase 6 — Sempre attivo e raggiungibile
- [ ] 20. `todo` — Backend e frontend sempre attivi in background come l'app: avvio automatico di tutti e tre all'accensione del PC (opt-in, tray/servizi utente, niente admin), riavvio in caso di crash, stato visibile.
- [ ] 21. `todo` — Frontend pubblicato su un dominio consultabile da remoto su cloud gratuito (valutare opzioni usate anche in ambito UniMoRe, es. Cloudflare Pages / Render / GitHub Pages), backend raggiungibile con CORS ristretto a quel dominio, nessun segreto nel bundle.

## Fase 7 — UI e usabilità
- [ ] 22. `todo` — Abbellimento UI app WPF e dashboard Angular (plugin/skill dedicati per Antigravity): layout più user friendly, tooltip che spiegano ogni funzionalità, tasto "?" in alto che apre GUIDA_ALL_USO.md.
- [ ] 23. `todo` — Automazioni UX: compilazione automatica dei campi (percorso AGY CLI rilevato, URL backend compilato appena il backend si attiva insieme all'app), tasto per creare un workspace di progetto per AGY CLI col relativo percorso già impostato, tasto per aprire il link del frontend, tasto per mandare un errore (es. blockedWorkspaceNotAllowed) alla chat Gemini, chat Gemini spostata a destra come pannello di controllo stile IDE, lucine rosse/verdi di stato per frontend, backend, API Gemini, sync repo GitHub, AGY CLI e AgentLink.

## Fase 8 — Refactor nome: Grail-Core
- [ ] 24. `todo` — Rinominare il progetto da GeminiForWindows a Grail-Core ovunque in locale, allineandolo al nome del repo GitHub: solution, progetti, namespace, cartelle `src/`, nomi eseguibili, titolo app, dashboard, backend, documenti (README, GUIDA_ALL_USO.md, PLAN, HANDOFF). Taglio netto, nessuna compatibilità col vecchio: niente fallback sui dati locali né sulle vecchie variabili d'ambiente. In GUIDA_ALL_USO.md istruzioni passo passo per Lorenzo per eliminare tutti i dati locali, variabili d'ambiente e segreti del vecchio nome e ripartire da capo: chiusura app da tray, cancellazione della cartella dati in %LOCALAPPDATA% (chiavi DPAPI, SQLite, snapshot, config sync/AgentLink/agy), rimozione variabili d'ambiente utente GEMINI_API_KEY, GEMINI_MODEL, GEMINI_LIVE_MODEL, GEMINI_AGENTLINK_API_KEY, GEMINI_MCP_CONFIRMATION_MODE, chiave Run di avvio automatico, revoca e rigenerazione token GitHub report e chiavi backend, nuova configurazione da zero col nome Grail-Core. Build e test verdi, nessun riferimento residuo a GeminiForWindows se non nella storia di PROGRESS/REVIEW.

## Fase 9 — Assistente vero sul PC
- [ ] 25. `todo` — Navigazione file tipizzata: elenco contenuti di cartelle autorizzate in sola lettura, apertura cartella in Esplora file, ricerca file per nome nelle cartelle autorizzate; niente lettura libera di file sensibili, redazione e troncamento output come gli altri strumenti.
- [ ] 26. `todo` — Strumento alimentazione `suspend_pc`: esecuzione di "Sospendi" di Windows (standby), più blocco schermo e ibernazione da lista chiusa. Eccezione decisa da Lorenzo il 2026-12-16: lo standby NON richiede conferma locale, così può essere comandato da remoto via AgentLink/Adolf; resta registrato in audit e bloccato dal kill switch. Ogni altra azione rischiosa continua a richiedere conferma.
- [ ] 27. `todo` — Wake up del PC da remoto: Wake-on-LAN con magic packet (da backend o dispositivo in rete locale), guida setup BIOS/scheda di rete/risparmio energetico Windows, verifica risveglio via AgentLink quando l'app torna online. Nota: a PC in standby l'app non gira, il risveglio non può partire dall'app stessa.
