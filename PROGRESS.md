# Progress — solo stato attuale

> Riordino 2026-12-19: diario completo Task 1–61 in `docs/PROGRESS_old.md`.
> Qui solo lo stato da cui ripartire. Voci nuove in alto, esiti e numeri, niente log lunghi.

## Task 65 — Gemini Live in dashboard (2026-12-19, `review`)

- Confermato dal maintainer e implementato su branch `task/65-gemini-live-dashboard`
  da `master` `e64a404`, PR verso `master` non mergiata.
- Backend: `POST /api/pc2/gemini-live/token` (solo ruolo client/dashboard) conia un
  token effimero Google usa-e-getta (1 uso, ~1 min per iniziare, vincolato a modello
  Live + AUDIO + trascrizioni, scadenza = tetto sessione) usando `GEMINI_API_KEY`
  dall'ambiente server, configurata una volta sola; chiave vera mai in browser/URL/log/audit.
  Senza chiave/quota/rete: errore dichiarato col passo, chat testuale resta.
  Tetto sessione default 15 min (`GRAIL_GEMINI_LIVE_MAX_SESSION_MINUTES`, max 30).
- Dashboard: microfono unico verde acceso/rosso spento in Grail Chat (PC2), permesso
  microfono una volta, audio streaming browser/telefono cuffiette (PCM 16 kHz in,
  24 kHz out, barge-in), trascrizioni solo a schermo in memoria, contatore minuti +
  tetto con spegnimento automatico, stop immediato col rosso e con Stop emergenza,
  nessuna registrazione salvata. WebSocket nativo motivato (stessi frame dell'app
  desktop, nessuna nuova dipendenza/lockfile) invece di SDK `@google/genai`.
- Strumenti voce (sottoinsieme tipizzato del catalogo: stato, processi, salute PC,
  media, `suspend_pc` suspend/lock, apri app, finestre, email/calendario/briefing,
  ricerca web, apri URL) instradati su `sendPc2Command` esistente: stesso canale
  dashboard → PC e stessa policy, esito rimandato a Gemini. Niente duplicazione
  Render/Tailscale: token solo da backend Render, comandi sulla strada esistente.
- File: `src/Grail.Backend/GeminiLive/GeminiLiveTokenService.cs` (nuovo),
  `src/Grail.Backend/Program.cs`, `src/Grail.Backend/Models/BackendContracts.cs`,
  `src/Grail.Dashboard/src/app/services/gemini-live.service.ts` (+ spec, nuovi),
  `backend-api.service.ts` (+ spec), `models/backend.models.ts`, `pages/pc2-page.ts`,
  `tests/Grail.Tests/Task65GeminiLiveDashboardTests.cs` (nuovo), `GUIDA_ALL_USO.md`,
  `THIRD_PARTY_NOTICES.md`, `TASKS.md`, `PROGRESS.md`.
- Verifiche: solo statiche (import/endpoint/coerenza nomi strumenti-argomenti col
  catalogo, nessun segreto reale in test/log/URL dashboard). Build/test non eseguiti
  in questo ambiente per istruzione del maintainer.
- Resta: impostare `GEMINI_API_KEY` sul backend una volta sola + redeploy, poi prova
  live da telefono con cuffiette (conversazione, comando vocale sul PC, rosso stop,
  tetto sessione) prima di segnare `done`.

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
