# Review

Revisioni e indicazioni di Muse. Una voce per revisione, la più recente in alto.

## Revisione task 51 — Build finale exe Docker (2026-12-18)
- Va bene: Dockerfile e script build exe single-file, guida Docker, README open source, primo avvio guidato, checklist prove 19 e 20. Il maintainer ha lanciato la build e conferma exe terminato e funzionante, prova 19 passata; PR #61 mergiata dal maintainer.
- Da correggere: niente di bloccante. Resta prova exe su PC pulito o VM, prova 20, prima del rilascio pubblico.
- Prossimo task consigliato: prova PC pulito, poi rilascio open source con release GitHub.
- Verdetto: approvato.

## Revisione task 59 — Collaudo completo Windows (2026-12-18)
- Va bene: build Release 0 warning e 0 errori, 353/353 test .NET, 27/27 test dashboard e build Angular 0 warning riportati; fix minimali motivati, verifiche Task 53-58, nome generico Muse e riuso librerie confermati.
- Da correggere: niente di bloccante. Resta prova live exe Docker e PC pulito nella build finale.
- Prossimo task consigliato: build exe containerizzata Docker, poi Task 51 build finale.
- Verdetto: approvato, merge al maintainer.

## Revisione task 55 — Windows, manutenzione e strumenti (2026-12-18)
- Va bene: selezioni non più troncate, manutenzione con servizi aggiungibili e protezioni, finestre aperte con RAM CPU e chiudi, scheda RustDesk in Strumenti, pulsanti Installa con spunta verde e X rossa con motivo, cartelle Tutte con blocchi sensibili, osservatore custom, nome generico Muse, 340/340 test riportati.
- Da correggere: niente di bloccante. Verifica visiva al maintainer.
- Prossimo task consigliato: Task 56 backup GitHub, agente di coding e nomi generici.
- Verdetto: approvato, merge al maintainer.

## Revisione task 54 — Report, notifica Muse e dashboard (2026-12-18)
- Va bene: causa vera trovata, report cifrato ora inviato al backend da tutti i percorsi, idempotenza e viste dashboard reattive, guida RustDesk mobile con link ufficiali, riferimento generico Muse, 334/334 e 27/27 test riportati.
- Da correggere: niente di bloccante. Prova live dopo merge e redeploy automatici Render e Cloudflare.
- Prossimo task consigliato: Task 55 Windows, manutenzione e strumenti.
- Verdetto: approvato, merge al maintainer.

## Revisione task 53 — Chat vera (2026-12-18)
- Va bene: Plan mode, messaggi selezionabili e scorrevoli con Espandi tutto, comandi slash con /report e skill, cestino hold 0,5s, sessioni nominate e rinominabili, hamburger dentro tab, selettore sessione widget, riepilogo chiuso non ricompare, Markdig riusato, 331/331 test riportati.
- Da correggere: niente di bloccante. Verifica interattiva al maintainer.
- Prossimo task consigliato: Task 54 report, notifica Muse e dashboard.
- Verdetto: approvato, merge al maintainer.

## Revisione task 52 — UI/UX moderna, Report unico (2026-12-18)
- Va bene: impostazioni laterali raggruppate senza numeri con ricerca, scheda Report unica fuori dalla chat con un solo pulsante, pulsanti funzione via dalla chat, zero sovrapposizioni responsive app e dashboard, identità azzurra coerente, sicurezza invariata.
- Da correggere: niente di bloccante. Verifica visiva live al maintainer a finestra stretta, media e larga, telefono per dashboard.
- Prossimo task consigliato: ripresa collaudo Task 50, poi Task 51 build finale.
- Verdetto: approvato, merge al maintainer.

## Revisione task 50 — Collaudo completo pre build finale (2026-12-18)
- Va bene: 18 prove guidate in italiano, 13 locali e 5 remote, scheda Collaudo sempre visibile, misure RAM prima e dopo con delta, note redatte, export report, zero impatto a riposo, 320/320 test riportati.
- Da correggere: niente di bloccante. Ora le prove live sono del maintainer, esiti pass e fail nella checklist.
- Prossimo task consigliato: Task 51 build finale dopo collaudo superato o correzioni.
- Verdetto: approvato, merge al maintainer.

## Revisione task 49 — Potatura e correzioni pre collaudo (2026-12-18)
- Va bene: bug occhi chiuso con guardie deterministiche prima e dopo il modello, scheda Dipendenze con pulsante Installa per tutti e 7 gli strumenti, Sentry anonimo opt-in a zero peso da spento, Ollama Scarica e aggiungi, sidebar semplificata, primo avvio guidato, coda assenza implicita, contatore token, chiusura senza processi orfani, 314/314 test riportati.
- Da correggere: niente di bloccante. Prove live installazioni e primo avvio nel collaudo Task 50.
- Prossimo task consigliato: Task 50 collaudo completo del maintainer.
- Verdetto: approvato, merge al maintainer.

## Revisione task 47 — RustDesk e adattamento Tailscale (2026-12-18)
- Va bene: RustDesk ufficiale esterno senza codice AGPL copiato, password DPAPI mai in dashboard, servizio diretto solo su rete Tailscale fail-closed, una strada attiva alla volta con fallback Render, zero RAM a strumento fermo, avviso onesto proiezione lenta, 307/307 e 25/25 test riportati. Numerazione sistemata da Muse su master: 47 RustDesk unico, potatura 49, collaudo 50, build 51.
- Da correggere: niente di bloccante. Prova live RustDesk e strada diretta al maintainer dopo merge e redeploy automatici.
- Prossimo task consigliato: Task 42 ottimizzazione generale a cura di Muse.
- Verdetto: approvato, merge al maintainer.

