# Progress — solo stato attuale

> Riordino 2026-12-19: diario completo Task 1–61 in `docs/PROGRESS_old.md`.
> Qui solo lo stato da cui ripartire. Voci nuove in alto, esiti e numeri, niente log lunghi.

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

## Task 68/69 in review (2026-12-19)

- Branch `task/68-69-automatico-impostazioni` da `master` `e64a404`, PR verso
  `master` non mergiata. Task 65/70 non toccati.
- Task 68: scheda Browser semplificata in Strumenti (Collega al browser,
  Disconnetti manuale salvato, campo/stato token agganciati al servizio
  esistente; salvataggio protetto permanente del token resta Task 67, qui
  token solo di sessione via variabile ufficiale Playwright MCP, mai
  mostrato/loggato/URL), ricollegamento browser automatico se già
  configurato, proiezione dashboard attiva di default salvo spegnimento
  manuale salvato, Muse in ascolto all'avvio, RustDesk attivo di default
  se installato e non spento a mano, cartelle Tutte di default al
  primissimo avvio con scelta salvata, backup attivo di default se
  configurato con spegnimento manuale salvato. Mai configurate spente e
  guidate, errori dichiarati senza bloccare l'app.
- Task 69: Impostazioni tutte in ordine come «apri tutte» (via menu accesso
  rapido/altre impostazioni, tema in testa alla pagina), vista salvata, pin
  a destra di ogni voce accanto al pallino di stato, fissate in alto,
  sfissa torna in ordine, salvataggio automatico per sempre, ricerca ok.
- Test nuovi `Task6869AutoSettingsTests`; verifiche statiche XAML parse,
  handler e nomi. Nessuna build eseguita in ambiente Linux: resta prova
  live Windows (build/test .NET, riavvio/persistenza, browser/RustDesk/
  proiezione/backup veri) nel collaudo.

## Prossima mossa

Implementare Task 62, 63, 64, 66, 67, 68, 69, 71 (branch dedicati, PR, merge su `master`
autorizzato dal maintainer per questa fase), poi collaudo Windows e v1.0.1.
Task 65 e 70 fermi in attesa di ridiscussione/conferma e verifica fattibilità.
