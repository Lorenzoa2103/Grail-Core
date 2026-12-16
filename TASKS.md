# Task

Stati: `todo`, `doing`, `review`, `done`.

## Fase 0 — Fondamenta
- [x] 1. `done` — Solution Visual Studio: progetti App (WPF), Core, Tools, McpServer, Tests. Build pulita, README con istruzioni di avvio.
- [x] 2. `done` — Configurazione chiave Gemini API da variabile d'ambiente/DPAPI, mai nel repo. Test di connessione con modello free tier.
- [x] 3. `done` — Chat testuale minima nell'app WPF collegata a Gemini API, con storico in SQLite.
- [x] 4. `done` — Function calling con 3 strumenti di sola lettura: stato sistema (CPU/RAM/dischi), lista processi, lista servizi.
- [x] 5. `done` — Policy engine v1: livelli di rischio, conferma per azioni rischiose, audit log in SQLite, kill switch.

## Fase 1 — Assistente utile
- [ ] 6. `review` — Strumenti: avvio app da allowlist, kill processo con conferma, Event Log, app installate, startup.
- [ ] 7. `review` — Tray icon, hotkey globale, avvio con Windows opzionale.
- [ ] 8. `todo` — Voce in entrata e uscita (Gemini Live API).

## Fase 2 — Report e recovery
- [ ] 9. `todo` — Snapshot di stato (hardware, build Windows, driver, app, servizi, rete, dischi, errori) in JSON.
- [ ] 10. `todo` — Diff tra snapshot e hash chain dei report.
- [ ] 11. `todo` — Sync cifrata del report su cloud gratuito.

## Fase 3 — Backend e dashboard
- [ ] 12. `todo` — Backend ASP.NET Core: autenticazione, ricezione report, API AgentLink.
- [ ] 13. `todo` — Dashboard Angular: stato PC, report, diff, audit.

## Fase 4 — Collegamenti
- [ ] 14. `todo` — Server MCP che espone gli strumenti PC ad Antigravity.
- [ ] 15. `todo` — Ponte AgentLink con Adolf Muser (report in uscita, indicazioni in entrata).
- [ ] 16. `todo` — Chiamata ad Antigravity CLI (`agy`) per compiti di codice, con permessi stretti.

## Fase 5 — Potenza con cautela
- [ ] 17. `todo` — Impostazioni Windows reversibili con undo.
- [ ] 18. `todo` — Helper elevato separato via named pipe con ACL.
- [ ] 19. `todo` — UI Automation (FlaUI); Computer Use con screenshot solo come fallback con conferma.
