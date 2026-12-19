# Progress — solo stato attuale

> Riordino 2026-12-19: diario completo Task 1–61 in `docs/PROGRESS_old.md`.
> Qui solo lo stato da cui ripartire. Voci nuove in alto, esiti e numeri, niente log lunghi.

## Task 66/67 in review (branch task/66-67-email-playwright)

- Task 66: guide passo passo in Impostazioni → Email e calendario (Gmail password app
  con verifica in due passaggi + pulsanti Google; Google Calendar indirizzo segreto iCal
  vs pubblico + pulsante impostazioni), errori email/calendario separati in parole normali
  (`EmailCalendarDiagnostics`, mai generico `AuthenticationException`), stato segreti
  salvati senza mostrarli, sostituzione/rimozione singola, Prova email/calendario con
  esiti separati. Riuso MailKit/Ical.NET esistenti (MIT, 1k+).
- Task 67: meccanismo ufficiale verificato (microsoft/playwright-mcp): token per profilo
  mostrato dall'estensione, variabile `PLAYWRIGHT_MCP_EXTENSION_TOKEN` nell'ambiente del
  processo figlio con `--extension`. Collega al browser lo chiede una volta sola, salvato
  DPAPI, riusato a ogni avvio, sostituisci/rimuovi, errori separati (estensione assente,
  token mancante/rifiutato, Chrome chiuso/profilo sbagliato, MCP non avviato); token mai
  in URL/argomenti/config/log/report/dashboard, incluso in redazione segreti.
  Aggancio Task 68: scheda browser semplificata in Strumenti riusa servizio/snapshot
  esistenti, nessun secondo flusso token.
- File: Integrations (diagnostica/servizio/provider), GuidedSettings XAML+code,
  BrowserCopilot (token store/diagnostica/servizio/modelli/controllo), Mcp (ambiente
  runtime trasporto), MainWindow, GUIDA_ALL_USO, test `Task6667EmailPlaywrightTests`.
  Conflitti possibili: GuidedSettings/BrowserCopilotControl/MainWindow con filoni
  62-64/68/69; McpClientService/Stdio transport condivisi.
- Verifiche statiche (niente build/script repo da istruzioni): XAML parse XML ok,
  handler XAML presenti, riferimenti simboli ok, nessun segreto reale in test.
  Resta prova live: Gmail+Calendar reali; Chrome reale primo collegamento con token,
  riavvio Grail e secondo collegamento senza reinserirlo, navigazione/lettura.
## Task 62–64 dashboard (branch `task/62-64-dashboard`, in review)

- **Task 62 CORS/telefono**: backend autorizza di default origini HTTPS
  Cloudflare `*.workers.dev`/`*.pages.dev` (incluse anteprime, stessa regola
  del servizio diretto Tailscale), niente wildcard generico/cookie, chiave
  sempre obbligatoria; domini personalizzati via
  `GRAIL_BACKEND_CORS_ALLOWED_ORIGINS` esatta. Dashboard distingue con sonda
  `no-cors` su `/health`: CORS bloccato vs backend irraggiungibile (URL
  sbagliato/spento/rete) vs chiave errata 401.
- **Task 63 Apri dashboard**: prefill nel frammento URL solo dati non segreti
  (backend, indirizzo Tailscale diretto o nome MagicDNS se ponte HTTPS non
  pronto, nome PC) via `DashboardLaunchUrlBuilder`; dashboard compila i
  campi, dichiara valori già salvati mantenuti e passo mancante, ripulisce
  l'URL; nessuna chiave in URL/log/cronologia.
- **Task 64 Chiudi Fotocamera**: nuovo tool `os_close_camera` stessa
  policy/conferma di Apri Fotocamera (nessuna conferma nuova), chiusura
  pulita mirata solo finestra/processo Fotocamera Windows con verifica
  esito (chiusa/già chiusa/fallita), stato `camera_running` in telemetria,
  pulsante dashboard con badge attivo/non attivo e refresh automatico.
- File: backend CORS/contratti, Core (builder launch, OsCopilot, telemetria),
  Tools (tool + backend Windows), App (Apri dashboard, telemetria),
  Dashboard (session prefill, diagnosi errori, PC2), test C#/Angular,
  guida/README. Dettaglio nella PR.
- Verifiche statiche (Linux): grep coerenza tool/endpoint/campi telemetria,
  bilancio graffe file toccati, nessun segreto/nome personale nel diff.
  **Build/test .NET e Angular NON eseguiti** (niente dotnet in questo
  ambiente; nessun build/script del repo lanciato). Resta prova live:
  redeploy backend+dashboard, accesso da telefono, Apri dashboard con
  Tailscale pronto/non pronto, apri→chiudi Fotocamera su Windows.

## Stato al 2026-12-19 (notte)

- `master` a `04f9122`: Task 1–61 `done`, refactoring tagli netti mergiato (PR #69),
  review statica completa post-refactoring con fix su master (`bf2741a`, `b610260`, `311b5d9`).
- Release v1.0.0 pubblicata (zip/exe/SHA256). v1.0.1 dopo fase fix + collaudo Windows.
- Fase fix post-refactoring Task 62–71: via dato dal maintainer, eccetto 65 (conferma
  obbligatoria) e 70 (verifica fattibilità obbligatoria).
- Verifiche già fatte (ambiente Linux): Angular 29/29, build Angular ok (warning bundle),
  XAML parse ok. Build/test .NET su Windows ancora da fare nel collaudo.
- Prove live 2026-12-18 sera: AgentLink ok; Playwright `browser_navigate` fallito subito
  senza dettaglio (estensione/scheda da riverificare, Task 67); ogni comando Muse→Grail
  richiede conferma locale (Spotify/pausa/ibernazione) → Task 71 deve toglierle tutte.

## Prossima mossa

Implementare Task 62, 63, 64, 66, 67, 68, 69, 71 (branch dedicati, PR, merge su `master`
autorizzato dal maintainer per questa fase), poi collaudo Windows e v1.0.1.
Task 65 e 70 fermi in attesa di ridiscussione/conferma e verifica fattibilità.