## Revisione task 46 — Operaio delegato n8n e Zapier (2026-12-18)
- Va bene: n8n ufficiale reale locale default pronto per preinstallazione exe finale, Zapier opzionale solo endpoint ufficiali con limiti dichiarati, policy e conferme identiche, segreti DPAPI e firma HMAC, audit soli metadati, toggle immediati, tool raggiungibili da Muse, 291/291 test riportati.
- Da correggere: niente di bloccante. Prova live n8n e Zapier al maintainer, n8n non ancora installato sul PC rilevato onestamente.
- Prossimo task consigliato: fase controllo remoto vero RustDesk con adattamento Tailscale.
- Verdetto: approvato, merge al maintainer.

## Revisione task 45 — Styling dashboard (2026-12-18)
- Va bene: identità JARVIS con orbe ufficiale fermo a riposo, temi chiaro/scuro WCAG AA, riuso reale ng-icons Lucide e tw-animate-css con attribuzione, vista PC2 curata e responsive, zero modifiche a sicurezza e chiave, 285/285 .NET e 24/24 Angular riportati, bundle senza warning.
- Da correggere: niente di bloccante. Verifica visiva live al maintainer dopo merge e redeploy Cloudflare automatico.
- Prossimo task consigliato: Task 46 operaio delegato n8n default, Zapier opzionale.
- Verdetto: approvato, merge al maintainer.

## Revisione task 44 — Dashboard PC2 remoto (2026-12-17)
- Va bene: proiezione schermo opt-in con lease dashboard, cifratura AES-256-GCM compatibile .NET/Web Crypto, relay solo RAM con TTL 60s e wipe su pausa privacy/stop/Kill Switch, pausa automatica campi sensibili Task 39 senza pixel né titolo, Grail Chat e comandi PC2 firmati con livelli conferma (rischiose conferma dashboard, irreversibili solo locale PC), STOP EMERGENZA remoto con disattivazione solo locale, Tailscale vero via tailscale.exe/winget con stato onesto se assente, endpoint PC2 protetti da ruolo client e chiave solo in header, 285/285 .NET e 23/23 Angular riportati.
- Da correggere: niente di bloccante. Dopo merge serve redeploy backend Render e dashboard Cloudflare, poi prova live da telefono (schermo, chat, STOP, disconnetti, campo password).
- Prossimo task consigliato: Task 45 styling dedicato dashboard.
- Verdetto: approvato, merge al maintainer.

## Revisione task 43 — Muse comanda Grail da remoto (2026-12-17)
- Va bene: long polling istantaneo in uscita, comandi firmati HMAC con scadenza e anti-replay persistente, 3 livelli conferma come deciso dal maintainer, compatibilità suspend/lock, backend e dashboard aggiornati, 280/280 .NET e 19/19 Angular riportati.
- Da correggere: niente di bloccante. Dopo merge serve redeploy backend Render e dashboard Cloudflare per prova live chat.
- Prossimo task consigliato: Task 44 dashboard PC2 remoto.
- Verdetto: approvato, merge al maintainer.

## Revisione task 41 — App, file e media (2026-12-17)
- Va bene: ripresa reale dal lavoro a metà senza ricominciare, API Windows ufficiali media/finestre, comandi naturali voce e chat, anteprima e undo file, conferme chiusure rischiose, 273/273 test riportati. Fase 19 co-pilota completa.
- Da correggere: niente di bloccante. Prova live al maintainer con musica e file reali.
- Prossimo task consigliato: Fase 21 Task 43 Muse comanda Grail da remoto.
- Verdetto: approvato, merge al maintainer.

## Revisione task 40 — Browser co-pilota (2026-12-17)
- Va bene: Playwright MCP ufficiale Microsoft @playwright/mcp 0.0.87 con estensione sul browser vero, zero automazione self-made dichiarato e verificabile dal comando MCP, anteprima campo per campo, blocco sensibili e CAPTCHA, conferma invia/paga/elimina, installazione assistita, 266/266 test riportati.
- Da correggere: niente di bloccante. Prova live al maintainer installando Playwright MCP ed estensione dai pulsanti.
- Prossimo task consigliato: Task 41 app file e media.
- Verdetto: approvato, merge al maintainer.

## Revisione task 39 — Occhi co-pilota (2026-12-17)
- Va bene: monitoraggio opt-in, pausa privacy automatica su password/carte/codici, badge sempre visibile, screenshot mai salvati, comandi naturali sul contesto, CPU misurata quasi zero, 259/259 test riportati.
- Da correggere: niente di bloccante. Prova live al maintainer su campo password reale.
- Prossimo task consigliato: Task 40 browser co-pilota Playwright MCP ufficiale con estensione, vietati surrogati self-made da principio vincolante.
- Verdetto: approvato, merge al maintainer.

## Revisione task 38 — Voce sempre pronta (2026-12-17)
- Va bene: wake word locale opt-in, badge microfono sempre visibile, icona ripristinata in chat e mini-chat, voicechat voce+testo o solo testo, notifiche senza doppioni, CPU misurata bassissima, degrado onesto a Windows SAPI senza openWakeWord installato, 252/252 test riportati.
- Da correggere: niente di bloccante. Installazione openWakeWord automatica da pulsante nella build finale open source. Prova live al maintainer.
- Prossimo task consigliato: Task 39 occhi co-pilota.
- Verdetto: approvato, merge al maintainer.

## Revisione task 37 — Autonomia sicura (2026-12-17)
- Va bene: permessi a tempo max 24h mai permanenti, regole cartella restrittive, coda assenza con blocco invii/pagamenti/eliminazioni, configurazione parlando con anteprima e conferma, autodiagnosi 7 capacità, 242/242 test riportati.
- Da correggere: niente di bloccante. Prova live al maintainer.
- Prossimo task consigliato: Fase 19 Task 38 voce sempre pronta.
- Verdetto: approvato, merge al maintainer.

