# Handoff — protocollo di ripartenza sessione

Lo stato del progetto vive nei file di questo repo, non nella chat dell'agente costruttore (agente di coding). Quando la finestra di contesto si riempie, si chiude la sessione e se ne apre una nuova: non si perde nulla.

## Regole

- **Una sessione = un task.** Contesto fresco a ogni task, o almeno a ogni fase.
- Prima di chiudere una sessione, verificare che `PROGRESS.md` e `TASKS.md` siano aggiornati e pushati sul branch di lavoro.
- Se una sessione si riempie a metà task, scrivere lo stato in `PROGRESS.md` (fatto / manca / problemi) prima di chiuderla.
- Non incollare in chat log lunghi o output interi di build: in `PROGRESS.md` vanno solo esiti e numeri (build ok/errori, test passati/totali).
- Ruoli: agente di coding costruisce su branch `task/*` dedicato, Muse revisiona in `REVIEW.md`, il maintainer approva i merge. Niente merge su `master` da parte del costruttore, nessun segreto in repo, log o `PROGRESS.md`.

## Prompt di ripartenza (nuova sessione)

```
Sei l'agente costruttore del progetto Grail in questo repo. Leggi AGENTS.md, PLAN.md, TASKS.md, PROGRESS.md, REVIEW.md e HANDOFF.md: lì c'è tutto lo stato, le decisioni e le regole. Muse revisiona in REVIEW.md, il maintainer approva i merge, tu lavori su branch task/* dedicato, un task alla volta, niente merge su master, nessun segreto in repo/log. Confermami in 3 righe a che punto siamo e qual è il prossimo task, poi aspetta il mio via.
```

## Dove sta cosa

- `PLAN.md` — piano e architettura decisi con il maintainer.
- `TASKS.md` — task in fasi, con stato (todo / in corso / review / done).
- `PROGRESS.md` — diario del costruttore, una voce per task, la più recente in alto.
- `REVIEW.md` — revisioni e verdetti di Muse, la più recente in alto.
- `QUESTIONS.md` — domande bloccanti per il maintainer o Muse.
- `DECISIONS.md` — decisioni prese e perché.

## Principio vincolante tutto il progetto (Il maintainer 2026-12-17)
- Meno codice self-made, più librerie e strumenti esterni gratuiti, maturi e mantenuti.
- Vietato reimplementare in casa ciò che uno strumento esterno scelto già fa: es. browser = Playwright MCP ufficiale con estensione, wake word = openWakeWord, AI locale = Ollama, automazioni = n8n, rete privata = Tailscale, crash = Sentry.
- Se lo strumento scelto non è installato, Grail guida o automatizza l'installazione e lo dichiara onestamente; vietati surrogati silenziosi fatti in casa.
- In review Muse verifica che il collegamento allo strumento esterno sia vero nel codice, non un'imitazione.
- Eccezioni solo motivate per iscritto in PROGRESS.md: sicurezza, licenza, peso, assenza alternative gratuite.

- **REGOLA RIUSO CODICE GITHUB (il maintainer, 2026-12-17, vincolante per ogni progetto e ogni prompt ad agente di coding)**: l'agente di coding è esplicitamente autorizzato e incoraggiato a riusare codice da repository GitHub affermati con 1000+ stelle (es. harness agentici, librerie, componenti), invece di reinventare tutto da zero: risparmia tempo e token e funziona meglio. Valgono licenza compatibile (MIT/Apache/BSD) con attribuzione, adattamento al nostro stack e verifica nella review che il riuso sia reale. Se un tool reinventato da agente di coding funziona male, la correzione è sostituirlo con codice riusato da repo 1k+ stelle. Da esplicitare in ogni prompt, nella review generale di ottimizzazione e nel collaudo finale.
