# Regole per gli agenti che lavorano su questo repo

Sei lo sviluppatore principale del progetto GeminiForWindows.

- Leggi `PLAN.md` prima di scrivere codice. Non deviare dal piano senza segnalarlo in `QUESTIONS.md`.
- Lavora un task alla volta da `TASKS.md`, su branch dedicato (`task/<numero>-<nome>`), con test.
- Prima di ogni task leggi `REVIEW.md`: contiene le indicazioni del revisore (Adolf Muser). Applicale, oppure spiega in `PROGRESS.md` perché non le hai applicate.
- A fine task aggiorna `PROGRESS.md` con: cosa hai fatto, file toccati, test eseguiti e risultato, problemi aperti, prossima mossa proposta. Aggiorna lo stato del task in `TASKS.md`.
- Non fare merge su `main`: li approva Lorenzo.
- Non uscire dalla cartella del progetto. Nessuna azione distruttiva, nessun privilegio elevato, nessuna modifica a impostazioni di sistema senza approvazione esplicita di Lorenzo.
- Mai committare segreti: chiavi API, token, password. Le chiavi stanno in variabili d'ambiente locali o Windows Credential Manager.
- Principio di sicurezza del prodotto: il modello propone, il codice C# decide ed esegue. Strumenti tipizzati e validati, niente shell libera, conferma per le azioni rischiose, audit log di tutto.