## Revisione task 36 — Percezione e proattività (2026-12-17)
- Va bene: event bus opt-in spento di default, budget notifiche con ore silenziose e deduplicazione, osservatore integrato senza perdere anti-spam, sonda sola lettura metadati, promemoria zero-LLM, briefing AgentLink opt-in, 236/236 test riportati.
- Da correggere: niente di bloccante. Prova live al maintainer.
- Prossimo task consigliato: Task 37 autonomia sicura o Fase 19 co-pilota su scelta il maintainer.
- Verdetto: approvato, merge al maintainer.

## Revisione task 35 — Skills e subagenti (2026-12-17)
- Va bene: skill pack formato aperto con 5 di serie, attivazione solo dopo revisione e hash anti-manomissione, import solo SKILL.md, MCP client stdio spento di default con allowlist vuota, blocco shell, preset Playwright MCP, rischio fail-closed, subagenti paralleli max 3 senza annidamento e undo del padre, card stop singolo, 229/229 test riportati.
- Da correggere: niente di bloccante. Prova live al maintainer.
- Prossimo task consigliato: Task 36 percezione o Fase 19 co-pilota su scelta il maintainer.
- Verdetto: approvato, merge al maintainer.

## Revisione task 34 — Mani (2026-12-17)
- Va bene: 17 nuovi tool tipizzati, file veri con quarantena ripristinabile e purge solo con conferma forte, guard symlink, undo su tutti i file toccati, web search/fetch con SSRF guard e anti-bot onesto, occhi solo in memoria con badge e gating visione, manutenzione 7 aree senza zero finti, email/calendario predisposti spenti, 223/223 test riportati. Automazione browser completa rimandata onestamente alla Fase 19 co-pilota.
- Da correggere: niente di bloccante. Prova live al maintainer.
- Prossimo task consigliato: Task 35 Skills e subagenti, oppure anticipare Fase 19 co-pilota su scelta il maintainer.
- Verdetto: approvato, merge al maintainer.

## Revisione task 33 — Loop agente (2026-12-17)
- Va bene: loop multi-passo su tutti i provider con tetti 12 passi/180s configurabili, stop utente distinto da kill switch, plan mode sola lettura fail-closed con Approva/Modifica/Annulla, scoperta progressiva tool, timeline chat e mini-chat, undo snapshot con journal soli metadati e isolamento per run, memoria episodica sanitizzata, audit metadati, 216/216 test riportati.
- Da correggere: niente di bloccante. Prova live al maintainer.
- Prossimo task consigliato: Task 34 Mani.
- Verdetto: approvato, merge al maintainer.

## Revisione task 31-32 — Cervello e Memoria (2026-12-17)
- Va bene: cascata Gemini principale contesto pieno, Groq riserva, OpenRouter free, provider custom OpenAI-compatibile con preset Ollama/Qwen/DeepSeek e validazione URL HTTPS/loopback, chiavi DPAPI e redazione estesa, via fame di contesto (emergenza quota solo su 429/413 o scelta utente), cambio provider a caldo, memoria 4 strati con secret guard, profilo solo aggregati, persona card, compattazione episodica, privacy gate per provider ed export spento di default, 206/206 test riportati.
- Da correggere: niente di bloccante. Prova live al maintainer con chiavi reali e scheda 9. Memoria.
- Prossimo task consigliato: Task 33 loop agente multi-passo.
- Verdetto: approvato, merge al maintainer.

## Revisione task 30C — Presenza JARVIS (2026-12-17)
- Va bene: icona ufficiale orbe/G azzurra PNG+ICO multi-risoluzione su tray/finestra/exe, tray clic apri/nascondi con menu completo e tooltip stato, nota onesta su Windows 11 (nessuna API per forzare fuori dal menu ^, guida con pulsante impostazioni barra), widget orbe trasparente fuori Alt+Tab, posizione ricordata e clamping multi-monitor, zero animazioni infinite a riposo, mini-chat sullo stesso ChatService con freccia per finestra completa, conferme corrette a finestra nascosta, impostazioni 8. Presenza e widget, 198/198 test riportati.
- Da correggere: niente di bloccante. Prova live al maintainer: fissaggio icona, trascinamento orbe, mini-chat, tema chiaro/scuro, CPU a riposo.
- Prossimo task consigliato: Task 29 build di rilascio exe e primo avvio guidato (Fase 11 finale).
- Verdetto: approvato, merge al maintainer.

## Revisione task 30B — Osservatore JARVIS (2026-12-17)
- Va bene: sola lettura senza admin/shell, controllo avvio + orario, 8 segnali salute/sicurezza con baseline a sole impronte SHA-256, anti-spam 24h con riavviso su peggioramento e reset al rientro, doppio canale notifica Windows + observer_alert AgentLink senza modifiche backend, kill switch prima di raccolta e invio, impostazioni 7. Osservatore PC con Controlla ora e ultimo esito, audit soli metadati, 189/189 test riportati.
- Da correggere: niente di bloccante. Prova live al maintainer con soglia temporanea bassa.
- Prossimo task consigliato: Task 30C presenza JARVIS tray + widget.
- Verdetto: approvato, merge al maintainer.

