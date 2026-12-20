# Decisions — solo decisioni vigenti

> Riordino 2026-12-19: storia completa in `docs/DECISIONS_old.md`. Qui solo ciò che vale ora.

## Prodotto

- Grail: app desktop C#/WPF, assistente «umano» sul PC, open source (MIT) per persone
  normali con qualche base. Priorità: portfolio/lavoro, assistente quotidiano, monitoraggio/recovery.
- Solo-online per i componenti remoti: sul PC solo Grail app in background all'accensione;
  backend Render Free, dashboard Cloudflare. Chiave dashboard ricordata dal browser, mai in URL.
- Chat/voce porta d'ingresso, sidebar semplificata, toggle che valgono subito,
  impostazioni esplicative, niente doppie conferme inutili.
- Dipendenze auto-installate/configurate nell'exe finale (pulsante Installa che fa da solo);
  guida solo dove serve un clic obbligatorio (estensione browser, registrazione Tailscale).
  All'utente restano solo API key e scelte personali.
- Strumenti opzionali inutilizzati fermi, zero peso RAM/CPU; una strada attiva alla volta.

## Principi vincolanti

- Meno codice self-made, più librerie/tool esterni gratuiti e maturi; vietati surrogati silenziosi.
  In review verificare che il collegamento allo strumento vero ci sia davvero.
- Riuso codice da repo GitHub 1000+ stelle (licenza compatibile + attribuzione) invece di
  reinventare; vale in ogni prompt ad agente di coding. Tool reinventato che funziona male
  si sostituisce con codice riusato 1k+.
- Tagli netti: niente migrazioni/fallback per dati e nomi superati se non chiesti.
- Nel prodotto/toolchain riferimento generico **Muse**, mai nomi personali.
- Il modello propone, il codice C# decide ed esegue: strumenti tipizzati e validati,
  niente shell libera, audit log. (Conferme locali: vedi Task 71, rimozione completa decisa.)

## Architettura vigente (post refactoring Task 60/61)

- Una funzione, una strada, una policy (`docs/REFACTORING_MAP.md`).
- Voce: solo Gemini Live nativo input/output, microfono unico verde acceso/rosso spento,
  niente wake word/Piper/SAPI/trascrizione locale, niente fallback voce.
- Chat AI cascata: Gemini principale a contesto pieno, Groq riserva, OpenRouter free,
  provider custom incluso Ollama locale.
- Proiezione schermo: solo Tailscale diretto (dashboard) + RustDesk da telefono.
  Niente proiezione via Render; Render resta per dati, comandi e report.
  Senza Tailscale la proiezione è limitata/assente e va dichiarato onestamente.
- Occhi co-pilota: pronti con Grail aperto ma **solo su richiesta esplicita** di
  chat/voce/strumento (decisione maintainer 2026-12-20 dopo prova live: scansione
  continua sopra il tetto CPU 3% e occhi mai davvero attivi). Nessun loop, nessun
  tetto CPU, nessun contesto schermo iniettato senza richiesta; il modello chiama
  `get_screen_context` quando serve. Restano stop emergenza e pausa privacy
  riverificata a ogni richiesta su password/carte/codici. Occhi sola lettura via
  agent-desktop incluso (Task 76, albero accessibilità, nessuna immagine/fallback
  screenshot, limite 2048 dichiarato); azioni solo via strumenti tipizzati o
  Playwright. Osservatore PC separato e invariato. Proiezione Tailscale/RustDesk separate.
- Report: pipeline unica automatica, stesso snapshot verso backup GitHub cifrato,
  backend/dashboard e riepilogo a Muse, esiti parziali dichiarati.
- Browser: Playwright MCP ufficiale con estensione sul browser vero già loggato.
- Automazioni: n8n locale default (preinstallato/configurato con exe finale),
  Zapier cloud opzione aggiuntiva; coda assenza, promemoria/briefing restano.
- AgentLink: Muse comanda Grail da remoto (long polling), report in uscita,
  indicazioni/comandi in entrata. Ascolto automatico col collegamento Muse attivo.
  Terminologia: «ibernazione» = `suspend_pc:suspend` (PC dorme),
  «standby/sospensione» = `suspend_pc:lock` (blocco schermo), da remoto senza conferma locale.
  Vera ibernazione Windows sempre con conferma e mai da remoto.
- Tailscale: blocco unico in fondo alla scheda Dashboard (guida MagicDNS + certificati HTTPS,
  verifica locale+arrivo con errori separati, form copia indirizzo).

## Fase fix post-refactoring (Task 62–71)

- Via all'implementazione dato il 2026-12-19, eccetto: Task 65 Gemini Live in dashboard
  (ridiscussione + conferma esplicita obbligatoria) e Task 70 Muse coordinatore Antigravity
  (esplorare soluzioni e verificare fattibilità di nuovo prima del codice).
- Release: v1.0.0 pubblicata; v1.0.1 solo dopo fase fix + collaudo Windows + approvazione maintainer.

## Task 70 — Ponte Antigravity (verifica fattibilità 2026-12-19)

- Strada scelta: CLI ufficiale headless `agy -p --output-format stream-json`
  (eventi NDJSON init/step_update/result, envelope con `conversation_id`, ripresa
  `--continue` / `--conversation <id>`, stdin stream-json multi-turno possibile,
  credenziali in cache dopo login interattivo una volta, `--mode plan|accept-edits`,
  `--print-timeout`). Niente app grafica a ogni prompt.
- Scartati: Remote Control ufficiale (UI umana su antigravity.google.com, non API
  programmabile per Muse); CDP community (fragile, desktop nasconde token da 2.34);
  `agy-remote` MIT ma sotto 1000 stelle: modello, non dipendenza.
- Riuso 1000+ stelle: nessun candidato 1k+ per il ponte stesso; ponte sottile sulla
  CLI ufficiale riusando guard/runner/audit/policy esistenti. Tailscale già usato
  (41k stelle, BSD) come canale diretto esistente.
- Chat Grail non richiama più AGY (tool, router, slash-delega, banner rimossi, niente
  fallback). Muse coordina da remoto con comandi tipizzati `antigravity_prompt`,
  `antigravity_continue`, `antigravity_status`, `antigravity_events`,
  `antigravity_stop` via AgentLink/Tailscale diretto, stessa policy/audit esistenti,
  output eventi a blocchi dichiarati (seq/has_more). Decisioni/merge al maintainer.
