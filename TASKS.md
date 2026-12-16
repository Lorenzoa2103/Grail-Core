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
- [ ] 20. `todo` — Backend e frontend sempre attivi in background come l'app: avvio automatico di tutti e tre all'accensione del PC (opt-in, tray/servizi utente, niente admin), riavvio in caso di crash, stato visibile con pallini rosso/verde in topbar.
- [ ] 21. `todo` — Frontend pubblicato su un dominio consultabile da remoto su cloud gratuito da decidere insieme a Lorenzo (valutare opzioni usate anche in ambito UniMoRe), CORS ristretto a quel dominio, nessun segreto nel bundle. All'avvio col PC, invio email a un indirizzo configurato nelle impostazioni con il link alla dashboard.

## Fase 7 — UI e usabilità
- [ ] 22. `todo` — Nuova UI app: sidebar laterale con sezioni, prima in alto e aperta di default la chat Gemini con history e sessioni; poi scheda repository GitHub report (spunta verde "Repository GitHub connesso con successo", Sincronizza ora, Verifica/Ripristina ultimo, backup automatici periodici con scelta intervallo), scheda AGY per chiedere codice o domande, scheda Muse/AgentLink (Invia riepilogo, Controlla indicazioni), scheda Impostazioni Windows, scheda Frontend con pulsante Apri dashboard. Topbar con pallini rosso/verde di stato per frontend, backend, API Gemini, sync GitHub, AGY CLI, AgentLink. Tooltip ovunque, tasto "?" che apre la guida.
- [ ] 23. `todo` — Impostazioni con rotella ingranaggio nella sidebar e configurazioni guidate: 1) chiave Gemini API con link a Google AI Studio; 2) sincronizzazione cifrata con link a GitHub e pulsante "?" con spiegazione passo passo; 3) AGY CLI con percorso rilevato e inserito in automatico e pulsante per creare e nominare una nuova cartella workspace; 4) ponte AgentLink/Muse con URL backend compilato in automatico, creazione chiave dall'app, pulsante "Chiave dimenticata?" e accesso alle variabili d'ambiente di Windows. Spunte di abilitazione mantenute; in sidebar ogni sezione mostra se è attiva o non attiva e perché (configurazione mancante o errata). Automazioni: tasto manda errore alla chat Gemini, chat Gemini collegata ad AGY (se chiedi codice in chat, invoca AGY CLI).
- [ ] 24. `todo` — Testi user friendly in tutta l'app e dashboard: via il gergo tecnico che spaventa (DPAPI, opt-in, envelope, fail-closed) dai testi visibili, sostituito con linguaggio semplice; i dettagli tecnici restano in guida e audit.

## Fase 8 — Refactor nome: Grail
- [ ] 25. `todo` — Rinominare l'app da GeminiForWindows a **Grail** ovunque in locale (il repo GitHub resta Grail-Core, il cuore/codice): solution, progetti, namespace, cartelle `src/`, eseguibili, titolo app, dashboard, backend, documenti. Taglio netto, nessuna compatibilità col vecchio: in GUIDA_ALL_USO.md istruzioni per eliminare dati locali, variabili d'ambiente e segreti del vecchio nome e ripartire da capo.

## Fase 9 — Assistente vero sul PC
- [ ] 26. `todo` — Navigazione file tipizzata: elenco contenuti di cartelle autorizzate in sola lettura, apertura cartella in Esplora file, ricerca file per nome nelle cartelle autorizzate; niente lettura libera di file sensibili, redazione e troncamento output.
- [ ] 27. `todo` — Strumento alimentazione `suspend_pc`: "Sospendi" di Windows, più blocco schermo e ibernazione da lista chiusa. Eccezione decisa da Lorenzo il 2026-12-16: lo standby NON richiede conferma locale, comandabile da remoto via AgentLink/Adolf; audit e kill switch restano.
- [ ] 28. `todo` — Wake up da remoto via Wake-on-LAN: magic packet, guida setup BIOS/scheda di rete/Windows, verifica risveglio via AgentLink. A PC in standby l'app non gira: il risveglio parte da fuori.

## Fase 10 — Prodotto finale
- [ ] 29. `todo` — Build di rilascio: un exe installabile/avviabile di Grail, primo avvio con configurazione guidata passo passo delle funzionalità (chiave Gemini, sync cifrata, AGY CLI, AgentLink/Muse, avvio automatico, email dashboard), ogni passo saltabile e riprendibile dalle impostazioni.

## Fase 11 — Grill me: Grail in background tipo JARVIS
- [ ] 30. `todo` — Sessione di design con Lorenzo ("grill me") su come rendere Grail produttivo in background in stile JARVIS: cosa osserva, quando interviene da solo, quando chiede, automazioni e limiti. Le decisioni diventano nuovi task.