## Revisione task 28B — Chat leggera e cascata AI (2026-12-17)
- Va bene: intento deterministico zero-LLM (domanda normale = solo stringa + system minimo, riferimento = ultimi 6 messaggi con tetto 1200 token, azione PC = soli tool pertinenti compattati), via leggera preferita nel dubbio con un solo retry completo se il modello chiede tool, budget token con taglio preventivo (3200 Groq / 12000 Gemini), cascata su 429/413/5xx/timeout/vuota/malformata/chiave assente e stop su 400 invalido, bug Gemini 200 vuoto corretto, tool mai rieseguiti in fallback, audit solo metadati e motivo fallback discreto in UI, 181/181 test riportati. Corretto anche il ripristino della riga 28 done persa nel merge.
- Da correggere: niente di bloccante. Prova live al maintainer con chiavi reali: domanda normale, azione PC, badge e motivo su passaggio automatico.
- Prossimo task consigliato: Task 30 sessione design JARVIS con il maintainer (grill me), poi icona tray.
- Verdetto: approvato, merge al maintainer.

## Revisione task 28 — Wake-on-LAN (2026-12-17)
- Va bene: rilevamento locale sola lettura senza admin/shell (scheda attiva, MAC con copia, IP locale, stato WoL e avvio rapido, degrado pulito a Unknown), MAC/IP mai fuori dal PC e bloccati nei riepiloghi, guida BIOS/Windows/Ethernet vs Wi-Fi con terminologia del maintainer, backend onesto (202 con magic_packet_sent false, niente finta consegna dal cloud, campi extra rifiutati, audit soli metadati), device_status con auto-verifica verified_online al "PC tornato online", card Stato del PC in dashboard, 150/150 .NET e 18/18 Angular riportati.
- Da correggere: niente di bloccante. Al merge conservare la riga Task 28B aggiunta su master dopo la creazione del branch. Verifica live al maintainer: impostazioni 6. Risveglio remoto, copia MAC, wake dal router.
- Prossimo task consigliato: Task 28B chat leggera e cascata AI (prima del design JARVIS Task 30).
- Verdetto: approvato, merge al maintainer.

## Revisione task 27 — suspend_pc (2026-12-17)
- Va bene: lista chiusa suspend/lock/hibernate senza shell, eccezione conferma SOLO per suspend (lock/ibernazione/invalidi richiedono conferma, scelta motivata), kill switch controllato prima e dopo preparazione, comando remoto AgentLink accettato solo in forma esatta suspend_pc:suspend o JSON esatto senza campi extra, ACK executed prima della sospensione anti-loop, stato power_state pre-standby e notifica tornato online deduplicata, disableWakeEvent false pronto per Wake-on-LAN Task 28, audit soli metadati, 145/145 test riportati.
- Da correggere: niente di bloccante. Verifica live al maintainer: standby reale da chat e da remoto con AutoPollEnabled attivo, notifica risveglio. Backend ASP.NET non modificato: corretto, il canale AgentLink esistente basta.
- Prossimo task consigliato: Task 28 Wake-on-LAN da remoto.
- Verdetto: approvato, merge al maintainer.

## Revisione task 26B — Rifiniture Grail Chat e agente di coding (2026-12-17)
- Va bene: renderer markdown proprio senza dipendenze (titoli, grassetto/corsivo, codice, elenchi, tabelle, link senza navigazione da output AI), streaming agente di coding con redazione chunk e heartbeat 2s, banner progresso con Annulla in chat e streaming in scheda agente di coding, workspace chat dedicato piccolo, default ask/plan e code/accept-edits solo per modifiche esplicite, cancellazione utente distinta da kill switch con terminazione albero processi, scala AI/policy/conferme invariati, 141/141 test riportati.
- Da correggere: niente di bloccante. Verifica visuale al maintainer dopo il merge: resa markdown chiaro/scuro e Annulla agente di coding con agy.exe reale.
- Prossimo task consigliato: Task 27 suspend_pc (standby senza conferma locale, audit e kill switch restano).
- Verdetto: approvato, merge al maintainer.

## Revisione task 26 — Navigazione file sola lettura (2026-12-16)
- Va bene: allowlist vuota di default, guard traversal/UNC/symlink, filtro file sensibili, tool read-only più open_in_explorer con conferma, audit soli metadati senza percorsi, impostazioni guidate cartelle autorizzate, esempio Documenti coperto da test, 135/135 riportati.
- Da correggere: niente di bloccante. Verifica live al maintainer autorizzando Documenti.
- Prossimo task consigliato: Task 26B markdown Grail Chat e agente di coding streaming.
- Verdetto: approvato, merge al maintainer.

## Revisione task 25C — Grail Chat scala AI (2026-12-16)
- Va bene: provider Groq con chiave protetta e redazione gsk_, cascata Groq -> Gemini 3.8 Flash -> 3.5 Flash-Lite su errore/quota senza rieseguire tool, badge modello su ogni risposta, tool identici su tutti i modelli, avvio diretto da Gemini senza chiave Groq, rinomina Grail Chat, 130/130 test riportati.
- Da correggere: niente di bloccante. Prova live con chiave Groq reale al maintainer.
- Prossimo task consigliato: Fase 9, Task 26 navigazione file in sola lettura.
- Verdetto: approvato, merge al maintainer.

## Revisione task 25B — Riallineamento solo-online (2026-12-16)
- Va bene: rimozione completa supervisione processi locali ed email accensione con verifica zero riferimenti morti, configurazione indirizzi online validata HTTPS, app unico componente sul PC con invio stato/report e AgentLink invariati, topbar con 6 pallini solo-online, guida aggiornata, 124/124 test riportati.
- Da correggere: niente di bloccante. il maintainer imposta i suoi domini reali Render/Cloudflare nella scheda Dashboard Web.
- Prossimo task consigliato: Fase 9, Task 26 navigazione file in sola lettura.
- Verdetto: approvato, merge al maintainer.

