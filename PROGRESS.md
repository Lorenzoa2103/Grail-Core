# Progress — solo stato attuale

> Riordino 2026-12-19: diario completo Task 1–61 in `docs/PROGRESS_old.md`.
> Qui solo lo stato da cui ripartire. Voci nuove in alto, esiti e numeri, niente log lunghi.

## Task 71 — Niente conferme locali (review, 2026-12-19)

- Fatto su branch `task/71-niente-conferme`: rimossi prompt sì/no, hold-to-confirm
  (app+dashboard), conferma inline dashboard, tier WhatsApp/locale comandi remoti,
  pulsante Applica AgentLink (indicazioni auto-applicate), anteprima+conferma
  browser/file/config conversazionale, attesa conferma coda assenza, dialogo MCP.
  Chat/voce/widget/dashboard (Fotocamera inclusa)/AgentLink/Tailscale/automazioni
  eseguono subito. Unica eccezione: vera ibernazione Windows `hibernate` con
  conferma locale e mai da remoto (`suspend`=PC dorme e `lock`=blocco schermo
  senza conferma, anche da remoto).
- Restano protezioni non interattive: cartelle sola lettura, allowlist, blocchi
  sensibili/CAPTCHA, stop emergenza, pausa privacy password/carte/codici.
- Verifiche statiche grep (niente build/test eseguiti in questo ambiente):
  `MessageBoxButton.YesNo` solo hibernate; campi protocollo conferma rimossi
  (colonne DB backend legacy scritte 0/NULL); test aggiornati a esecuzione
  immediata. Firma comandi remoti bumpata a `v2`.
- Aperti: prova live Windows (chat/voce, dashboard Fotocamera, AgentLink
  Spotify/pausa/ibernazione auto, Tailscale, hibernate locale/remoto negato);
  cancellazione 3 file morti via connettore (hold WPF/dashboard, Win32 handler).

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
