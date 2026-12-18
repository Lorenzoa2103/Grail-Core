# Handoff — protocollo di ripartenza sessione

> Riordino 2026-12-19: versione precedente in `docs/HANDOFF_old.md`.
> Lo stato vive nei file del repo, non nella chat. Sessione nuova = contesto fresco.

## Dove sta cosa (solo file correnti)

- `TASKS.md` — solo task rimanenti (62–71 + collaudo/v1.0.1), con stato.
- `DECISIONS.md` — solo decisioni vigenti. `PLAN.md` — architettura vigente.
- `PROGRESS.md` — stato attuale e voci nuove. `REVIEW.md` — verdetti correnti.
- `AGENTS.md` — regole per gli agenti. `QUESTIONS.md` — domande bloccanti.
- `docs/*_old.md` — archivio storico Task 1–61: consultare solo se serve il passato,
  non rileggerlo a ogni sessione.

## Regole

- Una sessione = un task. Prima di chiudere: `PROGRESS.md` e `TASKS.md` aggiornati e pushati.
- In `PROGRESS.md` solo esiti e numeri, niente log lunghi. Nessun segreto in repo/log/chat.
- Ruoli: agente di coding costruisce su branch `task/*`, Muse revisiona in `REVIEW.md`
  e segna `done` in `TASKS.md` col verdetto, maintainer approva i merge
  (per la fase fix 62–71 il maintainer ha autorizzato push e merge su `master` il 2026-12-19).
- Riuso codice GitHub 1000+ stelle (licenza compatibile + attribuzione) invece di
  reinventare; meno codice self-made, tool esterni gratuiti e maturi, vietati surrogati.
- Task 65: conferma esplicita del maintainer obbligatoria prima di implementare.
  Task 70: esplorare soluzioni e verificare fattibilità di nuovo prima del codice.

## Prompt di ripartenza

```
Sei l'agente costruttore del progetto Grail in questo repo. Leggi AGENTS.md, PLAN.md,
TASKS.md, PROGRESS.md, REVIEW.md, DECISIONS.md e HANDOFF.md: lì c'è lo stato attuale
(la storia in docs/*_old.md non va riletta). Riusa codice da repo GitHub 1000+ stelle
con licenza compatibile invece di reinventare. Un task alla volta su branch dedicato,
nessun segreto in repo/log. Confermami in 3 righe a che punto siamo e il prossimo task.
```