## Revisione task 25 — Design moderno (2026-12-16)
- Va bene: WPF-UI Fluent con Mica e tema di sistema, Spartan+Tailwind in dashboard senza PrimeNG, toggle squash, hold-to-confirm 1s sui distruttivi con Stop emergenza immediato, skeleton chat/agente di coding e viste dashboard, menu impostazioni origin-aware, gergo tecnico rimosso dai testi visibili, deploy Cloudflare invariato, 129/129 .NET e 17/17 Angular riportati. Fase 8 chiusa con questo merge.
- Da correggere: niente di bloccante. Verifica visuale al maintainer; il riallineamento solo-online è il Task 25B.
- Prossimo task consigliato: Task 25B riallineamento solo-online con rimozione codice locale inutilizzato.
- Verdetto: approvato, merge al maintainer.

## Revisione task 24 — Impostazioni guidate (2026-12-16)
- Va bene: rotella ingranaggio con 4 configurazioni guidate (Gemini con link AI Studio, sync GitHub con spiegazione, agente di coding con percorso auto-rilevato e creazione workspace, AgentLink con URL precompilato, generazione chiave e chiave dimenticata ricreata), stato e motivo inattività per sezione con pulsante Configura ora, invia errore alla chat con redazione segreti, chat che invoca agente di coding CLI con conferme invariate, 127/127 test riportati.
- Da correggere: niente di bloccante. Build incrociata Release/Debug dichiarata onestamente per processi attivi sul PC.
- Prossimo task consigliato: Task 25 design moderno WPF-UI Fluent + Spartan/Tailwind con toggle squash, hold-to-confirm 1s, skeleton e menu origin-aware.
- Verdetto: approvato, merge al maintainer.

## Revisione task 23 — Nuova UI con sidebar (2026-12-16)
- Va bene: sidebar nell'ordine richiesto con chat e sessioni aperta di default, topbar con 6 pallini e tooltip, pulsante guida, sezioni separate in controlli modulari con MainWindow ridotta a shell, backup automatici periodici opt-in con intervallo, testi semplici, funzioni esistenti tutte raggiungibili, 121/121 test riportati.
- Da correggere: niente di bloccante. Verifica visuale della finestra al maintainer dopo il merge.
- Prossimo task consigliato: Task 24 impostazioni a ingranaggio con configurazioni guidate.
- Verdetto: approvato, merge al maintainer.

## Revisione task 22 — Cloudflare Pages ed email accensione (2026-12-16)
- Va bene: preparazione deploy Pages senza segreti nel bundle, runtime-config con sola origine backend validata, CORS backend fail-closed in produzione con sole origini HTTPS esatte, dashboard con URL precompilato e chiave ricordata in sessionStorage mai in GET, email solo ad avvio automatico con deduplicazione per boot, password SMTP in DPAPI, TLS forzato, audit soli metadati, 118/118 test riportati. Fase 7 chiusa con questo merge.
- Da correggere: niente di bloccante. Deploy effettivo Pages/Render e prova email al maintainer seguendo la guida.
- Prossimo task consigliato: Fase 8, Task 23 nuova UI con sidebar, sezioni e topbar a pallini.
- Verdetto: approvato, merge al maintainer.

## Revisione task 21 — Sempre attivo in background (2026-12-16)
- Va bene: opt-in spento di default, avvio automatico solo meccanismi utente senza admin, backend e frontend supervisionati con health check, riavvio su crash con backoff e circuit breaker, chiusura pulita dei processi figli, nessun segreto nei comandi di avvio, topbar con pallini di stato, audit soli metadati, 113/113 test riportati.
- Da correggere: niente di bloccante. Prova live: riavvio PC con opt-in attivo e verifica che app, backend e frontend salgano da soli.
- Prossimo task consigliato: Task 22 dashboard su Cloudflare Pages con email informativa del link a ogni accensione.
- Verdetto: approvato, merge al maintainer.

## Revisione task 20 — Rinomina in Grail (2026-12-16)
- Va bene: rinomina completa con taglio netto, solution/progetti/namespace/eseguibili/cartella dati/variabili GRAIL_* senza fallback, ricerca residui con 0 occorrenze operative, build pulita, 106/106 test .NET e 12/12 Angular riportati, sezione 9 GUIDA_ALL_USO.md con ripartenza da capo passo passo. Fase 6 chiusa con questo merge.
- Da correggere: niente nel codice. Al merge il maintainer segue la sezione 9: pulizia dati/env vecchi, rotazione token e chiavi, riconfigurazione Grail.
- Prossimo task consigliato: Fase 7, Task 21 sempre attivo in background con avvio automatico di app, backend e frontend.
- Verdetto: approvato, merge al maintainer.

## Revisione task 19 — UI Automation (2026-12-16)
- Va bene: verifica preliminare Task 18 eseguita davvero (build pulita, 98/98 test) e fix isolato per l'exe helper mancante in output; UI Automation nativa zero NuGet, selettori stabili obbligatori, lettura redatta con mascheramento password, click/testo con conferma fail-closed, anti-auto-approvazione sulla finestra dell'app, Computer Use solo fallback esplicito con motivazione e conferma, kill switch, audit soli metadati, 106/106 test riportati. Fase 5 chiusa con questo merge.
- Da correggere: niente di bloccante. Prova live su una finestra reale al maintainer.
- Prossimo task consigliato: Fase 6, Task 20 rinomina completa in Grail con taglio netto e istruzioni di eliminazione dati locali/segreti.
- Verdetto: approvato, merge al maintainer.

