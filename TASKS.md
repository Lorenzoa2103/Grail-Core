# Task — Grail (solo lavoro rimanente)

> Riordino 2026-12-19 chiesto dal maintainer: qui restano **solo i task rimanenti**.
> La storia completa dei Task 1–61 è archiviata in `docs/TASKS_old.md` (e nella cronologia Git).
> Stato al 2026-12-19: Task 1–71 `done` e mergiati su `master` (fase fix
> post-refactoring Task 62–71 mergiata con PR #71–#76 in sequenza, conflitti
> risolti in merge), release v1.0.0 pubblicata. Restano collaudo Windows
> completo (build/test .NET e prove live mai eseguiti in ambiente Linux),
> `GEMINI_API_KEY` una volta sul backend Render + redeploy backend/dashboard,
> poi release v1.0.1.

## Regole vincolanti per chi lavora su questi task

- **Riuso codice GitHub 1000+ stelle**: l'agente di coding può e deve riusare codice da
  repository GitHub affermati con 1000+ stelle (licenza compatibile MIT/Apache/BSD e
  attribuzione) invece di reinventare da zero. Se un tool reinventato funziona male,
  si sostituisce con codice riusato da repo 1k+.
- **Meno codice self-made**, più librerie/tool esterni gratuiti e maturi; vietati surrogati silenziosi.
- Prodotto open source per persone normali con qualche base: chat/voce porta d'ingresso,
  sidebar semplificata, toggle che valgono subito, impostazioni esplicative.
- Dipendenze auto-installate/configurate nell'exe finale con pulsante **Installa**;
  guida passo passo solo dove serve un clic obbligatorio dell'utente.
  All'utente restano solo API key e scelte personali.
- Strumenti opzionali inutilizzati fermi, senza peso RAM/CPU; una sola strada attiva alla volta.
- Tagli netti: niente compatibilità/fallback per dati e nomi superati se non chiesti.
- Nel prodotto e nella toolchain riferimento generico **Muse**, mai nomi personali.
- Terminologia maintainer: «ibernazione» = PC dorme (`suspend_pc:suspend`),
  «standby/sospensione» = schermata di blocco (`suspend_pc:lock`), entrambe da remoto.
- **Task 65**: ridiscutere col maintainer e conferma esplicita obbligatoria prima di implementare.
- **Task 70**: esplorare soluzioni e verificare fattibilità di nuovo prima di implementare.

## Fase fix post-refactoring (audio maintainer, 2026-12-18)

Un task per ogni audio del maintainer. Via all'implementazione dato dal maintainer il 2026-12-19 (notte), eccetto Task 65 (conferma obbligatoria dopo ridiscussione) e Task 70 (verifica fattibilità obbligatoria prima del codice).

### Task 62 — Dashboard da telefono: impossibile raggiungere il backend (CORS)
- [x] 62. `done` — PR #72 mergiata. Verdetto: ok in review statica; resta prova live telefono+redeploy nel collaudo. Dettaglio: `review` — implementato su branch `task/62-64-dashboard`, in attesa review/prova live Windows+telefono (build .NET non eseguita in ambiente Linux).

**Segnalazione:** da telefono la dashboard dice impossibile raggiungere il backend, verifica che il server sia avviato, l'URL è corretto e l'origine della dashboard sia autorizzata in Grail Backend Cors Allowed Origins. Ipotesi maintainer: origine dashboard da mobile non approvata.

**Interventi:**
1. Verificare CORS backend: origini consentite includono dominio dashboard Cloudflare, varianti workers.dev/pages.dev e accesso da telefono; niente wildcard insicura con chiave.
2. Distinguere in dashboard errore CORS, backend spento, URL sbagliato e chiave errata con messaggio chiaro.
3. Prova live da telefono dopo redeploy backend e dashboard.

**Criteri di accettazione:** dashboard da telefono raggiunge backend con origine autorizzata, errore residuo dichiarato col motivo vero.

### Task 63 — Apri dashboard: campi link Tailscale non compilati automaticamente
- [x] 63. `done` — PR #72 mergiata. Verdetto: ok in review statica; resta prova live Apri dashboard nel collaudo. Dettaglio: `review` — implementato su branch `task/62-64-dashboard`, in attesa review/prova live Windows+telefono (build .NET non eseguita in ambiente Linux).

**Segnalazione:** cliccando il link/pulsante **Apri dashboard** in Grail, la dashboard si apre ma non compila automaticamente i campi con i link/indizzi di Tailscale attesi; l'utente deve reinserirli a mano.

**Interventi:**
1. Verificare il percorso completo app → URL dashboard: quali campi devono arrivare precompilati (indirizzo Tailscale diretto/MagicDNS, eventuale porta/URL completo, nome PC se previsto) e quali non devono mai viaggiare in URL (chiavi API/dashboard, segreti, passphrase).
2. Passare i dati non segreti in modo sicuro e prevedibile (query/hash solo per valori non sensibili, oppure stato locale dashboard se già presente), con normalizzazione indirizzo Tailscale anche senza `https://` e senza porta quando il ponte HTTPS è attivo.
3. In dashboard, all'avvio da **Apri dashboard**, popolare automaticamente i campi link Tailscale, mostrarli già pronti per **Connetti** e non sovrascrivere valori già salvati/modificati dall'utente senza dichiararlo.
4. Gestire errori separati e chiari: indirizzo Tailscale assente, ponte HTTPS non pronto, MagicDNS/certificati non attivi, dashboard aperta senza parametri; in questi casi lasciare il form modificabile e indicare il passo mancante.
5. Aggiornare guida e test dashboard/app sul prefill da **Apri dashboard**, inclusa regressione che nessuna chiave finisca in URL, log o cronologia.

**Criteri di accettazione:** da Grail, **Apri dashboard** apre la dashboard con i campi link Tailscale già compilati correttamente e pronti alla connessione, senza reinserimento manuale e senza segreti in URL; se Tailscale non è pronto, il motivo viene dichiarato e il form resta correggibile.

### Task 64 — Dashboard: tasto Chiudi Fotocamera
- [x] 64. `done` — PR #72 mergiata; in merge con Task 71 Chiudi Fotocamera resta senza conferma come Apri. Verdetto: ok in review statica; resta prova live Windows apri→chiudi. Dettaglio: `review` — implementato su branch `task/62-64-dashboard`, in attesa review/prova live Windows+telefono (build .NET non eseguita in ambiente Linux).

**Segnalazione:** in dashboard serve anche un tasto **Chiudi Fotocamera** per chiudere il processo/app Fotocamera del PC quando è attivo, in coppia con il comando esistente **Apri Fotocamera**.

**Interventi:**
1. Aggiungere in dashboard il pulsante **Chiudi Fotocamera** accanto a **Apri Fotocamera**, con stato chiaro: attivo/disponibile solo se Grail rileva il processo Fotocamera in esecuzione, altrimenti disabilitato o con motivo dichiarato.
2. Instradare il comando sullo stesso motore comandi/policy esistente: chiusura mirata solo del processo/app Fotocamera di Windows, niente kill generici di altri processi, conferma coerente con l'apertura perché interrompe l'uso della webcam.
3. In Grail app, verificare processo Fotocamera attivo prima della chiusura, chiuderlo in modo pulito se possibile e dichiarare esito reale: chiusa, già chiusa/non attiva, chiusura fallita con motivo.
4. Aggiornare stato dashboard dopo l'esito senza richiedere refresh manuale e senza riaprire l'app; nessuna foto scattata, salvata o inviata.
5. Aggiornare guida e test dashboard/app sul percorso apri → chiudi Fotocamera, incluso caso processo non attivo.

**Criteri di accettazione:** da dashboard, con Fotocamera attiva sul PC, **Chiudi Fotocamera** la chiude davvero e lo stato si aggiorna; se non è attiva o la chiusura fallisce, il motivo viene dichiarato senza chiudere altri processi.

### Task 65 — Gemini Live voce in dashboard (ovunque, cuffiette/telefono)
- [x] 65. `done` — PR #74 mergiata. Verdetto: ok in review statica; restano `GEMINI_API_KEY` su Render, redeploy e prova live telefono/cuffiette nel collaudo. Dettaglio: `review` — confermato dal maintainer il 2026-12-19 e implementato su branch `task/65-gemini-live-dashboard` (PR verso `master`, non mergiata): token effimero Google coniato dal backend con `GEMINI_API_KEY` server, microfono dashboard verde/rosso, strumenti sulla stessa policy PC, contatore minuti e tetto sessione. Resta prova live da telefono con cuffiette + impostare `GEMINI_API_KEY` sul backend una volta sola. Muse revisiona e segna `done`.

**Segnalazione:** in dashboard manca Gemini Live con funzionalità di parlare con l'audio. Obiettivo maintainer: ovunque sia, con cuffiette/telefono, poter scrivere a Muse per azioni oppure usare la dashboard per parlare in audio a Gemini Live, che comanda Grail.

**Piano da ridiscutere e confermare con Lorenzo prima di implementare:**
1. Microfono in dashboard (browser/telefono): unica icona microfono verde acceso / rosso spento coerente con app, permesso microfono browser chiesto una volta sola, configurazione una volta sola e poi uso immediato a ogni apertura dashboard.
2. Chiave Gemini unica: riusare la stessa chiave Gemini già usata da Grail per la chat, senza chiedere una seconda chiave e senza inserirla ogni volta. La chiave non deve mai stare visibile nel browser, in URL, log o cronologia: il backend crea una sessione temporanea Gemini Live protetta e la dashboard usa solo quella sessione a scadenza.
3. Strumenti Grail durante la voce dashboard: function calling Gemini Live agganciato allo stesso motore comandi/policy/conferme esistente, così comandi tipo «sospendi» o «apri Fotocamera» eseguiti davvero sul PC con esito dichiarato; niente seconda policy e niente duplicazione comandi via Render/Tailscale.
4. Costi e limiti dichiarati onestamente prima della conferma: minuti audio in/out a carico della chiave Gemini del maintainer, contatore minuti, tetto sessione e comportamento senza chiave/quota/rete (voce non parte, motivo dichiarato, chat testuale resta).
5. Privacy e sicurezza da confermare: audio in streaming a Gemini solo a microfono verde, indicatore chiaro di sessione attiva, stop immediato col microfono rosso, nessuna registrazione salvata da Grail senza dichiarazione esplicita.
6. Se Lorenzo conferma: aggiornare guida, test dashboard/backend/app, criteri live da telefono con cuffiette; se non conferma, task resta fermo in `todo`.

**Criteri di accettazione (solo dopo conferma esplicita di Lorenzo):** da dashboard su telefono con cuffiette, microfono verde avvia Gemini Live senza configurazioni ripetute, conversazione audio fluida, comandi Grail eseguiti con stessa policy, microfono rosso chiude subito la sessione, chiave Gemini mai esposta nel browser.

### Task 66 — Email non funzionano e configurazione calendario poco chiara
- [x] 66. `done` — PR #71 mergiata. Verdetto: ok in review statica; resta prova live Gmail/Calendar reali nel collaudo. Dettaglio: `review` — branch `task/66-67-email-playwright`: guide Gmail/password app e Google Calendar ICS in app, errori separati, stato/rimozione segreti senza mostrarli, Prova email/calendario esiti separati. Resta prova live Gmail/Calendar reali.

**Segnalazione:** le email non funzionano: in Grail, con server IMAP Gmail `imap.gmail.com`, porta 993 e indirizzo email inserito, **Prova email** restituisce «Email IMAP non raggiungibile o accesso rifiutato (AuthenticationException). Controlla server, utente e password app». Anche il calendario non è chiaro da configurare: il campo **Indirizzo privato ICS** è presente, ma l'utente non sa dove prendere l'indirizzo né se è già salvato.

**Interventi:**
1. **Guida passo passo Gmail/password app dentro Grail:** spiegare in parole normali, accanto ai campi email, che per Gmail non va la password normale dell'account ma una **password app** Google; passi brevi per crearla (account Google, sicurezza, verifica in due passaggi attiva, password per le app), dove incollarla in Grail, pulsante/link per aprire la pagina Google giusta e nota che la password app va inserita solo dentro Grail, mai in chat.
2. **Errori email chiari e separati:** distinguere password app mancante/sbagliata, verifica in due passaggi o password app non attiva, IMAP non abilitato, server/porta sbagliati, rete non raggiungibile e accesso rifiutato da Google; vietato il solo generico `AuthenticationException` senza rimedio. Se la password app risulta già salvata, dichiararlo senza mostrarla e permettere di sostituirla o rimuoverla.
3. **Guida passo passo Google Calendar ICS dentro Grail:** spiegare dove trovare l'**indirizzo segreto in formato iCal** (Google Calendar, impostazioni del calendario scelto, integra calendario, indirizzo segreto iCal), differenza tra indirizzo pubblico e segreto, pulsante/link per aprire Google Calendar, avviso a non condividere l'indirizzo segreto e stato chiaro se un indirizzo ICS è già salvato senza mostrarlo.
4. **Verifica guidata separata:** **Prova email** e **Prova calendario** devono dare esiti separati e comprensibili: email ok con numero messaggi/non lette o errore col passo mancante; calendario ok con prossimi eventi o errore col passo mancante. Salvataggio segreti cifrati sul PC e rimozione segreti restano come già previsto, senza mai chiedere password app o indirizzo ICS in chat, URL o log.
5. Aggiornare guida, primo avvio/impostazioni collegate e test su messaggi di errore email/calendario e stato segreti salvati, senza usare credenziali reali nei test.

**Criteri di accettazione:** utente normale configura Gmail con password app e Google Calendar con indirizzo segreto iCal seguendo solo le indicazioni in Grail; **Prova email** e **Prova calendario** riescono oppure dichiarano il motivo vero e il passo da correggere, senza errori generici e senza esporre segreti.

### Task 67 — Playwright: connessione estensione Chrome con token salvato una volta
- [x] 67. `done` — PR #71 mergiata; aggancio 68 corretto in merge (token dalla scheda semplificata salvato cifrato una volta sola, non solo-sessione). Verdetto: ok in review statica; resta prova live Chrome primo+secondo collegamento. Dettaglio: `review` — branch `task/66-67-email-playwright`: token ufficiale `PLAYWRIGHT_MCP_EXTENSION_TOKEN` chiesto una volta in Collega al browser, salvato DPAPI, riusato via ambiente processo figlio, sostituisci/rimuovi, errori separati. Aggancio Task 68: scheda semplificata Strumenti riusa `HasSavedExtensionToken`/`SaveExtensionToken`/`RemoveExtensionToken`/`ConnectAsync` e snapshot. Resta prova live Chrome reale primo+secondo collegamento.

**Segnalazione:** molto spesso Grail restituisce «Playwright extension not found» e Playwright funziona molto male. L'estensione Chrome di Playwright fornisce un token da inserire, probabilmente come variabile d'ambiente. Richiesta maintainer: spostare la connessione verso il collegamento diretto con l'estensione tramite token; cliccando in Grail **Collega al browser**, Grail chiede il token una volta sola, poi lo salva in locale per sempre e lo riusa senza richiederlo a ogni avvio.

**Interventi:**
1. Verificare il meccanismo ufficiale attuale Playwright MCP/estensione Chrome: dove l'estensione mostra il token, quale variabile d'ambiente o parametro di avvio lo accetta, durata/scadenza del token e cosa succede se l'estensione viene reinstallata o Chrome viene riavviato; riusare il percorso ufficiale, niente surrogati silenziosi o scraping reinventato.
2. In Grail, al primo **Collega al browser** senza token salvato, chiedere il token una volta sola in un campo dedicato dentro l'app, con guida passo passo breve per copiarlo dall'estensione Chrome e nota che il token va inserito solo dentro Grail, mai in chat.
3. Salvare il token in locale in modo protetto/cifrato sul PC (come gli altri segreti Grail), riusarlo automaticamente a ogni avvio/collegamento successivo senza richiederlo, dichiarare se è già salvato senza mostrarlo e permettere di sostituirlo o rimuoverlo se l'estensione genera un nuovo token.
4. Passare il token al processo Playwright MCP solo tramite il canale ufficiale previsto (variabile d'ambiente del processo figlio o parametro equivalente), senza esporlo in URL, log, report, dashboard o cronologia; redazione segreti inclusa.
5. Errori chiari e separati al posto del generico «extension not found»: estensione Chrome non installata, estensione installata ma token mancante, token sbagliato/scaduto, Chrome chiuso o profilo sbagliato, Playwright MCP non avviato; per ogni caso indicare il passo da correggere e, se serve un nuovo token, riaprire la richiesta una volta sola.
6. Prova live end-to-end su Chrome reale: primo collegamento con inserimento token, riavvio Grail e secondo collegamento senza reinserire il token, navigazione/lettura pagina e compilazione sicura senza invio; aggiornare guida e test su salvataggio/rimozione token ed errori separati, senza token reali nei test.

**Criteri di accettazione:** cliccando **Collega al browser**, Grail chiede il token dell'estensione Chrome solo la prima volta, lo salva protetto in locale e ai collegamenti successivi si connette a Playwright senza reinserirlo e senza «extension not found» generico; se estensione, token o Chrome non sono pronti, il motivo vero e il passo mancante vengono dichiarati.

### Task 68 — Preconfigurato attivo all'apertura: apri Grail e non ci pensi più
- [x] 68. `done` — PR #73 mergiata. Verdetto: ok in review statica; resta prova live Windows riavvio/persistenza nel collaudo. Dettaglio: `review` — branch `task/68-69-automatico-impostazioni`, PR verso `master` (non mergiata). Scheda Browser semplificata in Strumenti con Collega/Disconnetti, campo/stato token agganciati al servizio esistente (aggancio corretto in merge PR #73: token incollato qui salvato cifrato una volta sola via Task 67 e riusato, mai mostrato/loggato); ricollegamento browser automatico se già configurato, Disconnetti manuale salvato; proiezione dashboard attiva di default salvo spegnimento manuale salvato; Muse in ascolto all'avvio da configurazione salvata; RustDesk attivo di default se installato e non spento a mano; cartelle Tutte di default al primissimo avvio con toggle toglibile e scelta salvata; backup attivo di default se configurato, spegnimento manuale salvato; mai configurate restano spente e guidate, errori dichiarati senza bloccare l'app. Verifiche statiche XAML/handler/nomi; resta prova live Windows riavvio/persistenza.

**Segnalazione/principio maintainer:** le cose preconfigurate devono avere il toggle attivo in automatico. Una volta aperta l'app Grail, l'utente non si aspetta di dover attivare le cose a mano ogni volta: apri Grail e non ci pensi più. Le configurazioni già salvate devono ripartire da sole all'avvio, con disattivazione solo manuale esplicita quando l'utente la sceglie.

**Interventi:**
1. **Browser in Strumenti, scheda semplificata:** il collegamento al browser deve stare nelle schede normali, in **Strumenti**, fuori dalle impostazioni. La scheda completa può restare in impostazioni, ma in Strumenti serve una scheda browser semplificata con **Collega al browser**, inserimento token dell'estensione Chrome (coerente col Task 67: chiesto una volta sola e salvato protetto in locale) e stato chiaro del collegamento.
2. **Connessione browser automatica all'avvio:** quando Grail si apre e browser/token sono già configurati, Grail si connette al browser in automatico senza clic manuali. Resta possibile **Disconnetti** manuale; se Chrome, estensione o token non sono pronti, dichiarare il motivo vero senza bloccare il resto dell'app e senza richiedere il token a ogni avvio.
3. **Proiezione schermo dashboard web sempre attiva:** la proiezione schermo dalla scheda dashboard web deve essere sempre attiva in automatico all'apertura di Grail, senza doverla accendere a mano ogni volta; resta lo spegnimento manuale esplicito e la dichiarazione onesta se Tailscale diretto non è pronto, senza riserva silenziosa.
4. **Configurazioni Muse sempre attive:** collegamento Muse e ascolto comandi già configurati devono ripartire attivi da soli a ogni apertura di Grail, senza disattivare/riattivare a mano per passare da ambra a verde; stato verde solo se davvero in ascolto, altrimenti motivo chiaro.
5. **RustDesk sempre attivo di default:** RustDesk non deve nascere disattivato a ogni apertura di Grail: se già installato/configurato, all'avvio di Grail deve risultare attivo in automatico e pronto per il controllo da telefono, con ID e stato chiari in scheda Strumenti/dashboard. Resta lo spegnimento manuale esplicito; se RustDesk non è installato, non è configurato o non parte, dichiarare il motivo vero e guidare al passo mancante senza bloccare il resto dell'app e senza riattivazioni manuali ripetute.
6. **Cartelle autorizzate Tutte di default al primo avvio:** al primo avvio di Grail, le cartelle autorizzate devono essere di default **Tutte** attive, senza doverle accendere a mano. L'utente può poi togliere il toggle **Tutte** in qualsiasi momento e restringere le cartelle autorizzate; la scelta viene salvata e rispettata ai riavvii successivi, senza riattivare **Tutte** da sola contro la volontà dell'utente. Restano i blocchi di sicurezza già previsti su percorsi sensibili, `..`, UNC e symlink fuori radice.
7. **Backup sempre attivo:** il backup deve essere sempre attivo di default all'apertura di Grail, senza doverlo accendere a mano ogni volta; se già configurato riparte da solo secondo la configurazione salvata, con spegnimento solo manuale esplicito e motivo chiaro se non può partire. Coerente con la pipeline report/backup unica: niente backup spento in silenzio.
8. **Regola generale preconfigurato attivo:** audit delle altre funzioni già configurate dall'utente (report, osservatore/occhi impliciti, automazioni e strumenti già abilitati): all'avvio ripartono secondo la configurazione salvata, toggle attivo di default per le cose preconfigurate, nessuna attivazione manuale ripetuta. Le funzioni mai configurate restano spente e guidate, niente attivazioni sorprese senza configurazione.
9. Aggiornare guida, primo avvio, sidebar Strumenti e test su ripartenza automatica da configurazione salvata, disconnessione/spegnimento manuale e stati di errore separati, senza segreti reali nei test.

**Criteri di accettazione:** aprendo Grail con browser, proiezione dashboard, Muse e RustDesk già configurati, tutto riparte attivo da solo: browser collegato dalla scheda semplificata in Strumenti, proiezione schermo dashboard attiva, Muse verde in ascolto, RustDesk attivo di default e pronto da telefono, backup sempre attivo; al primo avvio le cartelle autorizzate sono **Tutte** di default e l'utente può togliere il toggle, con scelta salvata ai riavvii; l'utente interviene solo se vuole disconnettere o spegnere qualcosa, oppure se un errore dichiarato richiede un passo preciso.

### Task 69 — Impostazioni tutte in ordine con pin di fissaggio salvato
- [x] 69. `done` — PR #73 mergiata. Verdetto: ok in review statica; resta prova live Windows pin/persistenza nel collaudo. Dettaglio: `review` — branch `task/68-69-automatico-impostazioni`, PR verso `master` (non mergiata). Impostazioni apre direttamente tutte le voci in ordine come «apri tutte» (via accesso rapido/altre impostazioni, tema in testa alla pagina), vista salvata; pin a destra di ogni voce accanto al pallino di stato, fissate in alto nel blocco Fissate, sfissa torna in ordine, salvataggio automatico immediato per sempre, ricerca funzionante anche con le fissate. Verifiche statiche XAML/handler/nomi; resta prova live Windows riavvio/persistenza pin.

**Segnalazione maintainer:** cliccando su Impostazioni si vedono accesso rapido, un elenco di impostazioni e altre impostazioni. Al primo avvio di Grail devono essere mostrate tutte le impostazioni in ordine, esattamente come cliccando «apri tutte», e questa vista deve restare salvata.

**Interventi:**
1. **Tutte le impostazioni in ordine al primo avvio:** aprendo Impostazioni, mostrare di default l'elenco completo delle impostazioni in ordine, come con «apri tutte», senza nasconderne una parte dietro accesso rapido/altre impostazioni. La scelta e l'ordinamento devono essere salvati e ritrovati uguali ai riavvii successivi.
2. **Pin di fissaggio a destra di ogni impostazione:** a destra di ogni voce impostazione, senza togliere il pallino verde di stato, aggiungere anche il pin di fissaggio, con stato visivo chiaro fissata/non fissata e tooltip comprensibile.
3. **Impostazioni fissate in alto:** cliccando il pin, l'impostazione viene fissata in alto nell'elenco, in una sezione o blocco fissate ben distinguibile; cliccando di nuovo il pin viene sfissata e torna nella sua posizione in ordine. Le altre impostazioni restano visibili sotto in ordine.
4. **Configurazione salvata in automatico per sempre:** ogni fissaggio/sfissaggio viene salvato subito in automatico nella configurazione locale, senza pulsante Salva separato, e resta valido a ogni riavvio di Grail finché l'utente non lo cambia.
5. Ricerca impostazioni, pallino verde e navigazione devono continuare a funzionare con le voci fissate; aggiornare guida e test su primo avvio elenco completo, fissaggio in alto, sfissaggio e persistenza dopo riavvio.

**Criteri di accettazione:** al primo avvio Impostazioni mostra tutte le voci in ordine come «apri tutte»; ogni voce ha pallino verde e pin a destra; fissando una voce col pin va in alto e resta fissata in automatico per sempre, anche dopo riavvio, finché non viene sfissata.
### Task 70 — Via AGY lento dalla chat Grail: Muse coordinatore Antigravity da remoto via ponte Grail
- [x] 70. `done` — PR #76 mergiata; in merge con Task 71 i prompt ponte eseguono subito senza conferma locale. Verdetto: ok in review statica; resta prova live PC con agy autenticata nel collaudo. Dettaglio: `review` — implementato su branch `task/70-ponte-antigravity` (PR aperta, non mergiata): verifica fattibilità 2026-12-19 e strada scelta in DECISIONS/PROGRESS; resta prova live su PC con agy autenticata (tempi, prompt vero, continuazione, stop) e build/test Windows.

**Segnalazione maintainer (2026-12-18):** AGY dentro Grail chat, che richiama l'applicazione Antigravity installata sul computer quando l'utente chiede di scrivere codice, è troppo lento: deve sempre aprire l'applicazione, usare la CLI e tutto il giro. Questa cosa va tolta completamente da Grail chat. Al suo posto: Grail fa da intermediario/ponte tra Muse e Antigravity sul PC del maintainer, e Muse da remoto coordina Antigravity al posto suo — accede alle sessioni, scrive prompt, manda avanti il lavoro, legge output — mentre il computer resta acceso. Il canale deve essere veloce ed efficiente; priorità dichiarata dal maintainer a velocità ed efficienza.

**Prima di implementare — esplorare soluzioni e verificare fattibilità di nuovo (obbligatorio):** il maintainer ha esplicitamente chiesto che, al momento dell'implementazione di questo task, si esplori di nuovo le soluzioni disponibili e si verifichi la fattibilità sul campo prima di scrivere codice, senza dare per scontate le note qui sotto (raccolte da una prima ricerca il 2026-12-18, da riverificare: versioni, comandi e strumenti community possono cambiare).

**Soluzioni da valutare nella verifica di fattibilità:**
1. **`agy -p` non interattivo con `--output-format stream-json` (o `json`):** prompt singolo da riga di comando con eventi in streaming, senza aprire l'app grafica ogni volta. Valutare tempi reali di avvio, formato eventi, gestione errori/quota e come Grail li inoltra a Muse.
2. **Sessioni continue/ripristinabili:** continuazione dell'ultima conversazione e ripresa per id conversazione, per mandare avanti un lavoro in più prompt senza ripartire da zero; verificare come elencare/identificare le sessioni esistenti dal ponte.
3. **Remote Control Antigravity:** controllo da browser di una sessione locale, da valutare come strada ufficiale se espone prompt/output in modo programmabile o solo interfaccia umana.
4. **CDP headless:** controllo headless dell'IDE Antigravity via Chrome DevTools Protocol (porta di default da verificare), come fanno strumenti community di automazione (prompt, gestione sessioni chat, stato istanze, output JSON/eventi). Verificare disponibilità reale, licenza e manutenzione degli strumenti esistenti prima di dipenderne.
5. **`agy-remote` via Tailscale:** ponte self-hosted già esistente per sessioni `agy` locali raggiungibili da remoto via Tailscale/Wi-Fi locale (terminale specchiato, approvazioni strumenti, transcript locale, hook di approvazione). Valutare se riusarlo o prenderne il modello invece di reinventare il ponte.
6. **Riuso 1000+ stelle:** come da regola vincolante del maintainer, esplicitare e applicare il riuso di codice da repository GitHub affermati con 1000+ stelle (licenza compatibile MIT/Apache/BSD e attribuzione) invece di reinventare da zero; se uno strumento reinventato funziona male, sostituirlo con codice riusato da repo 1k+. Verificare stelle, licenza e stato di manutenzione di ogni candidato nella fase di fattibilità, non a memoria.

**Interventi (dopo verifica di fattibilità):**
1. **Rimozione AGY lento da Grail chat:** togliere completamente il percorso per cui parlare con l'assistente Grail e chiedere codice richiama AGY/applicazione Antigravity in modo lento; niente fallback silenzioso verso quel percorso. La chat Grail resta per tutto il resto.
2. **Ponte Grail veloce ed efficiente:** Grail sul PC espone a Muse un canale rapido per coordinare Antigravity: invio prompt, elenco/stato sessioni, continuazione sessione, lettura output/eventi in streaming, stop di una generazione in corso. Niente apertura dell'app grafica a ogni prompt se la strada scelta non lo richiede.
3. **Muse coordinatore da remoto:** Muse può, con PC acceso e Grail aperto, scrivere prompt ad Antigravity, seguire l'output, mandare avanti il lavoro in più passi e riferire al maintainer; decisioni e merge restano al maintainer secondo le regole già in vigore.
4. **Stati ed errori onesti:** se Antigravity/`agy` non è installato, non è autenticato, la quota è esaurita o una sessione non risponde, il ponte dichiara il motivo vero a Muse e in app, senza fingere successo e senza bloccare il resto di Grail.
5. Aggiornare guida, impostazioni/schede coinvolte e test: rimozione percorso AGY da chat, invio prompt e lettura output via ponte con doppio finto in test, continuazione sessione, errori dichiarati, nessun segreto reale nei test, nei log o negli URL.

**Criteri di accettazione:** prima dell'implementazione esiste una verifica di fattibilità aggiornata con la strada scelta tra `agy -p` stream-json, sessioni continue, Remote Control, CDP headless e `agy-remote` via Tailscale, riuso 1000+ stelle valutato con licenza e attribuzione; AGY lento non è più richiamato da Grail chat; con PC acceso e Grail aperto Muse coordina Antigravity da remoto via ponte Grail veloce ed efficiente — prompt, sessioni e output — senza aprire l'app grafica a ogni giro e con errori dichiarati onestamente.
### Task 71 — Eliminare completamente le conferme locali sì/no
- [x] 71. `done` — PR #75 mergiata (hibernate Windows vero unica eccezione, mai da remoto). Verdetto: ok in review statica; resta prova live Windows/dashboard/AgentLink nel collaudo. Dettaglio: `review`

**Segnalazione maintainer (2026-12-18):** eliminare completamente le conferme locali sì/no e i prompt di conferma in Grail. Motivazione dichiarata: a livello di protezione le cartelle sono quasi tutte in sola lettura, quindi le conferme sono attrito inutile. Vale anche per la dashboard: quando si apre la Fotocamera dalla dashboard non deve comparire «conferma», si apre e basta. Esempio live stessa sera: comando Muse via AgentLink «apri Spotify e riproduci» arrivato al PC, ma Lorenzo ha dovuto schiacciare «applica»/conferma locale perché partisse — da rimuovere e bypassare: Grail deve fare da solo in automatico, senza intervento locale. Esempi live aggiuntivi stessa sera: anche «pausa musica» e «ibernazione PC» (terminologia maintainer: PC dorme, `suspend_pc:suspend`) chiedono conferma dal PC — da rimuovere e bypassare in automatico, senza intervento locale.

**Interventi:**
1. **Niente conferme locali:** rimuovere completamente prompt e dialoghi sì/no di conferma locale per le azioni Grail (chat, voce Gemini Live, widget, dashboard, AgentLink/Muse, Tailscale diretto, automazioni), senza sostituirli con doppie conferme o passaggi equivalenti nascosti.
2. **Dashboard senza conferma:** i comandi dalla dashboard, incluso Apri Fotocamera, partono subito al clic, senza schermata o pulsante di conferma aggiuntivo; esito ed errori restano dichiarati in dashboard.
3. **Protezione residua dichiarata:** restano i limiti non interattivi già decisi — cartelle quasi tutte in sola lettura, allowlist, blocchi sensibili, stop emergenza e pausa privacy automatica su password/carte/codici — che non sono prompt di conferma e non vanno rimossi con questo task senza nuova decisione del maintainer.
4. Aggiornare guida, testi UI/dashboard che promettono conferme e test: azione eseguita senza prompt, Fotocamera da dashboard aperta senza conferma, errori dichiarati, nessuna conferma residua raggiungibile.

**Criteri di accettazione:** nessuna conferma locale sì/no compare in app o dashboard per le azioni Grail; Apri Fotocamera da dashboard apre e basta; comandi Muse via AgentLink tipo «apri Spotify e riproduci», «pausa musica» e «ibernazione PC» vengono eseguiti da soli in automatico senza «applica»/conferma locale; protezioni non interattive (sola lettura cartelle, allowlist, blocchi sensibili, stop emergenza, pausa privacy automatica) restano attive e dichiarate.

## Fase fix futura (segnalazione maintainer, 2026-12-19)

### Task 72 — Grail Voice dashboard: popup consenso microfono browser telefono e PC
- [ ] 72. `review` — implementato in locale il 2026-12-19, in attesa review/prova live telefono+PC e redeploy dashboard. Causa trovata nel codice: `public/_headers` serviva `Permissions-Policy: microphone=()`, che blocca `getUserMedia` per l'origine stessa — nessun popup Chrome, anche con permesso sito già su «Consenti». Fix: `microphone=(self)` (camera/geolocation restano vietate), richiesta solo al clic e subito dentro il gesto, stati distinti mai-chiesto/popup in attesa/consentito/negato/bloccato/assente-occupato/contesto non sicuro, caso «Consenti» già dato senza falso negato (errore vero dichiarato), guida sblocco impostazioni sito telefono+PC. Verifiche: build Angular ok, spec voce 10/10; resta prova live popup telefono+PC dopo redeploy dashboard.

**Segnalazione:** usando Grail Voice dalla dashboard su telefono, il browser nega l'utilizzo del microfono e non compare il popup di consenso Chrome («Grail vuole usare il microfono»); l'utente non può consentire spontaneamente dalle impostazioni di Chrome del telefono. Stessa cosa anche da browser PC, non solo telefono. Integrazione maintainer 2026-12-19: da Chrome PC è possibile impostare manualmente «Consenti» per il microfono di Grail nelle impostazioni del sito, ma nonostante il permesso già concesso la dashboard continua a dire di dare il permesso microfono.

**Interventi:**
1. Al clic sul microfono Grail Voice in dashboard, richiedere il permesso microfono dal gesto utente in modo che Chrome mostri il popup di consenso, su telefono e su browser PC.
2. Distinguere e dichiarare gli stati: permesso mai chiesto, popup in attesa, consentito, negato dall'utente, negato/bloccato dal browser o da impostazioni sito, microfono assente/non disponibile, contesto non sicuro. Verificare in particolare il caso Chrome PC con permesso sito già impostato su «Consenti»: la dashboard non deve continuare a chiedere un permesso già concesso né mostrare un falso stato negato; se la richiesta reale fallisce nonostante il consenso, dichiarare l'errore vero del browser.
3. Se il permesso risulta già negato/bloccato e il popup non può ricomparire, guidare in parole normali a sbloccarlo dalle impostazioni del sito in Chrome (telefono e PC), senza lasciare l'utente davanti a un errore generico.
4. Nessuna richiesta microfono all'apertura dashboard senza gesto utente; microfono rosso resta spento e sessione voce non parte finché il consenso non è concesso.
5. Aggiornare guida e test dashboard sul percorso consenso microfono telefono e PC: primo clic con popup, consenso concesso, consenso negato, permesso già bloccato.

**Criteri di accettazione:** da dashboard su telefono e su browser PC, cliccando il microfono Grail Voice compare il popup Chrome di richiesta microfono quando il permesso non è ancora deciso; concesso il consenso la voce parte, incluso il caso Chrome PC con «Consenti» già impostato nelle impostazioni del sito senza falsa richiesta ripetuta; negato o bloccato il motivo e il passo per sbloccarlo vengono dichiarati chiaramente.

### Task 73 — Playwright: estensione rilevata su disco ma non risponde (Chrome chiuso o altro profilo)
- [ ] 73. `review` — implementato in locale il 2026-12-19, in attesa review/prova live Chrome reale. Causa trovata nel codice: in modalità `--extension` il collegamento all'estensione è pigro, ma `ConnectAsync` dichiarava «connesso» dopo il solo handshake MCP/tools-list (riuscito anche con Chrome chiuso/profilo sbagliato/token non valido): il guasto esplodeva al primo comando e lo stato residuo restava «connesso». Fix: prova live `browser_tabs` obbligatoria prima di dire connesso (fallita = errore distinto col punto di rottura, processo residuo chiuso), stati distinti estensione assente/non rispondente, Chrome chiuso/profilo sbagliato, nessuna scheda concessa, token mancante/rifiutato, timeout estensione, MCP non avviato; ricollegamento automatico al comando successivo quando Chrome col profilo giusto torna disponibile (token salvato riusato, Disconnetti manuale rispettato); preset MCP generico lasciato dov'è. Verifiche: test C# nuovi scritti ma build/test .NET non eseguiti in questo ambiente (SDK non installabile, quota disco); resta prova live Chrome reale.

**Segnalazione:** durante la lettura della struttura accessibile di una pagina, Playwright segnala errore: estensione rilevata su disco ma non risponde; Chrome potrebbe essere chiuso o aperto con un altro profilo, e viene chiesto di aprire Chrome col profilo dove è installato Playwright MCP Bridge. Precisazione maintainer 2026-12-19: l'estensione è installata e funzionante e il token è già stato inserito, ma l'errore compare a ogni comando Playwright, anche quelli preconfigurati tipo «leggi pagina»: non è un problema di setup mancante, è la connessione/comando che fallisce nonostante estensione e token a posto.

**Interventi:**
1. Distinguere e dichiarare in parole normali gli stati reali: estensione non installata, estensione installata su disco ma Chrome chiuso, Chrome aperto con profilo diverso da quello con Playwright MCP Bridge, estensione presente ma non connessa/non rispondente, nessuna scheda concessa, token mancante o non valido.
2. Guidare il recupero senza attrito inutile: aprire Chrome col profilo giusto (quello con Playwright MCP Bridge), verificare che l'estensione sia attiva e collegata, concedere una scheda se serve; quando possibile proporre l'azione diretta da Grail invece del solo messaggio di errore.
3. Ricollegamento automatico quando Chrome col profilo giusto viene aperto, coerente con Task 67/68 (token chiesto una volta sola e salvato, connessione automatica all'avvio, disconnetti manuale salvato): la lettura struttura accessibile non deve restare bloccata da uno stato residuo dopo che il browser giusto è tornato disponibile.
4. Errori onesti e separati in chat/report: niente falso «connesso» se l'estensione non risponde davvero, niente errore generico se la causa è solo profilo Chrome sbagliato.
5. Verificare il percorso comando vero con estensione installata/funzionante e token già inserito: ogni comando Playwright, inclusi quelli preconfigurati tipo «leggi pagina» e lettura struttura accessibile, deve arrivare all'estensione e tornare con esito; se fallisce, dichiarare il punto esatto di rottura (ponte MCP, token salvato non usato/non valido, profilo, scheda, timeout) invece del generico «estensione non risponde».
6. Aggiornare guida e test sul percorso: Chrome chiuso, profilo sbagliato, profilo giusto riaperto, estensione non rispondente, scheda non concessa, comandi preconfigurati «leggi pagina» con token già inserito, lettura struttura accessibile riuscita dopo recupero.

**Criteri di accettazione:** se Chrome è chiuso o aperto con un altro profilo, Grail dichiara chiaramente che serve aprire Chrome col profilo dove è installato Playwright MCP Bridge e guida quel passo; aperto il profilo giusto con estensione attiva e token già inserito, Playwright si ricollega e ogni comando riesce, inclusi quelli preconfigurati tipo «leggi pagina» e la lettura della struttura accessibile, senza reinstallare né reinserire token; se un comando resta in errore nonostante estensione funzionante e token inserito, il motivo dichiarato è il punto esatto di rottura, distinto dagli altri stati.

### Task 74 — Pulsante «Verifica ultimo report» backup GitHub: ripristinare hold-to-confirm
- [ ] 74. `review` — implementato localmente il 2026-12-19 su conferma maintainer (hold-to-confirm ripristinato da cronologia Git, solo su questo pulsante); in attesa review Muse, build/test .NET e prova live Windows. Non segnare `done` finché non verificato.

**Segnalazione:** nella scheda Backup GitHub, il pulsante «Verifica ultimo report» prima era un hold-to-confirm (tenere premuto con animazione); ora non funziona e non c'è più l'animazione di hold. Il maintainer chiede di ripescare il codice vecchio di quel pulsante, perché ora come ora non è proprio il massimo.

**Interventi:**
1. Recuperare dalla cronologia Git il codice precedente del pulsante «Verifica ultimo report» nella scheda Backup GitHub: comportamento hold-to-confirm, animazione di avanzamento durante la pressione e attivazione solo a hold completato.
2. Ripristinare quel comportamento senza reintrodurre conferme locali generiche rimosse dal Task 71: l'hold resta solo su questo pulsante, come protezione mirata già scelta dal maintainer, con spiegazione chiara in scheda (decifratura solo in memoria, non ripristina il PC, non scrive file in chiaro, frase segreta già salvata non richiesta di nuovo).
3. Verificare che rilasciare prima del completamento annulli senza eseguire la verifica, e che a hold completato la verifica parta davvero con esito dichiarato (report integro, errore, backup non configurato).
4. Aggiornare guida e test sul pulsante: hold completato, hold rilasciato prima, animazione visibile, nessun doppio avvio.

**Criteri di accettazione:** nella scheda Backup GitHub il pulsante «Verifica ultimo report» torna hold-to-confirm con animazione come prima; tenuto premuto fino in fondo esegue la verifica e dichiara l'esito, rilasciato prima non esegue nulla.

### Task 75 — Investigare perché la connessione AgentLink salta ogni tanto
- [ ] 75. `diagnosi` — investigazione codice fatta il 2026-12-19, causa dell'evento riportato NON dimostrata: nessuna modifica codice per questo task, come da vincolo. Resta in attesa di evidenza live (vedi esito sotto) e review Muse.

**Esito diagnosi 2026-12-19 (nessuna modifica codice):** nel clone non ci sono log app/backend, orari dell'evento, esiti long polling, stato Render/PC/rete al momento del salto, quindi la causa non è dimostrabile. Meccanismi plausibili verificati nel codice, nessuno provato per quell'evento: (1) long poll client 20 s contro timeout HttpClient condiviso 30 s — un cold start/riavvio Render Free o latenza di rete oltre ~10 s fa scadere il client prima della risposta, poi il retry con backoff (1/2/5/10/30 s) riconnette e la richiesta in coda arriva; (2) rete o PC in standby; (3) loop fermato dopo 401/disabled senza watchdog periodico di riavvio; (4) comando lungo eseguito in serie nel loop che ritarda il poll successivo; (5) rate limit backend 429 con Retry-After; (6) TTL comandi remoti (default 120 s). Evidenza mancante per chiudere: timestamp dell'evento, audit client `long_poll_commands` (ErrorKind/HTTP), log Render (cold start/riavvio), stato PC/rete/Tailscale, eventuali 401/429, id/TTL del comando, ultimo heartbeat/contatto device.

**Segnalazione:** la connessione AgentLink tra Muse e Grail sul PC ogni tanto salta: una richiesta (processo che consuma più RAM) non è arrivata finché la connessione non è tornata, poi è andata. Il maintainer chiede di investigare sul perché.

**Interventi:**
1. Investigare prima di toccare il codice: raccogliere evidenze su quando la connessione salta (log app/backend, orari, esiti long polling, riconnessioni/backoff, Render Free che dorme o si riavvia, PC in standby/ibernazione, rete/Tailscale, chiave/ruolo, timeout e TTL comandi scaduti in coda) e distinguere le cause con prove, non a intuito.
2. **Se non si trova il perché giusto, non effettuare modifiche**: niente fix a tentativi, niente workaround silenziosi; dichiarare cosa è stato verificato, cosa resta ignoto e quale evidenza servirebbe per chiudere la diagnosi.
3. Solo con causa dimostrata: proporre/implementare la correzione mirata sulla causa vera (una strada attiva, riuso librerie/tool maturi e codice GitHub 1000+ stelle con licenza compatibile se serve), con test di regressione sul percorso che saltava.
4. Verificare live che una richiesta AgentLink arrivi ed esegua dopo il fix, e che un'interruzione vera venga dichiarata col motivo invece di sembrare un silenzio inspiegabile.
5. Aggiornare guida e test solo se la diagnosi porta a una modifica reale.

**Criteri di accettazione:** causa dei salti AgentLink dimostrata con evidenze e corretta, con prova live di richiesta riuscita; oppure, se la causa non si trova, nessuna modifica effettuata e diagnosi dichiarata onestamente con le verifiche fatte e l'evidenza mancante.

### Task 76 — Agent Desktop integrato silenzioso: via screenshot, occhi da albero accessibilità

**Stato:** `done` — implementato su branch separato, collaudato dal maintainer (occhi VS Code ok, pulsante Installa, iconcina widget) e mergiato su master il 2026-12-20 preservando i fix Task 72-77 già su master. Build/test .NET NON eseguiti nell'ambiente di lavoro (quota installazione SDK + Linux/WPF): controlli statici/grep triplo controllo soltanto.

**Esito implementazione:** occhi solo agent-desktop Vercel Labs (Apache-2.0, ~29k stelle) come binario nativo incluso in `agent-desktop/` accanto all'exe (`scripts/fetch-agent-desktop.ps1`, versione 1.4.1, verifica SHA256 se checksums presenti; build-exe lo copia nello zip), chiamato in locale invisibile (snapshot/get/list-windows, envelope JSON, mai PATH/npm/account). Screenshot occhi rimossi senza fallback: cancellati `ScreenVisionService`, `CaptureScreenTool` (`capture_screen`), `WindowsCopilotScreenProbe`, tool `ui_capture_screenshot_fallback`, `GeminiClient.AnalyzeImageAsync`, fallback vision coordinatore; proiezione dashboard Tailscale/RustDesk distinta e mantenuta (`CaptureProjectionFrame`). Limiti dichiarati: binario non firmato (Smart App Control può bloccarlo), VS Code/Electron 10–25 s di assestamento a freddo (timeout on-demand 30 s + riletture), testo editor max 2048 caratteri/lettura con limite dichiarato con i numeri.

**Problema (prove live maintainer):** gli occhi attuali mandano essenzialmente uno screenshot a Gemini Voice: riconoscono l'app e il nome del file aperto (es. Visual Studio Code) ma non leggono il contenuto del file a schermo, e ogni screenshot consuma molti token API. Il maintainer vuole sostituire questa strada con **Agent Desktop di Vercel Labs** (repo GitHub affermato, circa 29.000 stelle, licenza Apache-2.0 da riverificare in implementazione), che legge l'albero di accessibilità Windows (UI Automation) e restituisce elementi strutturati con riferimenti stabili, integrato **in modo silenzioso come codice/libreria**: nessun account, nessun software separato da installare/configurare per l'utente, nessuna password o setup aggiuntivo al primo avvio. OCR locale/WinRT resta solo eventuale secondo passo futuro, non in questo task.

**Vincoli vincolanti del maintainer:**
1. Lavoro **obbligatoriamente in un branch separato** da `master` aggiornato; mai diretto su `master`.
2. **Prima del merge il maintainer testa Grail su quel branch** e decide lui: merge su `master` solo se il test live funziona e lui lo approva.
3. In quel branch **rimuovere completamente lo screenshot** e tutto il codice collegato (cattura, invio a Gemini Voice/chat, UI, impostazioni, test e guida): **niente fallback screenshot**, niente doppia strada, niente consumo token da immagini.
4. Resta **solo Agent Desktop** come occhi/percezione strutturata, integrato come libreria/codice riusato da repo 1000+ stelle con licenza compatibile e attribuzione; vietati surrogati silenziosi e reinvenzioni da zero.
5. Se Agent Desktop non funziona, dichiarare onestamente il motivo (errore/elemento non esposto dall'app) senza ripiegare sullo screenshot rimosso.

**Interventi (quando il maintainer darà il via):**
1. Verificare repo/licenza/API Agent Desktop e scegliere integrazione silenziosa nell'exe finale (libreria/binario incluso, zero setup utente, zero account, strumenti inutilizzati fermi senza peso RAM/CPU).
2. Collegare occhi/osservatore e strumenti Grail (chat e Gemini Live) all'albero accessibilità: finestra attiva, elementi, nomi/ruoli/valori/testo esposto, riferimenti stabili per azioni tipizzate con la stessa policy esistente.
3. Rimuovere completamente screenshot e codice dipeso nel branch, ripulendo UI, impostazioni, test, guida e dipendenze.
4. Test automatici su lettura albero, rimozione screenshot (nessun riferimento vivo) ed errori dichiarati.
5. Consegnare al maintainer branch + istruzioni di prova; **fermarsi prima del merge** in attesa del suo test e della sua approvazione.

**Test live obbligatori del maintainer sul branch (prima del merge):**
1. Aprire un file in **Visual Studio Code** e chiedere a Grail (voce Gemini Live e/o chat): «cosa sto guardando? Riassumimi cosa fa questo modulo/file» — Grail deve leggere il contenuto reale esposto dall'editor e riassumerlo correttamente, non solo riconoscere app e nome file.
2. Ripetere con un secondo file/app diversa e con una finestra senza testo utile esposto: nel secondo caso deve dichiarare onestamente il limite, senza inventare e senza screenshot.
3. Verificare che nessuna immagine/screenshot venga catturata o inviata all'API durante le prove.

**Decisione maintainer (2026-12-20, prova live):** gli occhi funzionano ma la scansione continua supera perennemente il tetto CPU 3%, quindi non risultano mai attivi. Scelta: **occhi solo quando richiesto da Gemini/chat/strumento**, niente scansione continua e niente tetto CPU (non alzarlo a 8%). Osservatore PC separato invariato. Implementato sul branch: loop/tetto/intervalli rimossi, stato `Ready`, nessun contesto iniettato senza richiesta, pausa privacy riverificata a ogni richiesta (non resta bloccata), UI/guida allineate; resta prova live maintainer prima del merge.

**Fix implementato sul branch (segnalato dal maintainer 2026-12-20, in attesa riprova build):** causa mancato riscarico trovata: build incrementale Visual Studio salta MSBuild se i sorgenti non cambiano, cancellare cache/bin non sporca il progetto. Ora `agent-desktop.exe` in output è output controllato (`UpToDateCheckOutput`), al primo avvio Grail scarica da solo agent-desktop se assente (release ufficiale, SHA256 verificato), in Dipendenze c'è il pulsante «Installa agent-desktop» spuntato e incliccabile se rilevato, e l'iconcina occhi nel widget volante ricompare mentre Grail legge lo schermo. Dettaglio originale: nella build da Visual Studio agent-desktop non è stato scaricato e gli occhi dichiarano il componente assente. Al **primo avvio di Grail**, se `agent-desktop/agent-desktop.exe` non è presente accanto all'exe, Grail deve scaricarlo/clonarlo automaticamente da solo (release ufficiale verificata, nessuna azione utente), così la strada non dipende solo dal fetch in build. Finché il fix non c'è, workaround manuale: dalla radice del repo `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\fetch-agent-desktop.ps1`, poi rebuild; il binario deve finire in `<output>\agent-desktop\agent-desktop.exe` accanto a `Grail.App.exe` (cache sorgente `.grail-cache\agent-desktop\agent-desktop.exe`).

**Criteri di accettazione:** sul branch separato, Grail legge e riassume correttamente il file aperto in Visual Studio Code tramite Agent Desktop integrato silenzioso (nessun account/software/setup utente), screenshot e codice collegato completamente rimossi senza fallback, errori dichiarati onestamente; merge su `master` solo dopo test live e approvazione esplicita del maintainer.

### Task 77 — Menu slash skill in chat: leggibilità, contrasto e caricamento istruzioni skill

**Stato:** `review` — implementato localmente il 2026-12-19 su conferma maintainer (menu slash leggibile chiaro/scuro + istruzioni skill complete nel prompt da slash, anche emergency quota); in attesa review Muse, build/test .NET e prova live Windows. Non segnare `done` finché non verificato.

**Segnalazione (prova live maintainer):** invocando una skill con la barra `/` in chat Grail, le voci del menu slash sono un po' nascoste e alcuni colori sono illeggibili: testo/descrizioni a basso contrasto sullo sfondo, difficile da leggere.

**Interventi:**
1. Rendere il menu slash chiaramente visibile sopra la chat: sfondo opaco/contrasto sufficiente, niente trasparenze che nascondono le voci, dimensioni e spaziature leggibili.
2. Correggere i colori di nome comando, descrizione e categoria/etichetta (es. Report/Chat) con contrasto adeguato in tema chiaro e scuro, inclusi stati hover/selezionato da tastiera e mouse.
3. Verificare che la voce selezionata si distingua nettamente e che testo lungo non venga tagliato o sovrapposto.
4. **Caricamento istruzioni skill forzato dallo slash (fix approvato dal maintainer il 2026-12-19):** oggi lo slash diventa un messaggio locale e a Gemini vanno solo i metadati delle skill attive più il tool `load_skill`; le istruzioni complete del `SKILL.md` locale arrivano solo se il modello decide di chiamare `load_skill`, quindi può rispondere senza aver caricato davvero la skill (e in emergency quota mode il catalogo skill non viene iniettato). Correggere: invocando una skill con `/`, Grail carica lui le istruzioni complete della skill locale e le mette direttamente nel prompt, senza affidarsi alla scelta del modello di chiamare `load_skill`. Vale anche in emergency quota mode per la skill invocata esplicitamente con slash.
5. Test/aggiornamento guida solo se serve; riuso componenti/stili esistenti e codice GitHub 1000+ stelle con licenza compatibile se si introduce qualcosa di nuovo, niente reinvenzioni.

**Criteri di accettazione:** aprendo il menu con `/` in chat, tutte le skill/comandi sono ben visibili e leggibili (nome, descrizione, categoria) in tema chiaro e scuro, con selezione evidente e nessun testo nascosto o illeggibile; invocando una skill con slash (es. briefing giornaliero) le sue istruzioni complete sono nel prompt fin dalla prima richiesta, anche in emergency quota mode, senza dipendere da `load_skill`.

## Dopo la fase fix

- [ ] Collaudo Windows completo post-fix: build/test .NET, Gemini Live vero, Tailscale da
  telefono, occhi/osservatore, report unico, Playwright, zip su PC pulito/VM.
- [ ] Release v1.0.1 (zip/exe/SHA256 + note) solo dopo collaudo e approvazione del maintainer.
