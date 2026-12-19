# Progress — solo stato attuale

> Riordino 2026-12-19: diario completo Task 1–61 in `docs/PROGRESS_old.md`.
> Qui solo lo stato da cui ripartire. Voci nuove in alto, esiti e numeri, niente log lunghi.

## Task 70 — Ponte Antigravity (branch `task/70-ponte-antigravity`, in review)

- Fattibilità 2026-12-19 (dettaglio in `DECISIONS.md`): strada scelta `agy -p`
  ufficiale headless `--output-format stream-json` (NDJSON init/step_update/result,
  `conversation_id`, `--continue`/`--conversation`, credenziali cached dopo login
  una volta, `--mode plan|accept-edits`, `--print-timeout`). Remote Control = UI
  umana non API (scartato), CDP community fragile (scartato), `agy-remote` MIT
  sotto 1000 stelle = modello non dipendenza. Nessun candidato 1k+ per il ponte:
  ponte sottile su CLI ufficiale + guard/runner/audit/policy esistenti; Tailscale
  41k stelle BSD già canale diretto.
- Fatto: AGY rimosso da chat (tool `run_antigravity_cli`, router codice, delega
  `/agy`, banner progresso; niente fallback), ponte Core
  (`AntigravityBridgeService` + parser stream-json: sessione singola in background,
  eventi a blocchi seq, continuazione, stop kill albero, timeout, errori onesti
  assente/non autenticata/quota/non risponde), comandi remoti tipizzati Muse
  `antigravity_prompt/continue/status/events/stop` in `RemoteCommandExecutor`
  (AgentLink + Tailscale diretto, stessa policy/audit), scheda app trasformata in
  stato ponte (installato/autenticato/ultima sessione + stop + configurazione),
  test con doppio finto agy (`Task70AntigravityBridgeTests`).
- Verifiche: solo statiche in ambiente Linux (grep riferimenti, XAML parse);
  build/test .NET non eseguiti qui. Resta prova live PC con agy autenticata:
  tempi avvio, prompt vero, continuazione, stop, formato eventi reale.
- Conflitti possibili con filoni paralleli: policy/conferme (Task 71: prompt ponte
  è `DestructiveOrAdmin` e segue `PolicyEngine`, eredita la rimozione conferme),
  impostazioni guidate/scheda (Task 69: solo testi ponte toccati), dashboard
  (nessuna modifica: comandi passano dal canale esistente).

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