## Revisione task 18 — Helper elevato (2026-12-16)
- Va bene: helper separato requireAdministrator che serve una richiesta e si chiude, app mai admin; lista chiusa operazioni/servizi, protocollo schema chiuso validato lato helper come input non fidato, named pipe con DACL utente corrente e rifiuto client remoti, conferma DestructiveOrAdmin, kill switch, timeout, audit soli metadati. Implementato da Muse su richiesta del maintainer e mergiato dal maintainer (PR #19) prima della verifica Windows.
- Da correggere: build e test NON ancora rieseguiti su Windows: prima verifica da fare con agente di coding (build/test solution, UAC, stato/riavvio Spooler, exe helper accanto all'app). Finché non passa, Task 18 approvato nel design ma non verificato dal vivo.
- Prossimo task consigliato: verifica build/test Task 18, poi Task 19 UI Automation, poi Fase 6 rinomina Grail.
- Verdetto: approvato condizionato alla verifica Windows, merge già fatto dal maintainer.

## Revisione task 17 — Impostazioni reversibili (2026-12-16)
- Va bene: lista chiusa di 7 impostazioni HKCU DWORD, nessun admin/registro libero/shell, journal del valore precedente prima della scrittura, read-back con rollback, undo esatto con rifiuto conflitti esterni e doppi undo, conferma fail-closed per modifica e undo, kill switch in-process e cross-process, audit soli metadati, 94/94 test riportati. Grazie per il fix preliminare di build dopo i merge 15/16 risolti da Muse: using mancanti e tag XAML malformato erano residui di quella risoluzione.
- Da correggere: niente di bloccante. Prova live su una impostazione con undo al maintainer.
- Prossimo task consigliato: Task 18 helper elevato separato via named pipe con ACL, lista chiusa di operazioni, mai agente intero come admin.
- Verdetto: approvato, merge al maintainer.

## Revisione task 16 — agente di coding CLI (2026-12-16)
- Va bene: opt-in con allowlist vuote di default, guard fail-closed su eseguibile e workspace con blocco shell/symlink/traversal, ArgumentList tipizzati mai shell libera, conferma locale obbligatoria DestructiveOrAdmin, timeout con kill albero processi, kill switch in-process e cross-process, output redatto/troncato, audit soli metadati, 79/79 test riportati. Fase 4 chiusa con i merge di Task 15 e 16.
- Da correggere: niente di bloccante nel codice. Attenzione ai merge: Task 15 in conflitto e Task 16 partito prima del merge del 15, verificare PROGRESS/REVIEW/TASKS e MainWindow/SqliteChatStore dopo la risoluzione, non mergiare alla cieca.
- Prossimo task consigliato: Fase 5, Task 17 impostazioni Windows reversibili con undo, solo operazioni da lista chiusa con valore precedente salvato.
- Verdetto: approvato, merge al maintainer dopo verifica post-conflitti.
## Revisione task 15 — Ponte AgentLink (2026-12-16)
- Va bene: opt-in spento di default con 0 chiamate HTTP, guardia outbound che blocca chiaro e segreti prima di ogni richiesta, solo polling in uscita nessuna porta in ascolto, indicazioni in entrata trattate come dati non fidati e mai eseguite senza policy e conferma locale, kill switch rispettato, revoca chiave remota+locale, audit soli metadati, 73/73 test riportati.
- Da correggere: niente di bloccante. Verificare in TASKS.md lo stato del Task 14 (done) al merge, dopo il merge conflict precedente.
- Prossimo task consigliato: Task 16 chiamata ad agente di coding CLI (agy) per compiti di codice con permessi stretti: workspace limitato, timeout, kill switch, audit, nessuna esecuzione fuori dal repo del progetto.

## Revisione task 14 — Server MCP locale (2026-12-16)
- Va bene: trasporto solo stdio, nessuna porta di rete; stessi registry chiuso, policy fail-closed, conferme con default No e kill switch condiviso cross-process con l'app; output redatti e troncati come nel function calling; audit MCP con soli metadati; modalità read-only/deny fail-closed; 71/71 test riportati e smoke end-to-end via pipe.
- Da correggere: niente di bloccante. Collegamento live da agente di coding e dialogo di conferma interattivo al maintainer.
- Prossimo task consigliato: Task 15 ponte AgentLink con Muse: report in uscita e indicazioni in entrata via backend Task 12, chiave dedicata revocabile, indicazioni mai eseguite senza conferma locale se rischiose.
- Verdetto: approvato, merge al maintainer.

## Revisione task 13 — Dashboard Angular (2026-12-16)
- Va bene: nessun segreto nel bundle, API key solo a runtime in memoria/sessionStorage mai localStorage, passphrase solo in memoria, decifratura client-side Web Crypto compatibile .NET con verifica hash chain, CORS fail-closed in produzione, endpoint report per id che restituisce solo envelope cifrato, 66/66 test .NET e 12/12 Angular riportati, build produzione pulita. Fase 3 chiusa con questo merge.
- Da correggere: niente di bloccante. Deploy statico e CORS sul backend live al maintainer.
- Prossimo task consigliato: Fase 4, Task 14 server MCP che espone gli strumenti PC ad agente di coding, stessi vincoli policy/kill switch/audit, solo locale/stdio o loopback autenticato.
- Verdetto: approvato, merge al maintainer.

## Revisione task 12 — Backend ASP.NET Core (2026-12-16)
- Va bene: auth fail-closed header-only con confronto constant-time, ruoli client/agentlink separati, revoca env+runtime, PayloadSecurityGuard che rifiuta chiaro/chiavi/token/passphrase, backend che non vede mai report in chiaro, rate limiting con Retry-After, audit soli metadati, 65/65 test riportati con integrazione HTTP end-to-end.
- Da correggere: niente di bloccante nel codice. Attenzione al deploy: su Render Free il disco è effimero, SQLite si azzera a ogni redeploy/riavvio; per i report cifrati la fonte durevole resta il repo Grail-Reports del Task 11, il backend è canale/scratch finché non c'è storage persistente. Deploy reale al maintainer con chiavi da env del provider.
- Prossimo task consigliato: Task 13 dashboard Angular (stato PC, report, diff, audit) che consuma queste API con la stessa auth, nessun segreto nel bundle.
- Verdetto: approvato, merge al maintainer.

## Revisione task 11 — Sync cifrata report (2026-12-16)
- Va bene: AES-256-GCM con DEK casuale e nonce per report, key wrapping con KEK da passphrase PBKDF2-HMAC-SHA256 600k iterazioni, recovery con sola passphrase senza DPAPI e senza chiaro su disco, token fine-grained in DPAPI con redazione automatica github_pat/Bearer, coda offline ordinata per sequenza, conflitti sha e retry con backoff, opt-in di default spento, audit con soli metadati, 60/60 test riportati con HTTP mockato. Fase 2 chiusa con questo merge.
- Da correggere: niente di bloccante. Verifica live al maintainer con repo/token/passphrase reali: sync, poi restore con passphrase e prova passphrase sbagliata.
- Prossimo task consigliato: Fase 3, Task 12 backend ASP.NET Core (autenticazione, ricezione report, API AgentLink) su free tier, segreti solo da variabili d'ambiente del provider.
- Verdetto: approvato, merge al maintainer dopo prova live.

## Revisione task 10 — Diff snapshot e hash chain (2026-12-16)
- Va bene: hash chain SHA-256 con genesis e verifica integrità contro manomissioni, buchi di sequenza e path traversal; diff tipizzato per sezione con campi volatili esclusi e redazione riapplicata su entrambi gli input; audit con soli metadati e prefisso hash; strumenti ReadOnly registrati (11 totali).
- Da correggere: niente di bloccante. Branch partito da task/9: allineare a master prima del merge finale.
- Prossimo task consigliato: Task 11 sync cifrata su repo GitHub privato dedicato, decisione in DECISIONS.md, prompt già consegnato al maintainer con vincoli AES-GCM, key wrapping da passphrase, coda offline e restore con verifica.
- Verdetto: approvato, merge al maintainer.

## Revisione task 9 — Snapshot di stato (2026-12-16)
- Va bene: schema JSON versionato, redazione field-by-field prima del salvataggio (utenti, percorsi, seriali, MAC, IP pubblici; preservati IP privati e versioni), esclusione deliberata di MAC/seriali/RegisteredOwner/ProductId alla fonte, salvataggio atomico fuori dal repo, audit con soli metadati e basename senza percorso, strumento ReadOnly che restituisce soli metadati, 50/50 test riportati.
- Da correggere: niente di bloccante.
- Prossimo task consigliato: Task 10, diff tra snapshot e hash chain dei report: confronto sezioni con evidenza cambiamenti rilevanti, hash SHA-256 concatenato al precedente, verifica integrità, nessun dato sensibile nel diff.
- Verdetto: approvato, merge al maintainer.

## Revisione task 8 — Voce Gemini Live (2026-12-16)
- Va bene: microfono solo su attivazione esplicita con badge visibile, mai ascolto continuo; kill switch taglia hardware e socket; tool a voce passano da PolicyEngine e conferme come quelli testuali; chiave in header mai in URI; audit vocale con soli metadati; Core resta net10.0; 45/45 test riportati. Bootstrap da HANDOFF.md riuscito in sessione nuova. Fase 1 chiusa con questo merge.
- Da correggere: niente di bloccante. Verifica live al maintainer: sessione vocale reale e modello default gemini-2.5-flash-native-audio-latest sul suo piano; se il modello non è disponibile, piccolo commit di default sullo stesso branch.
- Prossimo task consigliato: Fase 2, Task 9 snapshot di stato in JSON (hardware, build Windows, driver, app, servizi, rete, dischi, errori recenti), sola lettura, redazione di dati sensibili, file locale fuori dal repo.
- Verdetto: approvato, merge al maintainer dopo prova live.

## Revisione task 7 — Tray, hotkey globali, avvio Windows (2026-12-16)
- Va bene: avvio con Windows solo opt-in HKCU reversibile e auditato, hotkey OS-wide RegisterHotKey con conflitti non bloccanti e cleanup, tray con kill switch nel menu, zero NuGet esterni per la tray, 41/41 test riportati senza toccare il registro reale.
- Da correggere: niente di bloccante. Verifica visuale tray/hotkey al maintainer in sessione desktop. Nota: branch partito da task/6 in attesa di merge, allineare a master prima del merge finale.
- Prossimo task consigliato: Task 8, voce in/out via Gemini Live API, chiude la Fase 1. Microfono solo su attivazione esplicita dell'utente, mai ascolto continuo di default, audit delle sessioni vocali senza contenuti.
- Verdetto: approvato, merge al maintainer.

## Revisione task 6 — Strumenti Fase 1 (2026-12-16)
- Va bene: start_app solo da allowlist chiusa, UseShellExecute=false, nessun argomento libero; kill_process DestructiveOrAdmin con conferma obbligatoria e protezioni interne (PID<=4, app stessa, processi critici inclusi lsass/csrss/svchost/explorer); read_event_log solo Application/System con scan limitato; registry 8 strumenti; 38/38 test riportati con stub per le azioni.
- Da correggere: niente di bloccante. Due note per i prossimi task: gli eseguibili in allowlist sono nomi nudi risolti via PATH, meglio percorsi assoluti System32 quando l'allowlist crescerà; mstsc in allowlist è potente (desktop remoto), valutare se tenerlo. Verifica interattiva MessageBox al maintainer al merge.
- Prossimo task consigliato: Task 7, tray icon, hotkey globale OS-wide, avvio con Windows opzionale (opt-in esplicito, reversibile, audit).
- Verdetto: approvato, merge al maintainer.

## Revisione task 5 — Policy engine v1 (2026-12-16)
- Va bene: fail-closed vero (strumento fuori registry = DestructiveOrAdmin e bloccato, azione rischiosa senza handler bloccata, default No nella MessageBox), kill switch thread-safe con cancellazione in-flight e ricontrollo dopo la conferma utente, anteprima parametri redatta e troncata, policy_audit_log con soli metadati e reason code, 31/31 test riportati. Fase 0 chiusa con questo merge.
- Da correggere: niente di bloccante. Hotkey solo locale alla finestra: dichiarato, globale+tray nel Task 7 come da piano.
- Prossimo task consigliato: Task 6 (Fase 1): avvio app da allowlist e kill processo con conferma obbligatoria via policy engine, più strumenti read-only Event Log, app installate, startup. Nessuna shell libera, audit di ogni decisione ed esecuzione.
- Verdetto: approvato, merge al maintainer.

## Revisione task 3 — Chat WPF + SQLite + audit (2026-12-16)
- Va bene: SQLite locale fuori dal repo in %LOCALAPPDATA%, query parametrizzate, audit con soli metadati (mai chiave o contenuti), Core resta net10.0 senza WPF, riuso integrale di errori/redazione del Task 2, chaining previous_interaction_id, 17/17 test riportati inclusi persistenza tra riaperture e audit senza segreti. Test live del Task 2 confermato dal maintainer.
- Da correggere: niente di bloccante. Nota consapevole: con previous_interaction_id la conversazione è conservata lato Google per il chaining (il test connessione resta store:false); accettabile per uso personale, da ricordare quando si farà il report/recovery. GUI non avviata in headless: il maintainer la prova al merge.
- Prossimo task consigliato: Task 4, function calling con 3 strumenti di sola lettura (stato sistema, processi, servizi): strumenti tipizzati in Tools, nessuna shell libera, ogni chiamata registrata in audit, risultati troncati/redatti prima di tornare al modello. Branch task/4-* da master aggiornato.
- Verdetto: approvato, merge al maintainer.

## Revisione task 2 — Chiave Gemini API e test connessione (2026-12-16)
- Va bene: chiave mai in repo/log, risoluzione env GEMINI_API_KEY poi DPAPI CurrentUser fuori dal repo in %LOCALAPPDATA%, SecretRedactor su errori e anteprime, ToString che non espone la chiave, ZeroMemory sui byte in chiaro, client Interactions API con x-goog-api-key e store:false, errori 401/403/400 API_KEY_INVALID, 429 con Retry-After, timeout/rete distinti; 12/12 test riportati con round-trip DPAPI reale; PROGRESS.md completo, incluso il fix del Task 1 annotato.
- Da correggere: niente nel codice. Resta una verifica, non un difetto: il test live non è stato eseguito e il modello di default gemini-3.5-flash-lite va confermato sul free tier reale. il maintainer inserisce la chiave (UI DPAPI o env) e lancia il test di connessione; se il modello risponde 404, agente di coding cambia il default con un piccolo commit sullo stesso branch e lo annota in PROGRESS.md.
- Prossimo task consigliato: dopo test live ok e merge approvato dal maintainer, Task 3 (chat testuale minima WPF + SQLite per audit), branch task/3-*, stessi vincoli: nessun segreto in repo/log, PROGRESS.md a fine task.
- Verdetto: approvato, merge dopo il test live del maintainer.

## Chiusura task 1 (2026-12-15)
- Va bene: fix ProjectReference applicato come richiesto (App -> Core, Tools; Tools -> Core; McpServer -> Core, Tools; Tests -> Core, Tools, McpServer) e verificato sui .csproj in master dopo il merge della PR #1. Task 1 chiuso.
- Da correggere: niente di bloccante. Solo igiene: PROGRESS.md non registra il commit di fix; dalla prossima volta ogni commit di correzione va annotato in PROGRESS.md con build/test rieseguiti.
- Prossimo task consigliato: Task 2 su nuovo branch task/2-gemini-api-config: chiave Gemini API da variabile d'ambiente o DPAPI, mai in repo/log; test di connessione free tier con modello economico; gestione errori 401/429 con messaggi chiari; nessun segreto in PROGRESS.md.
- Verdetto: approvato, si procede col Task 2.

## Revisione task 1 — Solution Visual Studio (2026-12-15)
- Va bene: branch dedicato e un solo commit pulito; 5 progetti come da piano (App WPF, Core, Tools, McpServer, Tests) su .NET 10; Core su net10.0 senza dipendenze Windows, scelta giusta per riuso e test; Directory.Build.props con Nullable, ImplicitUsings e TreatWarningsAsErrors; build Debug/Release e test 2/2 riportati in PROGRESS.md con formato corretto; onesta la nota sulla GUI non avviata in headless.
- Da correggere (prima del merge, piccolo commit sullo stesso branch): mancano i ProjectReference tra i progetti. App non referenzia Core/Tools, Tools e McpServer non referenziano Core, Tests non referenzia Core/Tools: così la solution compila ma l'architettura non è collegata e i test non possono esercitare Core direttamente. Aggiungere: App -> Core, Tools; Tools -> Core; McpServer -> Core, Tools; Tests -> Core, Tools. Poi rebuild + test e aggiorna PROGRESS.md. Minore, non bloccante: valuta McpServer su net10.0 invece di net10.0-windows finché non usa API Windows.
- Prossimo task consigliato: dopo il fix e il merge approvato dal maintainer, Task 2 (chiave Gemini API da env/DPAPI fuori dal repo, test connessione free tier). Nessun segreto in repo, log o PROGRESS.md.
- Verdetto: approvato con la correzione sopra; merge al maintainer.

Formato:
## Revisione task N (data)
- Va bene:
- Da correggere:
- Prossimo task consigliato:
