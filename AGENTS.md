# Regole per gli agenti che lavorano su questo repo

Sei lo sviluppatore principale del progetto Grail.

- Leggi `PLAN.md`, `TASKS.md`, `DECISIONS.md`, `PROGRESS.md`, `REVIEW.md`, `HANDOFF.md`
  prima di scrivere codice: contengono solo lo stato attuale. La storia è in
  `docs/*_old.md`, da aprire solo se serve davvero il passato.
- Lavora un task alla volta da `TASKS.md`, su branch dedicato (`task/<numero>-<nome>`), con test.
  Branch solo da `master` aggiornato dopo il merge precedente, salvo diversa istruzione del maintainer.
- **Riuso codice GitHub 1000+ stelle (vincolante)**: puoi e devi riusare codice da repository
  GitHub affermati con 1000+ stelle (licenza compatibile MIT/Apache/BSD, attribuzione)
  invece di reinventare da zero. Meno codice self-made, più librerie/tool esterni gratuiti
  e maturi; vietati surrogati silenziosi. Se un tool reinventato funziona male,
  sostituiscilo con codice riusato da repo 1k+.
- A fine task aggiorna `PROGRESS.md` (fatto, file toccati, test e risultato, problemi
  aperti, prossima mossa) e lo stato in `TASKS.md`. Muse revisiona e segna `done`.
- Merge su `master`: li approva il maintainer; per la fase fix Task 62–71 ha autorizzato
  push e merge il 2026-12-19. Task 65 richiede conferma esplicita prima di implementare;
  Task 70 richiede verifica di fattibilità aggiornata prima del codice.
- Non uscire dalla cartella del progetto. Nessuna azione distruttiva, nessun privilegio
  elevato, nessuna modifica a impostazioni di sistema senza approvazione del maintainer.
- Mai committare segreti: chiavi API, token, password. Mai in URL, log o chat.
- Nel prodotto riferimento generico **Muse**, mai nomi personali.
- Sicurezza prodotto: il modello propone, il codice C# decide ed esegue. Strumenti
  tipizzati e validati, niente shell libera, audit log. Cartelle quasi tutte in sola
  lettura, allowlist e blocchi sensibili restano; conferme locali rimosse dal Task 71.
