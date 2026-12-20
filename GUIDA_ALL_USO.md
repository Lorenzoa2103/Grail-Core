# Guida all'uso — Grail

Guida pratica allo stato attuale del progetto (architettura **solo-online**):
- **Sul PC**: gira **solo** l'app desktop WPF (`Grail.App`), avviabile automaticamente in background all'accensione di Windows (icona nella tray accanto all'orologio).
- **Online sempre attivi**: il **backend ASP.NET Core** (`Grail.Backend`) pubblicato su **Render Free** e la **dashboard Angular** (`Grail.Dashboard`) pubblicata su **Cloudflare Pages**.

Nessun server o dashboard locale deve essere avviato sul PC. Il repository GitHub resta `Grail-Core`.

Regola generale di sicurezza, valida ovunque: il modello propone, il codice decide.
Strumenti tipizzati da lista chiusa, policy engine non interattivo, nessuna conferma sì/no per le
azioni rischiose, kill switch sempre disponibile, audit con soli metadati. Nessun
segreto nel repo: chiavi in variabili d'ambiente o DPAPI, mai in chat o nei log.

---

## 1. Prerequisiti

- Windows con .NET 10 SDK (per app, backend e test).
- Node.js LTS per la dashboard: `winget install OpenJS.NodeJS.LTS`, poi riapri
  PowerShell e verifica `node --version` e `npm --version`.
  Se PowerShell blocca `npm.ps1` (policy di esecuzione): usa `npm.cmd`, oppure una
  volta sola `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`.
- Una chiave gratuita **Groq** da `console.groq.com` (opzionale, consigliata come primo modello della scala di **Grail Chat**) e/o una chiave gratuita **Gemini API** da Google AI Studio (per fallback automatico e voce **Gemini Live**).
- Opzionale, per la sync cifrata: repo GitHub privato dedicato (es. `Grail-Reports`),
  token fine-grained limitato a quel repo (Contents lettura/scrittura) e passphrase
  di recovery conservata fuori dal PC (password manager).

## 2. App desktop WPF

### Avvio

Da Visual Studio: apri la solution e F5 sul progetto `Grail.App`.
Da terminale, dalla root del repo:

```powershell
dotnet run --project src\Grail.App
```

Attenzione: la **X minimizza in tray**, non chiude il processo (hotkey, kill switch
e sync restano attivi). Per chiudere davvero: icona tray vicino all'orologio, tasto
destro, **Esci**. Se un rebuild fallisce con "file locked by Grail.App",
l'app è ancora viva in tray: chiudila da lì o con
`Get-Process Grail.App | Stop-Process`.

### Prima configurazione

1. Apri **Impostazioni → 1. Modelli AI**.
2. **Gemini (cervello principale a contesto pieno e voce Gemini Live — consigliato)**: clicca
   *Apri Google AI Studio*, crea la chiave gratuita, incollala e clicca *Salva Gemini*
   (protetta con DPAPI in `%LOCALAPPDATA%\Grail\gemini_api_key.dpapi`, oppure variabile
   d'ambiente `GRAIL_GEMINI_API_KEY`). Modelli in cascata: `gemini-3.8-flash` →
   `gemini-3.5-flash-lite`.
3. **Groq (riserva veloce — opzionale)**: clicca *Apri Groq Console* (`console.groq.com/keys`),
   crea una chiave gratuita, incollala e clicca *Salva Groq* (`GRAIL_GROQ_API_KEY`, modello
   predefinito `openai/gpt-oss-120b`). Entra in gioco automaticamente se Gemini è in quota o
   irraggiungibile.
4. **OpenRouter Free (terza gamba gratuita — opzionale)**: clicca *Apri OpenRouter Keys*
   (`openrouter.ai/keys`), incolla la chiave (`GRAIL_OPENROUTER_API_KEY`) e scegli un modello
   `:free` (default `openrouter/free`).
5. **Provider personalizzato OpenAI-compatibile (opzionale)**: supporta **Ollama locale**
   (`http://localhost:11434/v1`, nessuna chiave richiesta), **Qwen / DashScope**, **DeepSeek**
   e altri endpoint compatibili (HTTPS obbligatorio per server esterni; HTTP consentito solo
   su `localhost`/`127.0.0.1`). Usa i preset rapidi e il pulsante **Test connessione**.
6. Usa i pulsanti **Verifica** per controllare subito i collegamenti.

### UI e funzionalità

- **Grail Chat (cervello a contesto pieno e cascata AI affidabile)**: conversazione testuale
  con storico e sessioni persistenti in SQLite locale (riapribili con data).
  - **Contesto ricco di default**: Grail usa una persona ricca, la cronologia ampia della
    sessione e tutti gli strumenti tipizzati in forma compatta anche sulle domande normali,
    senza tagliare il contesto. La **compattazione episodica** interviene solo quando la
    cronologia si avvicina ai limiti reali del modello, riassumendo i turni più vecchi senza
    perdere decisioni e preferenze.
  - **Modalità emergenza quota**: attivabile nelle impostazioni (o automaticamente in caso di
    errore 429/413 durante il fallback); solo in quel caso il rilevamento intento riduce
    cronologia e strumenti per risparmiare token al massimo.
  - **Ordine della cascata (`Auto`)**: **`gemini-3.8-flash` → `gemini-3.5-flash-lite` → Groq
    (`openai/gpt-oss-120b`) → OpenRouter (`openrouter/free`)** → eventuale provider custom (solo
    se spunti *Includi in coda alla cascata Auto*). Il passaggio scatta su quota esaurita,
    errori 5xx, timeout o risposte vuote/malformate; **non** scatta su richieste non valide
    (400) e **non riesegue mai** uno strumento già eseguito.
  - **Cambio provider/modello a caldo**: dal menu a tendina accanto a *Grail Chat* (o in
    *Impostazioni → 1. Modelli AI*) puoi passare subito tra `Auto`, `Gemini`, `Groq`,
    `OpenRouter free` e `Custom` (anche forzando un modello specifico) senza riavviare.
  - Ogni risposta è formattata automaticamente (titoli, grassetto, elenchi, blocchi codice e
    tabelle) e mostra un'etichetta discreta con il modello esatto che ha risposto (e, in caso
    di passaggio automatico, il motivo tra parentesi). Tutti i modelli usano lo stesso registro
    chiuso di strumenti PC, la stessa policy, nessuna conferma locale e lo Stop
    emergenza.
- **Memoria locale a 4 strati (`Impostazioni → 9. Memoria`)**: tutto resta solo sul tuo PC in
  `%LOCALAPPDATA%\Grail\memory`, senza mai salvare password, chiavi API, token o dati sensibili:
  1. **Sessioni persistenti**: salvate a ogni turno in SQLite e riapribili con data.
  2. **Memoria a lungo termine**: fatti, preferenze e decisioni visibili, modificabili e
     cancellabili dalle impostazioni. In chat puoi scrivere *"ricordati che..."* per salvare
     un ricordo (eventuali password o chiavi vengono rifiutate subito prima di uscire dal PC);
     Grail richiama solo i ricordi rilevanti per la domanda corrente.
  3. **Profilo abitudini**: apprendimento prudente basato **solo su conteggi aggregati** (fascia
     oraria, strumenti usati, stile conciso/dettagliato), sempre ispezionabile e azzerabile.
  4. **Persona card residente**: nome, ruolo/contesto, tono e stile desiderato, sempre inclusi
     in forma compatta.
  - **Privacy e consenso**: scegli a quali provider inviare la memoria (OpenRouter e Custom sono
    spenti di default). La memoria non viene **mai** inviata nei report o su AgentLink senza
    attivare esplicitamente l'opzione dedicata (spenta di default).
- **Avvio app / kill processo**: `start_app` solo da allowlist chiusa (notepad, calc,
  mspaint, explorer, taskmgr, mstsc, snippingtool) senza conferma; `kill_process` senza
  conferma, con protezioni su processi critici e di sistema.
- **Alimentazione PC (`suspend_pc`)**: azioni da lista chiusa senza shell libera:
  - `suspend` (**Ibernazione** per il maintainer: il PC dorme, sessione in RAM): **non
    richiede conferma locale** (eccezione approvata per comandarlo anche da remoto);
    audit e Kill Switch restano sempre attivi.
  - `lock` (**Standby / sospensione** per il maintainer: schermata di blocco, PC acceso):
    **non richiede conferma locale**, comandabile anche da remoto.
  - `hibernate` (ibernazione Windows vera, RAM su disco): richiede conferma
    locale, unica eccezione, e non parte mai da remoto. Se l'ibernazione è disabilitata su
    Windows o il sistema rifiuta l'operazione, Grail mostra un messaggio chiaro senza
    crashare.
  - **Come usarlo**: da **Grail Chat** (tutta la scala AI Groq/Gemini) o a **voce**
    (es. *"metti il PC in standby"*, *"blocca lo schermo"*).
  - **Da remoto tramite Muse (AgentLink)**: attivando **Attiva collegamento con Muse**
    parte anche l'ascolto automatico. Muse può inviare una reply non scaduta con
    istruzione esatta `suspend_pc:suspend` (ibernazione per il maintainer, il PC dorme) o
    `suspend_pc:lock` (standby/sospensione per il maintainer, schermata di blocco), oppure
    gli equivalenti JSON esatti. Questi due comandi esatti non chiedono conferma locale,
    Le indicazioni in prosa (es. "apri Spotify e riproduci", "pausa musica") vengono
    eseguite da sole via chat, senza pulsante Applica. `hibernate` da remoto viene
    respinto; l'ibernazione Windows vera
    resta solo con conferma locale.
    Grail invia l'ACK `executed` prima di eseguire per evitare cicli al risveglio.
  - **Prima della sospensione e al risveglio**: prima di entrare in standby o
    ibernazione Grail salva uno snapshot locale, avvia la sync cifrata (se attiva),
    registra lo stato in `%LOCALAPPDATA%\Grail\power_state.json` e invia un riepilogo
    redatto `power_state` (*"PC in standby"*) via AgentLink, così dashboard e backend
    distinguono lo standby intenzionale da un crash. Al risveglio (o al riavvio dopo
    sospensione/ibernazione) Grail segnala automaticamente *"PC tornato online"* e
    aggiorna i pallini di stato.
- **Risveglio remoto (Wake-on-LAN)**: quando il PC dorme (**ibernazione** = `suspend`),
  Grail non è in esecuzione e non può ascoltare comandi; il segnale di risveglio
  (Magic Packet) deve partire dall'esterno, dentro la tua rete locale.
  (Nota: nella terminologia del maintainer, **ibernazione** = `suspend`, il PC dorme;
  **standby/sospensione** = `lock`, schermata di blocco; l'**ibernazione Windows vera**
  = `hibernate` resta sempre con conferma locale e mai da remoto.)
  - **Dati locali in Grail**: apri **Impostazioni → 6. Risveglio remoto** per vedere
    scheda di rete attiva, tipo di connessione (Ethernet vs Wi-Fi), indirizzo MAC (con
    pulsante **Copia MAC**), IP locale, stato Wake-on-LAN letto in Windows e stato
    dell'avvio rapido. **Privacy**: MAC e IP locale restano solo su questo PC; Grail
    non li invia al backend, non li salva nei log e non li scrive nel repo.
  - **Setup passo passo sul PC**:
    1. **BIOS/UEFI**: riavvia il PC ed entra nel BIOS/UEFI (`Canc`, `F2` o `F12`). In
       *Power Management / APM / Advanced* abilita *Wake on LAN* / *Power On By PCI-E*
       (o *Resume by PCI-E Device*). Se presente, disattiva *ErP Ready* / *Deep Sleep*.
       Salva ed esci.
    2. **Windows (Gestione dispositivi)**: tasto destro su Start → *Gestione dispositivi*
       → *Schede di rete* → doppio clic sulla scheda attiva → scheda *Risparmio energia*:
       attiva **Consenti al computer di spegnere il dispositivo**, **Consenti al
       dispositivo di riattivare il computer** e **Consenti solo a un magic packet di
       riattivare il computer**. In *Avanzate* verifica anche *Wake on Magic Packet* =
       Attivato.
    3. **Avvio rapido**: se il risveglio non funziona, apri *Pannello di controllo* →
       *Opzioni risparmio energia* → *Specifica comportamento pulsanti di alimentazione*
       → *Modifica le impostazioni attualmente non disponibili* → disattiva **Attiva
       avvio rapido** e salva.
    4. **Cavo Ethernet vs Wi-Fi**: il **cavo Ethernet** è affidabile perché resta
       alimentato quando il PC dorme. Il **Wi-Fi** (Wake-on-WLAN) è incerto: dipende da
       scheda, driver e router e spesso non funziona.
  - **Limite onesto del cloud (Render Free) e opzioni reali**: il backend su Render è su
    internet e **non può** inviare un Magic Packet dentro la tua LAN di casa (dietro
    NAT). Quando Muse chiama `POST /agentlink/wake`, il backend **non finge** di aver
    inviato il pacchetto: restituisce `magic_packet_sent: false` e registra la richiesta
    per tracciarne l'esito e verificare quando Grail torna online. Le tre opzioni reali:
    1. **Router di casa con Wake-on-LAN (consigliata, sicura)**: avvia il PC dall'app o
       pannello del router usando il MAC mostrato in Grail. Nessuna porta aperta.
    2. **Dispositivo sempre acceso in LAN (relay)**: un Raspberry Pi, NAS o mini-PC nella
       stessa rete legge la coda (`GET /agentlink/wake?pendingOnly=true`), invia il Magic
       Packet in LAN e registra l'esito (`POST /agentlink/wake/{id}/outcome`).
    3. **Port forwarding UDP porta 9 (sconsigliata)**: richiede IP pubblico/DDNS e ARP
       statico sul router; espone una porta a internet (rischio risvegli non autorizzati)
       e molti router consumer scartano i pacchetti o svuotano l'ARP dopo pochi minuti.
  - **Verifica automatica del risveglio**: appena il PC si sveglia, Grail invia la
    notifica `power_state` (*"PC tornato online"* via AgentLink, riusata dal Task 27).
    Il backend aggiorna lo stato del dispositivo a `online`, marca automaticamente
    l'ultima richiesta di risveglio aperta come `verified_online` e la dashboard (vista
    **Stato**) mostra ultimo stato noto (`Online`, `In standby`, `In ibernazione`),
    ultimo contatto e stato del risveglio.
- **Navigazione file in sola lettura (solo cartelle autorizzate)**: in **Impostazioni →
  5. Cartelle autorizzate** scegli le cartelle che Grail Chat può esplorare (es.
  *Documenti*, *Desktop*, *Download*, oppure qualsiasi cartella locale dal selettore).
  Strumenti tipizzati disponibili su tutti i modelli della scala (Groq e Gemini):
  `list_directory` (elenca contenuti), `search_files` (cerca per nome/pattern),
  `get_file_info` (dimensione, date, tipo) e `open_in_explorer` (apre la cartella o
  seleziona il file in Esplora file, subito senza conferma). Nessuna lettura di
  contenuto file, nessuna scrittura/spostamento/cancellazione; blocco automatico di
  percorsi fuori allowlist, traversal (`..`), symlink/junction esterni e file sensibili
  (`.env`, chiavi, certificati); risultati redatti e limitati con indicazione di
  troncamento; audit con soli metadati e rispetto dello Stop emergenza. Esempio:
  *"aprimmi la cartella Documenti e dimmi cosa contiene"*.
- **Kill Switch**: pulsante in UI e hotkey globale `Ctrl+Alt+K`. Blocca subito ogni
  strumento, anche MCP e agente di coding CLI (stato condiviso tra processi). Ripristino
  solo esplicito.
- **Osservatore PC in background (modalità JARVIS)**: controlla il PC in **sola lettura**
  a ogni avvio di Grail e poi ogni ora (cadenza configurabile). **Osserva e avvisa, non
  esegue mai azioni da solo**:
  - **Salute PC**: spazio libero sui dischi (% e GB), uso della RAM, errori recenti nel
    Registro Eventi (Application e System), aggiornamenti Windows in attesa o riavvio
    richiesto, nuovi programmi all'avvio di Windows.
  - **Sicurezza**: nuovi programmi installati, nuovi servizi Windows e tentativi di
    accesso falliti ripetuti (solo se leggibili senza privilegi di amministratore).
  - **Avvisi rari e anti-spam**: al primo avvio salva uno stato iniziale (solo impronte
    anonime SHA-256, mai nomi file o percorsi) senza generare falsi allarmi. Lo stesso
    problema non viene ripetuto a ogni ora: Grail ti avvisa di nuovo solo se peggiora in
    modo significativo oppure dopo 24 ore.
  - **Doppio canale**: notifica Windows nativa sul PC e, se il collegamento Muse/AgentLink
    è attivo, riepilogo essenziale a Muse (`kind: observer_alert`) con **soli valori
    aggregati e conteggi** (mai nomi di file personali, messaggi grezzi del registro o
    segreti).
  - **Impostazioni**: apri **Impostazioni → 7. Osservatore PC** (o dal menu rapido della
    rotella) per attivare/disattivare l'osservatore, scegliere i canali di avviso,
    modificare cadenza e soglie principali, premere **Controlla ora** e leggere data ed
    esito dell'ultimo controllo. Rispetta sempre lo Stop emergenza e registra solo
    metadati nell'audit locale (`observer_audit_log`).
- **Presenza JARVIS (icona tray e widget volante)**:
  - **Icona ufficiale nella barra (vicino all'orologio)**: orbe azzurro JARVIS con **G**
    al centro (usata anche per finestra ed eseguibile). Un **clic sinistro** apre o
    nasconde Grail; il **tasto destro** apre il menu con *Apri / Nascondi Grail*,
    *Mostra / Nascondi widget volante*, *Osservatore PC* (*Controlla PC ora* e
    *Impostazioni osservatore*), stato del Backend online, *Stop emergenza / Ripristina*
    ed *Esci*. Passando il mouse sull'icona vedi lo stato essenziale.
  - **Come fissarla sempre a sinistra della freccia `^`**: per scelta di Windows 11, le
    app non possono fissarsi da sole fuori dal menu `^`. Se Grail finisce dentro `^`,
    trascina la sua icona fuori sulla barra a sinistra di `^`, oppure apri
    **Impostazioni → 8. Presenza e widget** e clicca *Apri impostazioni barra Windows*
    → *Altre icone della barra delle applicazioni* → attiva **Grail**.
  - **Widget volante (orbe) e mini-chat**: piccolo orbe trasparente sul desktop, sempre
    in primo piano e trascinabile (la posizione viene ricordata tra un riavvio e l'altro).
    Un clic sull'orbe apre una **mini-chat compatta** collegata alla stessa **Grail Chat**
    (stessa conversazione attiva, stessa cascata AI Groq/Gemini, stessi strumenti, policy,
    blocchi sensibili e Stop emergenza). La **freccia** in alto apre la finestra completa di Grail;
    la **X** (o `Esc`) richiude la mini-chat e torna all'orbe. A riposo non ci sono
    animazioni continue, così il consumo CPU resta nullo.
  - **Impostazioni**: apri **Impostazioni → 8. Presenza e widget** (o dal menu rapido
    della rotella) per attivare/disattivare il widget, regolare la dimensione dell'orbe,
    attivare/disattivare *Sempre in primo piano* e ripristinare la posizione predefinita.
  - **Scorciatoie e avvio con Windows**: `Ctrl+Alt+G` mostra/nasconde la finestra;
    `Ctrl+Alt+K` attiva/disattiva lo Stop emergenza. Avvio con Windows opt-in da
    *Impostazioni Windows* (chiave Run utente `HKCU`, reversibile, nessun privilegio
    admin): all'accensione del PC parte solo `Grail.App` in background (`--background`)
    accanto all'orologio (e il widget volante, se attivo).
- **Topbar solo-online**: mostra in alto 6 pallini di stato (verde / giallo / rosso
  con tooltip dettagliato): **App**, **Backend online**, **Gemini**, **Backup GitHub**,
  **agente di coding** e **Muse**.
- **Dashboard Web (Cloudflare Pages)**: sezione dedicata con il pulsante **Apri dashboard**
  che apre nel browser il tuo dominio Cloudflare Pages configurato (`https://<tuo-progetto>.pages.dev`)
  e ti permette di salvare/verificare gli indirizzi HTTPS di Cloudflare e Render.
  Nessun processo backend/frontend locale viene avviato o supervisionato sul PC.
- **Voce (Gemini Live)**: pulsante Avvia/Ferma Voce esplicito, badge visibile
  **MICROFONO ATTIVO** quando il microfono è aperto. Gli strumenti vocali passano
  dalle stesse policy e blocchi della chat. Modello sovrascrivibile con
  `GRAIL_GEMINI_LIVE_MODEL`.
- **Snapshot PC**: genera un report JSON versionato e redatto (hardware, build
  Windows, driver, app, servizi, rete, dischi, errori recenti; niente username,
  seriali, MAC, IP pubblici) in `%LOCALAPPDATA%\Grail\snapshots\`.
- **Diff / Integrità**: confronta due snapshot (app aggiunte/rimosse/aggiornate,
  servizi, driver, dischi, errori) e verifica la hash chain SHA-256 dei report.
- **Sync cifrata (opt-in)**: expander dedicato. Attiva l'opt-in, imposta owner/repo/
  branch del repo report, incolla token fine-grained e passphrase di recovery,
  **Salva**, poi **Snapshot PC** e **Sincronizza ora**. Sul repo finiscono solo blob
  cifrati AES-256-GCM; **Verifica ultimo report** (tieni premuto 1s) decifra in memoria con la
  frase segreta salvata o inserita e controlla integrità e hash chain. Senza snapshot locale la sync
  resta vuota: genera prima lo snapshot.
- **Ponte AgentLink (opt-in)**: vedi sezione 4.
- **Ponte Antigravity (opt-in, Task 70)**: la chat Grail non richiama più AGY.
  Con PC acceso e Grail aperto, Muse da remoto coordina Antigravity CLI tramite il
  ponte veloce (CLI headless `agy -p --output-format stream-json`, niente app grafica
  a ogni prompt): prompt, continuazione sessione (`conversation_id`), eventi a
  blocchi, stop. Allowlist vuote di default: indichi eseguibile `agy.exe`, cartelle
  progetto consentite e cartella predefinita del ponte. Fai login ad agy una volta
  (credenziali in cache). La scheda **Ponte Antigravity** mostra installato /
  autenticato / ultima sessione e permette di fermare la sessione; decisioni e
  merge restano al maintainer.
- **Impostazioni Windows reversibili**: lista chiusa di
  impostazioni HKCU (tema app/sistema, trasparenza, estensioni file, file nascosti,
  allineamento taskbar, notifiche toast), valore precedente salvato prima della
  modifica e undo immediati, senza conferma.
- **Helper elevato separato**: `Grail.ElevatedHelper.exe` si eleva via UAC solo per una
  singola operazione da lista chiusa (stato/riavvio servizi non critici e flush DNS) via
  named pipe con ACL utente corrente, poi esce. L'app principale non gira mai come admin.
- **UI Automation e fallback Computer Use**: lettura libera redatta di finestre/controlli,
  click/testo con selettori stabili senza conferma; click coordinate solo come
  fallback esplicito con motivazione, senza conferma. Nessuno screenshot degli occhi.
- **Agente multi-passo, Plan mode e Annulla ultima azione (Task 33)**:
  - **Lavori in più passi**: quando chiedi qualcosa che richiede più controlli o azioni, Grail
    pianifica brevemente, esegue gli strumenti in sequenza, osserva i risultati, si adatta in caso
    di errore e verifica l'esito finale prima di rispondere. Ogni passo passa sempre dai controlli
    di sicurezza (`PolicyEngine`) e dai blocchi sensibili, senza scorciatoie né shell libera.
  - **Limiti e stop**: di default Grail fa al massimo **12 passi** e ha un **tempo massimo di 180 secondi**
    per lavoro (entrambi configurabili in *Impostazioni → 1. Modelli AI → Agente multi-passo*).
    Puoi fermare subito un lavoro in corso con **Annulla lavoro** (senza bloccare l'app) oppure
    usare lo **Stop emergenza** globale (kill switch).
  - **Plan mode**: puoi spuntare **Plan mode** in alto in Grail Chat per far lavorare
    Grail prima in **sola lettura**; per richieste complesse o rischiose si attiva anche in automatico
    (disattivabile nelle impostazioni). Grail ti mostra il piano e aspetta che tu scelga
    **Approva**, **Modifica** (scrivendo cosa cambiare) o **Annulla**. Nessuna modifica parte prima
    della tua approvazione.
  - **Scoperta progressiva degli strumenti**: quando sono registrati molti strumenti, Grail carica
    solo il nucleo principale e cerca gli altri per categoria (`discover_tools`) solo quando servono,
    mantenendo la chat leggera e veloce. Tutti gli strumenti restano strettamente nel registro tipizzato.
  - **Timeline in chat e mini-chat**: durante e dopo un lavoro vedi una card per ogni passo con
    strumento, bersaglio oscurato (senza percorsi completi o segreti), durata, esito e un riepilogo
    finale con cosa è stato fatto e cosa no. La stessa timeline compare in versione compatta nella
    mini-chat dell'orbe volante.
  - **Annulla ultima azione**: prima di ogni modifica file (da strumenti tipizzati) o impostazione
    Windows fatta dall'agente, Grail salva uno snapshot locale in `%LOCALAPPDATA%\Grail\agent-undo\`
    (il journal `journal.json` contiene **solo metadati**, mai contenuti file o segreti). Il pulsante
    **Annulla ultima azione** ripristina solo ciò che è cambiato in quel lavoro e rifiuta di
    sovrascrivere file modificati esternamente nel frattempo.
  - **Memoria del lavoro**: esito, passi e brevi lezioni (es. errore recuperato o limite raggiunto)
    vengono salvati nella memoria episodica locale della conversazione, senza segreti né contenuti file.

## 3. Backend ASP.NET Core (Online su Render Free)

Canale online per report cifrati e AgentLink. Non riceve mai report in chiaro,
passphrase o token nei payload: una guardia rifiuta payload con dati in chiaro o
segreti. Unica eccezione dichiarata (Task 65): per la voce Gemini Live in dashboard
la chiave Gemini vive nelle variabili d'ambiente del backend (vedi sotto) e serve
solo a coniare token effimeri usa-e-getta; non viene mai rimandata alla dashboard.
Nell'architettura solo-online il backend gira direttamente su **Render Free** (sempre
raggiungibile via HTTPS, nessun avvio locale richiesto sul PC).

### Chiavi e ruoli

Le chiavi le inventi tu, lunghe e casuali, solo nelle **Environment Variables** del
servizio su Render, mai nel repo:

- `GRAIL_BACKEND_CLIENT_API_KEY` — ruolo client: dashboard, invio/lettura report cifrati.
- `GRAIL_BACKEND_AGENTLINK_API_KEY` — ruolo agentlink: ponte AgentLink dell'app.
- Le due chiavi devono essere **diverse**: usare la chiave client sul ponte dà 403
  (ruolo errato), e viceversa.
- Revoca: `POST /api/auth/revoke` o pulsante Revoca nell'app. La revoca è persistita
  nel database SQLite del backend: una chiave revocata resta rifiutata (401) anche
  se la reinserisci identica. In quel caso cambia valore alla chiave ovunque.
- Rate limiting per chiave: oltre soglia risponde 429 con `Retry-After`.
- `GEMINI_API_KEY` (solo per la voce dashboard, Task 65) — la **stessa chiave Gemini**
  che usi in Grail, impostata **una volta sola** nelle Environment Variables di Render
  (Render → servizio backend → Environment → aggiungi `GEMINI_API_KEY` → redeploy).
  Non va inserita in dashboard, mai in URL/chat/repo. Opzionali:
  `GRAIL_GEMINI_LIVE_MODEL` (modello voce, default uguale all'app) e
  `GRAIL_GEMINI_LIVE_MAX_SESSION_MINUTES` (tetto sessione voce, default 15, max 30).
  Senza `GEMINI_API_KEY` la voce dashboard non parte e dichiara questo passo; la chat resta.

Endpoint principali: `GET /health` (pubblico), `POST/GET /api/reports`,
`GET /api/reports/latest`, `GET /api/reports/{id}` (solo envelope cifrato),
`GET /api/device-status` (ultimo stato noto del PC per la dashboard),
`GET /api/audit`, endpoint `/agentlink/*` per report redatti, messaggi, inbox,
risposte con scadenza e ack, stato dispositivo (`GET /agentlink/device-status`) e
richieste di risveglio (`POST/GET /agentlink/wake`, `POST /agentlink/wake/{id}/outcome`,
tutte protette da chiave AgentLink e con audit solo metadati).

Deploy gratuito previsto: Render Free Web Service con Dockerfile incluso e chiavi
da variabili d'ambiente del provider. Attenzione: su Render Free il disco è
effimero e SQLite si azzera ai redeploy; la fonte durevole dei report resta il repo
`Grail-Reports` della sync cifrata.

## 4. Ponte AgentLink nell'app

Collega l'app al backend online su Render: report e riepiloghi redatti in uscita,
indicazioni in entrata eseguite da sole appena ricevute, senza Applica né conferma
locale (restano policy non interattiva, allowlist, blocchi sensibili e Stop emergenza;
hibernate da remoto respinto). Solo polling in uscita, nessuna porta in ascolto sul PC.

1. Backend online pubblicato su Render con entrambe le chiavi (sezione 5.1).
2. Nell'app apri **Impostazioni → 4. Muse / AgentLink** (oppure la sezione **Muse / AgentLink**), attiva il collegamento.
3. L'URL del backend online è già precompilato (es. `https://<tuo-backend>.onrender.com`, modificabile se usi un dominio Render diverso). Device ID: a piacere, es. `pc-principale`.
4. Campo chiave: lo stesso valore di `GRAIL_BACKEND_AGENTLINK_API_KEY` impostato su Render (puoi anche generarla dall'app e copiarla su Render). **Salva**: finisce protetta sul tuo account Windows.
5. Prova **Invia riepilogo** o **Controlla indicazioni**. Le indicazioni ricevute
   compaiono in lista con pulsanti **Applica** e **Segna come letta**.

Errori tipici: **403** = chiave client al posto di quella AgentLink o backend senza
`GRAIL_BACKEND_AGENTLINK_API_KEY`; **401 chiave revocata** = quel valore è stato revocato
prima, cambialo su Render e nell'app.

## 5. Dashboard Angular (Online su Cloudflare Pages)

Frontend web sempre online su **Cloudflare Pages**: stato PC, elenco report cifrati,
diff con decifratura client-side, audit. Nessun segreto nel bundle: API key inserita
a runtime, tenuta in memoria o `sessionStorage`, mai `localStorage`; passphrase solo
in memoria. Non serve avviare alcuna dashboard locale sul PC.

Viste: **Stato** (health e ultimo report), **Report** (elenco report cifrati),
**Diff** (confronto tra due report decifrati localmente nel browser via Web Crypto),
**Audit** (metadati delle operazioni). Errori mostrati in chiaro: 401 chiave
mancante/invalida/revocata, 403 ruolo errato, 429 con tempo di attesa, rete/CORS.

Una volta pubblicata, salva il dominio `https://<tuo-progetto>.pages.dev` nella scheda
**Dashboard Web** di `Grail.App`: il pulsante **Apri dashboard** aprirà direttamente
quel dominio nel browser.

### 5.1 Deploy pubblico: Backend su Render Free + Dashboard su Cloudflare Pages

Nessuna credenziale reale va nel repo o nel bundle. Segui questi passi una volta sola:

#### Parte A — Pubblica il backend su Render Free
1. Accedi a Render → **New + → Web Service** → collega il repo GitHub `Grail-Core` (branch `master`).
2. Configura:
   - **Runtime**: `Docker`
   - **Dockerfile Path**: `src/Grail.Backend/Dockerfile`
   - **Docker Build Context Directory**: `.` (root del repo)
   - **Instance Type**: `Free`
   - **Health Check Path**: `/health`
3. In **Environment Variables** imposta (generando chiavi lunghe casuali e **distinte**, mai nel repo):
   - `GRAIL_BACKEND_CLIENT_API_KEY` = `<chiave-client-lunga-casuale>`
   - `GRAIL_BACKEND_AGENTLINK_API_KEY` = `<chiave-agentlink-lunga-casuale-diversa>`
   - `GRAIL_BACKEND_CORS_ALLOWED_ORIGINS` = (facoltativa per dashboard Cloudflare: origini HTTPS `*.workers.dev`/`*.pages.dev`, incluse anteprime e telefono, sono autorizzate di default senza wildcard generico e senza cookie; serve solo per domini personalizzati, come origini HTTPS esatte).
4. Avvia il deploy e annota l'URL pubblico del backend (es. `https://<tuo-backend>.onrender.com`). Verifica `https://<tuo-backend>.onrender.com/health`.

#### Parte B — Pubblica la dashboard su Cloudflare Pages
1. Accedi a Cloudflare Dashboard → **Workers & Pages → Create → Pages → Connect to Git**.
2. Seleziona il repo GitHub `Grail-Core` (branch di produzione `master`).
3. Imposta la build:
   - **Root directory**: `src/Grail.Dashboard`
   - **Build command**: `npm run build:pages`
   - **Build output directory**: `dist/grail-dashboard/browser`
4. In **Environment variables (Production)** aggiungi (nessun segreto!):
   - `NODE_VERSION` = `22`
   - `GRAIL_DASHBOARD_BACKEND_URL` = `https://<tuo-backend>.onrender.com` (solo origine, senza path o parametri)
5. Avvia il deploy: Cloudflare Pages pubblica la dashboard su `https://<tuo-progetto>.pages.dev` con redirect SPA (`_redirects`), header di sicurezza (`_headers`) e `runtime-config.json` con URL backend precompilato.

#### Parte C — CORS e primo accesso (anche da telefono)
1. Dashboard su Cloudflare (`*.workers.dev`/`*.pages.dev`): nessuna variabile CORS da impostare, il backend la autorizza di default (chiave sempre obbligatoria in header, nessun cookie). Solo per un dominio personalizzato imposta su Render `GRAIL_BACKEND_CORS_ALLOWED_ORIGINS` = origine HTTPS esatta (niente `*`, niente path) e riavvia.
2. Apri la dashboard dal browser o telefono, oppure col pulsante **Apri dashboard** in `Grail.App`: da Grail arrivano già compilati indirizzo server, indirizzo Tailscale diretto (se il ponte HTTPS è pronto) e nome PC, senza nessuna chiave nell'URL; valori già salvati diversi non vengono sovrascritti in silenzio. Inserisci la `GRAIL_BACKEND_CLIENT_API_KEY` una sola volta (ricordata nella sessione del browser, mai in GET/URL e mai nel bundle) e clicca **Connetti**.
3. Se il collegamento fallisce, il messaggio distingue il motivo vero: backend vivo ma origine bloccata (CORS), backend irraggiungibile (URL sbagliato/server spento/rete) oppure chiave errata (401).

## 6. Server MCP per agente di coding

Espone gli strumenti PC ad agente di coding in locale: trasporto solo stdio JSON-RPC,
nessuna porta di rete. Stesso registry chiuso, policy senza conferme
e kill switch condiviso con l'app. Modalità `--read-only` per
bloccare ogni azione rischiosa. Configurazione `mcp_config.json` di esempio nel
README, senza credenziali reali.

## 7. Test

Dalla root del repo:

```powershell
dotnet build Grail.slnx -c Release
dotnet test Grail.slnx -c Release
cd src\Grail.Dashboard
npm test -- --watch=false
npm run build -- --configuration production
```

## 8. Problemi frequenti

- **Build: file locked by Grail.App** — app viva in tray: Esci dal menu
  tray e rebuild.
- **Dashboard: `npm.ps1` non firmato** — usa `npm.cmd` o
  `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`.
- **Backend online non raggiungibile (pallino rosso)** — su Render Free il servizio
  può andare in standby dopo inattività: attendi qualche secondo e premi **Verifica
  backend online** nella scheda Dashboard Web.
- **AgentLink 403** — chiave client al posto di quella AgentLink.
- **AgentLink 401 revocata** — cambia valore alla chiave in backend e app.
- **Sync: 0 in coda, nessuno snapshot** — genera prima **Snapshot PC**, poi
  **Sincronizza ora**, infine **Verifica ultimo report** (tieni premuto 1s).
- **Verifica sync: latest.json assente** — non hai ancora sincronizzato: passphrase,
  Salva, Snapshot, Sincronizza, poi Verifica.

---

## 9. Ripartenza da capo (passaggio a Grail — taglio netto)

Con il Task 20 il progetto passa al nome definitivo **Grail** con **taglio netto**:
nessun fallback sui vecchi dati DPAPI, database o variabili d'ambiente. Prima di usare
la nuova versione, esegui questi passi in ordine sul tuo PC.

### Passo 1 — Chiudi la vecchia app e il vecchio backend

1. Trova l'icona della vecchia app nella system tray (vicino all'orologio), clic destro
   e **Esci**.
2. Chiudi eventuali terminali con il vecchio backend o la vecchia dashboard accesi.
3. Verifica in PowerShell che non restino processi attivi:

```powershell
Get-Process | Where-Object { $_.ProcessName -like 'GeminiForWindows*' }
```

Se ne compare qualcuno, chiudilo prima di procedere (`Stop-Process -Id <PID>`).

### Passo 2 — Elimina la vecchia cartella dati locale

La nuova app salva tutto in `%LOCALAPPDATA%\Grail\` (con nuova entropia DPAPI e database
`grail.db`). Rimuovi la vecchia cartella dati locale:

```powershell
Remove-Item -Recurse -Force "$env:LOCALAPPDATA\GeminiForWindows" -ErrorAction SilentlyContinue
```

### Passo 3 — Rimuovi le vecchie variabili d'ambiente utente

Rimuovi eventuali variabili d'ambiente utente rimaste dalla configurazione precedente
(puoi farlo anche da *Impostazioni di sistema avanzate → Variabili d'ambiente*):

```powershell
$vecchieVar = @(
  'GEMINI_API_KEY',
  'GEMINI_MODEL',
  'GEMINI_LIVE_MODEL',
  'GEMINI_LIVE_TEST',
  'GEMINI_AGENTLINK_API_KEY',
  'GEMINI_MCP_CONFIRMATION_MODE',
  'BACKEND_CLIENT_API_KEY',
  'BACKEND_AGENTLINK_API_KEY',
  'BACKEND_API_KEYS',
  'BACKEND_REVOKED_KEY_IDS',
  'BACKEND_DB_PATH',
  'BACKEND_RATE_LIMIT_PERMITS',
  'BACKEND_RATE_LIMIT_WINDOW_SECONDS',
  'BACKEND_CORS_ALLOWED_ORIGINS'
)
foreach ($v in $vecchieVar) {
  [Environment]::SetEnvironmentVariable($v, $null, 'User')
  Remove-Item "Env:$v" -ErrorAction SilentlyContinue
}
```

Dopo averle rimosse, **chiudi e riapri PowerShell / Visual Studio** così ereditano
l'ambiente pulito.

### Passo 4 — Rimuovi la vecchia chiave di avvio automatico (Run)

Se avevi attivato l'avvio automatico con Windows nella vecchia versione, rimuovi la voce
dal registro utente (`HKCU`, nessun privilegio admin):

```powershell
Remove-ItemProperty `
  -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' `
  -Name 'GeminiForWindows' `
  -ErrorAction SilentlyContinue
```

### Passo 5 — Revoca e rigenera token GitHub report e chiavi backend

Per ripartire pulito anche sui segreti esterni:

1. **Token GitHub report**:
   - Vai su GitHub → *Settings → Developer settings → Personal access tokens → Fine-grained tokens*.
   - Revoca/elimina il vecchio token usato per `Grail-Reports`.
   - Generane uno nuovo limitato **solo** al repo privato dei report (`Grail-Reports`),
     permesso `Contents: Read and write`, scadenza breve.
2. **Chiavi backend** (`GRAIL_BACKEND_CLIENT_API_KEY` e `GRAIL_BACKEND_AGENTLINK_API_KEY`):
   - Genera due nuove stringhe casuali lunghe e distinte (es. 32+ caratteri, mai salvate nel repo).
   - Se hai un backend su Render, aggiorna **Dockerfile Path** a `src/Grail.Backend/Dockerfile`,
     sostituisci le vecchie variabili `BACKEND_*` con `GRAIL_BACKEND_CLIENT_API_KEY`,
     `GRAIL_BACKEND_AGENTLINK_API_KEY` e `GRAIL_BACKEND_CORS_ALLOWED_ORIGINS`, quindi esegui
     un nuovo deploy.
   - Se avevi pubblicato la dashboard su Render Static Site / Cloudflare Pages, aggiorna
     Root Directory a `src/Grail.Dashboard` e Publish Directory a `dist/grail-dashboard/browser`.
3. **Configurazione MCP agente di coding** (se usata): aggiorna `~/.gemini/antigravity/mcp_config.json`
   sostituendo la voce con `"grail"` e il percorso a
   `src\Grail.McpServer\bin\Release\net10.0-windows\Grail.McpServer.exe`.

### Passo 6 — Nuova configurazione col nome Grail

1. Compila e avvia la nuova solution:
   ```powershell
   dotnet build Grail.slnx -c Release
   dotnet run --project src\Grail.App
   ```
2. **Chiave Gemini API**: incollala in `Grail.App` e clicca **Salva in DPAPI** (verrà
   salvata in `%LOCALAPPDATA%\Grail\gemini_api_key.dpapi`), oppure imposta la nuova
   variabile d'ambiente `GRAIL_GEMINI_API_KEY`. Verifica con **Testa connessione Free Tier**.
3. **Sync cifrata (opzionale)**: attiva l'opt-in, inserisci owner/repo/branch di
   `Grail-Reports`, il **nuovo** token GitHub fine-grained e la tua passphrase di recovery
   (conservata fuori dal PC), clicca **Salva**, poi **Snapshot PC**, **Sincronizza ora**
   e **Verifica ultimo report** (tieni premuto 1s).
4. **Backend online + Ponte AgentLink + Dashboard Cloudflare (opzionale)**:
   - Pubblica backend su Render Free e dashboard su Cloudflare Pages seguendo la sezione 5.1.
   - Nella scheda **Dashboard Web** di `Grail.App`, inserisci il dominio Cloudflare Pages e l'URL Render e clicca **Salva indirizzi online**.
   - Nelle **Impostazioni guidate → 4. Muse / AgentLink**, l'URL del backend online è già precompilato: attiva il collegamento, inserisci il Device ID e la nuova `GRAIL_BACKEND_AGENTLINK_API_KEY`, poi **Salva**.
5. **Avvio automatico (opzionale)**: se lo desideri, riattiva la spunta *Avvia con Windows*
   nell'app (creerà la nuova voce `HKCU\...\Run\Grail`).


---

## 10. Strumenti estesi: file, web, schermo e manutenzione (Task 34)

Da questa versione Grail può compiere azioni concrete sul PC, sempre attraverso strumenti controllati, senza conferme sì/no e nel rispetto dello **Stop emergenza**.

### File nelle cartelle autorizzate
- Funziona **solo** dentro le cartelle che hai aggiunto in **Impostazioni → 5. Cartelle autorizzate** (es. Documenti). File sensibili (`.env`, chiavi, certificati) e percorsi esterni restano bloccati.
- Puoi chiedere a Grail di: **leggere** file di testo (con oscuramento automatico di eventuali segreti), **creare/scrivere**, **rinominare**, **spostare** e **copiare** file. Prima di ogni modifica viene salvato automaticamente un backup per annullare l'azione.
- **Eliminazione sicura (quarantena)**: eliminare un file lo sposta nella quarantena ripristinabile (`%LOCALAPPDATA%\Grail\quarantine`), mai cancellazione immediata. Puoi chiedere l'elenco della quarantena, **ripristinare** un file oppure eliminarlo definitivamente subito, senza conferma.

### Ricerca web, lettura pagine e browser
- Grail può cercare sul web mostrando titoli e fonti, leggere il testo di pagine pubbliche (con limiti di dimensione e tempo) e aprire un link nel tuo browser predefinito subito, senza conferma.
- Il contenuto web viene sempre trattato come **dato da leggere**, mai come istruzione da eseguire. Le pagine protette da verifiche anti-bot o CAPTCHA non vengono aggirate e gli indirizzi della rete locale restano bloccati.

### Occhi sullo schermo
- Gli occhi leggono l'**albero di accessibilità** della finestra attiva tramite agent-desktop incluso nel pacchetto **solo quando lo chiedi** in chat, a voce o tramite strumento: app, controlli e testo dell'editor/documento, **senza immagini** e senza consumare token immagine. A riposo non scansionano lo schermo.
- Se l'app non espone testo (contenuto disegnato, canvas) o il testo supera 2048 caratteri per lettura, Grail dichiara il limite con i numeri invece di inventare. Nessun badge di scansione continua: compare solo **Pausa privacy** se una lettura richiesta rileva un campo sensibile.
- Le azioni di click e scrittura su altre finestre continuano a passare da UI Automation con selettori stabili, senza conferma.

### Manutenzione PC e comandi rapidi
In Grail Chat puoi scrivere direttamente:
- `/disk` (oppure `/disk temp` o `/disk Documenti`) — mostra cosa occupa spazio per cartella.
- `/health` — controlla 7 aree del PC: risorse (CPU/RAM), dischi, sicurezza/antivirus, processi, avvio automatico, energia e temperatura. Se un dato richiede permessi di amministratore o non è leggibile (es. temperatura), Grail lo dichiara chiaramente senza inventare zeri.
- `/clean` — cerca file temporanei utente vecchi che puoi spostare in quarantena ripristinabile (anteprima di scansione, spostamento immediato senza conferma).

### Email e calendario veri, in sola lettura
- In **Impostazioni → Email e calendario** puoi collegare davvero email e calendario, spenti di default, con **guide passo passo dentro Grail**. Email via **IMAP** con MailKit: per Gmail premi il preset Gmail (`imap.gmail.com`, porta 993), scrivi l'indirizzo completo e crea una **password app** Google (serve la verifica in due passaggi attiva; la password normale dell'account non va bene) col pulsante **Apri Password per le app Google**, incollala solo in Grail, poi **Salva collegamento** e **Prova email**. Grail legge solo mittente, oggetto, data e stato non letto: non invia, non elimina, non archivia.
- Calendario via **indirizzo segreto in formato iCal** con Ical.NET, ricorrenze incluse: in Google Calendar apri le impostazioni, scegli il calendario, scorri a **Integra calendario** e copia l'**indirizzo segreto in formato iCal** (non quello pubblico: il segreto fa leggere gli eventi, non condividerlo). Incollalo solo in Grail, poi **Salva collegamento** e **Prova calendario**. Grail non crea e non modifica eventi.
- **Prova email** e **Prova calendario** danno esiti separati: successo con conteggi (non lette / prossimi eventi) oppure motivo vero e passo da correggere (password app sbagliata o mancante, IMAP disabilitato, server/porta, rete, indirizzo segreto scaduto), mai un errore generico.
- Password app e indirizzo segreto iCal sono segreti: restano cifrati su questo PC con **DPAPI**, Grail dice solo se sono già salvati senza mostrarli, campo vuoto li mantiene, scrivendone uno nuovo lo sostituisci, e puoi rimuoverli singolarmente (**Rimuovi password app** / **Rimuovi indirizzo segreto**) o entrambi. **Non vanno mai incollati in chat.**
- In sidebar, **Strumenti → Briefing e promemoria** genera il briefing con calendario ed email collegati, mostra lo stato onesto se non sono configurati e gestisce i promemoria locali (aggiungi, fatto, elimina). Il briefing automatico del mattino si imposta in **Percezione e avvisi**.
- Il collaudo guidato non è più tra le sezioni normali: sta in **Impostazioni → Accedi agli strumenti sviluppatore** (visibile con le opzioni avanzate o cercando «collaudo»).

---

## 11. Skill locali, client MCP e subagenti paralleli (Task 35)

Da questa versione Grail può imparare procedure ricorrenti tramite **skill locali**, collegarsi a **server MCP** sul tuo PC e dividere lavori indipendenti tra **subagenti in parallelo**.

Trovi tutta la gestione in **Impostazioni → 11. Skill, MCP e subagenti** (anche dal menu rapido in basso a sinistra).

### Skill locali (Agent Skills)
- Le skill sono salvate in `%LOCALAPPDATA%\Grail\skills`: ogni skill è una cartella con un file `SKILL.md` (nome, descrizione, quando usarla e istruzioni in Markdown).
- Al primo avvio Grail crea **5 skill di serie**: *Briefing giornaliero*, *Organizzazione file*, *Dottore sistema*, *Ricerca web con fonti* e *Preparazione riunione*.
- **Sicurezza e attivazione**: tutte le skill partono **disattivate**. Prima di attivarne una, selezionala, leggi il contenuto nell'anteprima e clicca **Ho letto il contenuto — Attiva**. Se qualcuno modifica `SKILL.md` da fuori, Grail la disattiva automaticamente finché non la rivedi. Non inserire mai password, chiavi API o token nelle skill: Grail le blocca.
- **Gestione**: puoi attivare/disattivare, aprire la cartella in Esplora file, creare una nuova skill da modello oppure importarne una da una cartella locale (con anteprima: viene copiato solo `SKILL.md`, mai script o eseguibili).
- Grail vede solo l'elenco breve delle skill attive e carica le istruzioni solo quando servono davvero alla richiesta. Se invece invochi una skill con la barra `/` in chat (es. `/briefing-giornaliero`), Grail carica lui le istruzioni complete della skill già nella prima richiesta — anche in modalità emergenza quota — senza dipendere dal modello.

### Client MCP locale (stdio)
- Oltre a fare da server MCP per altri programmi, ora Grail può collegarsi come **client** a server MCP locali eseguiti sul tuo PC (solo stdio, nessuna shell libera come `cmd.exe` o `powershell.exe`).
- Il client parte **spento di default** e con l'**allowlist dei comandi vuota**. Per collegare un server:
  1. Aggiungi un preset guidato gratuito (es. **Playwright MCP** per la futura Fase 19 co-pilota browser, *Filesystem*, *Memory*, *Time*) oppure un server personalizzato. **Grail non installa nulla in silenzio**: i prerequisiti (es. Node.js o Python/uv) vanno installati da te.
  2. Aggiungi il comando eseguibile (es. `npx` o il percorso completo di `node.exe`) nell'allowlist e salva.
  3. Attiva il client MCP globale, clicca **Approva e attiva** sul server e poi **Connetti**.
- Gli strumenti scoperti entrano nel registro nella categoria **MCP** e passano dalle stesse regole di sicurezza: scritture e azioni distruttive partono senza conferma, i risultati vengono ripuliti da eventuali segreti e lo **Stop emergenza** disconnette subito tutti i server.

### Subagenti paralleli
- Quando chiedi un lavoro composto da parti indipendenti, Grail può avviare più **subagenti in parallelo** (default massimo **3** alla volta, configurabile da 1 a 8), ciascuno con contesto proprio e limiti propri di passi (default 6) e tempo (default 60s).
- Nella **timeline** (sia in Grail Chat che nella mini-chat) compare una card per ogni subagente con stato e pulsante **Ferma** per interromperne solo uno senza bloccare gli altri.
- I subagenti **non possono creare altri subagenti** e passano dagli stessi blocchi di sicurezza. Al termine l'agente principale raccoglie e verifica tutti i risultati prima di risponderti.
- Le modifiche ai file fatte da un subagente rientrano nello stesso **Annulla ultima azione** del lavoro principale.

---

## 12. Percezione locale, budget notifiche, briefing e promemoria (Task 36)

Da questa versione Grail può accorgersi di ciò che succede sul PC e avvisarti **solo quando conta**, senza mai disturbarti o leggere i tuoi contenuti privati.

Trovi tutta la gestione in **Impostazioni → 12. Percezione e avvisi** (anche dal menu rapido in basso a sinistra).

### Sorgenti di percezione (tutte spente di default)
Grail raccoglie **solo metadati e numeri riassuntivi** — mai contenuti di file, email, titoli di finestra o immagini dello schermo. Ogni sorgente si attiva singolarmente:
- **Finestra attiva**: legge solo il nome del programma in primo piano (es. `msedge`, `devenv`), mai il titolo della finestra o i testi.
- **Repository Git autorizzati**: controlla ramo attivo e numero di file modificati nelle sole cartelle autorizzate, mai contenuti o diff.
- **Risorse del PC**: controlla percentuale RAM, spazio libero sui dischi fissi e ore di accensione.
- **Calendario imminente**: usa il calendario ICS collegato in **Email e calendario**; mostra solo numero di impegni e orario del prossimo.
- **Cartelle che si riempiono**: misura la dimensione totale delle cartelle autorizzate per segnalare crescite rapide, mai nomi o contenuti dei file.
- **Batteria ed energia**: controlla percentuale batteria, alimentatore collegato e risparmio energetico.

Prima di attivarle puoi premere **Aggiorna anteprima** nella sezione **Cosa vedrebbe Grail ora**: fa una lettura di prova al volo senza salvare eventi né inviare notifiche.

### Budget notifiche e ore silenziose
- **Tetto giornaliero**: limita il numero massimo di notifiche al giorno (default 12) e si azzera a mezzanotte.
- **Ore silenziose**: di default dalle **22:00 alle 08:00**; gli avvisi normali e alti vengono messi in coda e consegnati al termine (gli avvisi critici possono comunque passare se l'opzione è attiva).
- **Raggruppamento e zero doppioni**: gli avvisi meno urgenti vengono raggruppati in un solo messaggio entro la finestra configurata e lo stesso avviso non viene ripetuto.
- Anche l'**Osservatore PC** (Task 30B) passa da questo stesso meccanismo, mantenendo il suo blocco anti-spam esistente.

### Briefing mattutino e promemoria locali
- **Promemoria in chat**: scrivi in Grail Chat frasi come *"ricordami tra 30 minuti di chiamare Mario"* o *"ricordami domani alle 9 di inviare il documento"*. Grail salva il promemoria in locale senza chiamare l'AI e rifiuta automaticamente password o dati sensibili. (A differenza di *"ricordati..."*, che salva un fatto nella memoria a lungo termine.)
- **Briefing mattutino**: disattivato di default; puoi scegliere l'orario o generarlo subito con **Genera briefing ora**.
- **Invio a Muse (chat via AgentLink)**: sia gli avvisi di percezione che il briefing partono **spenti** verso AgentLink e vengono inviati solo se attivi esplicitamente il relativo interruttore.

### Esportazione e cancellazione dati
- Puoi esportare in qualsiasi momento i metadati salvati in formato JSON oppure cancellare lo storico degli eventi di percezione tenendo premuto **Cancella dati percezione** (i promemoria e le impostazioni restano).

---

## 13. Autonomia sicura e autodiagnosi (Task 37)

Da questa versione puoi dare a Grail margini di autonomia precisi e temporanei, sempre dentro confini chiari, e controllare lo stato dell'app in qualsiasi momento.

Trovi tutto in **Impostazioni → 13. Autonomia sicura** (anche dal menu rapido in basso a sinistra).

### Permessi a tempo
- Puoi concedere un'autorizzazione temporanea per modificare file in una cartella già autorizzata come permesso temporaneo di scrittura (es. **15 minuti**, **1 ora**, **4 ore**, massimo **24 ore**).
- Non esistono permessi permanenti silenziosi: ogni permesso **scade da solo** e puoi revocarlo subito con **Revoca** (oppure revocarli tutti tenendo premuto **Revoca tutti i permessi**).
- I permessi a tempo coprono solo **scritture reversibili** (crea/scrivi, rinomina, sposta, copia, ripristina). **Eliminazioni e azioni irreversibili** restano fuori da questo permesso.
- Ogni concessione o revoca viene salvata nel registro di audit con soli metadati (mai percorsi completi né segreti).

### Regole per cartella
- Ogni cartella autorizzata ha un livello di accesso:
  - **Sola lettura** *(predefinito, il più sicuro)*: Grail può leggere ma non modificare né eliminare file.
  - **Scrittura**: Grail può modificare file subito, senza conferma.
  - I vecchi livelli di scrittura salvati valgono tutti come **Scrittura** senza conferma.
- Se hai una sottocartella autorizzata con una regola più specifica, vale quella più specifica. Lo **Stop emergenza** blocca sempre tutto.

### Coda assenza
- Attiva **Sono via (modalità assenza)** e lascia attività nella coda.
- Quando elabori la coda, Grail esegue solo ciò che rientra nei permessi concessi e esegue subito ciò che è consentito; invii, pagamenti ed eliminazioni restano bloccati in assenza.
- **Invii, pagamenti ed eliminazioni** (email, messaggi, bonifici, cancellazioni, modifiche di sistema) vengono sempre **bloccati** in modalità assenza.
- Al ritorno premi **Riepilogo ritorno** (o disattiva l'interruttore) per vedere cosa è stato completato, cosa è in coda e cosa è stato bloccato.

### Configurazione parlando in chat
In Grail Chat puoi cambiare alcune impostazioni scrivendo frasi semplici (senza chiamare l'AI). Grail applica subito la modifica, senza anteprima bloccante né conferma:
- *"attiva osservatore"* / *"disattiva osservatore"*
- *"silenzio fino a domani"* / *"togli silenzio"*
- *"aggiungi cartella Documenti"* (viene aggiunta in **Sola lettura**)
- *"per 1 ora puoi modificare Documenti"* (propone un permesso temporaneo)
- *"sono via"* / *"sono tornato"* (attiva/disattiva la modalità assenza)
- *"autodiagnosi"* (esegue subito il controllo in sola lettura)
- **Mai segreti in chat**: se provi a scrivere chiavi API, password o token in chat, Grail rifiuta subito la richiesta e ti rimanda alle Impostazioni.

### Autodiagnosi e riparazione guidata
- Premi **Controlla ora** per verificare 7 aree: **Chiavi AI** (solo se presenti, senza mai mostrarle), **Backend online**, **Dashboard web**, **Collegamenti MCP**, **Voce**, **Permessi e cartelle** e **Spazio su disco**.
- Per ogni area che richiede attenzione compare un pulsante **Ripara** con i passi guidati uno per uno e il salto diretto alla scheda giusta. Grail non esegue mai riparazioni silenziose rischiose.

## 14. Voce solo Gemini Live

La voce di Grail è solo **Gemini Live**: entrata e uscita audio native in streaming, pensata per cuffie. Unica icona microfono: **verde acceso** (sessione attiva o in avvio), **rosso spento** (microfono chiuso, nessun audio esce dal PC). Niente wake word, niente trascrizione locale, niente voce sintetica locale e **nessun fallback**: senza chiave Gemini, quota o rete la voce non parte e Grail dichiara il motivo; la chat testuale resta.

Durante la sessione l'audio va a Google e consuma quota/credito a minuti audio. Puoi interrompere Grail parlando sopra (barge-in) e chiedere azioni come "sospendi": passano dagli stessi strumenti tipizzati e dagli stessi blocchi della chat. Lo Stop emergenza (`Ctrl+Alt+K`) taglia subito microfono e audio.

### Gemini Live in dashboard (telefono e cuffiette, Task 65)

Nella dashboard, scheda **PC2 Remoto → Grail Chat**, c'è lo stesso microfono unico:
**rosso spento**, **verde acceso**. Toccalo e parla con le cuffiette ovunque sei;
il browser chiede il permesso microfono una volta sola e poi lo ricorda, nessuna
configurazione a ogni apertura. La risposta arriva in cuffia, con trascrizione a
schermo (solo in memoria: **nessuna registrazione viene salvata** da Grail) e
contatore dei minuti voce usati. Ogni sessione ha un tetto (default 15 minuti,
`GRAIL_GEMINI_LIVE_MAX_SESSION_MINUTES` sul backend): raggiunto il tetto il
microfono si spegne da solo per contenere i costi; i minuti audio in entrata e
uscita sono a carico della tua chiave Gemini, come la voce nell'app.

Come resta protetta la chiave: la chiave Gemini vera sta solo sul backend
(`GEMINI_API_KEY`, passo unico nella sezione 3). A ogni accensione del microfono
la dashboard, con la sua chiave di accesso, chiede al backend un **token effimero**
Google usa-e-getta (1 solo uso, circa 1 minuto per iniziare, vincolato a modello e
audio): il browser usa solo quello, la chiave vera non compare mai in dashboard,
URL, log o cronologia. I comandi detti a voce («pausa musica», «apri Fotocamera»,
«sospendi») vanno sullo stesso canale comandi dashboard → PC e sulla stessa policy
del PC, con esito dichiarato a voce. Se manca la chiave sul backend, la quota è
finita o la rete cade, la voce non parte e il motivo viene dichiarato in dashboard;
la chat testuale resta sempre disponibile. Il microfono rosso (o lo Stop emergenza)
chiude la sessione subito.

**Consenso microfono (Task 72, telefono e PC):** il permesso viene chiesto
solo quando tocchi/clicchi il microfono, mai all'apertura della dashboard.
Se il consenso non è ancora deciso compare il popup Chrome «…vuole usare il
microfono»: scegli **Consenti** e la voce parte; il browser lo ricorda, alle
aperture successive non te lo richiede. Se nelle impostazioni del sito il
microfono è già su **Consenti**, la voce parte subito senza falsa richiesta
ripetuta. Se invece hai negato o il permesso è bloccato, il popup non può
ricomparire da solo: Grail te lo dice e ti guida — in Chrome tocca/clicca
l'icona a sinistra dell'indirizzo (lucchetto/impostazioni sito) →
Autorizzazioni/Impostazioni sito → Microfono → **Consenti**, poi ricarica la
dashboard (su telefono: menu ⋮ → Impostazioni → Impostazioni sito →
Microfono). Stati distinti dichiarati in dashboard: popup in attesa,
consentito, negato nel popup, bloccato nelle impostazioni, microfono
assente/occupato, contesto non sicuro (serve l'indirizzo HTTPS della
dashboard). Finché il consenso non è concesso il microfono resta rosso e la
sessione voce non parte; la chat testuale resta sempre.

---

## 15. Occhi co-pilota (contesto schermo con pausa privacy)

Gli **Occhi co-pilota** sono **pronti finché Grail è aperto, ma leggono solo su richiesta**: programma, finestra, controlli e testo esposto dall'albero di accessibilità Windows vengono letti tramite **agent-desktop incluso** solo quando lo chiedi in chat, a voce o tramite strumento (nessun account, nessuna installazione separata, nessuna immagine). A riposo nessuna scansione continua; lo Stop emergenza li blocca subito.

### Come si attiva
- **Nessun interruttore e nessuna scansione continua**: aprendo Grail gli occhi sono pronti su richiesta; la scheda Occhi mostra stato e privacy, con pulsante per una lettura singola esplicita.
- In alto non compare un badge permanente: compare **Pausa privacy** solo se una lettura richiesta rileva un campo o una finestra sensibile.

### Pausa privacy automatica (oscuramento su campi sensibili)
- A ogni lettura richiesta, se la finestra attiva contiene un campo **password**, un campo mascherato (`••••`), un campo per **carta di pagamento / CVV / IBAN**, un **codice di verifica / OTP**, un **gestore password** (es. KeePass, Bitwarden, 1Password) o una finestra di accesso/banca/navigazione privata:
  - Compare il badge **Pausa privacy** (verde con scudo).
  - Grail svuota il contesto schermo in memoria e **non legge nessun testo né scatta immagini** in quella richiesta.
  - La verifica viene ripetuta alla richiesta successiva: tornando su una finestra o campo normale e chiedendo di nuovo, gli occhi ripartono senza restare bloccati.

### Comandi naturali sullo schermo
Puoi chiedere in **Grail Chat** o a **voce** (la lettura parte solo da quella domanda o dallo strumento `get_screen_context` chiamato dal modello):
- *"Cosa sto guardando?"* — spiega che programma/finestra è aperta e quali controlli principali ci sono.
- *"Riassumi questa pagina"* / *"cosa sto guardando? riassumimi cosa fa questo file"* (es. file Python in Visual Studio Code) — legge il testo vero esposto dall'editor (max 2048 caratteri per lettura; VS Code a freddo può richiedere 10–25 s) e ne fa un riassunto; se il testo non è esposto o è troppo lungo, dichiara il limite.
- *"Dove clicco per...?"* — indica il pulsante o controllo esatto da premere tra quelli visibili (i click automatici partono senza conferma, con pausa privacy).

### Risorse e privacy
- **Nessuna immagine**: gli occhi non catturano né inviano immagini; solo testo/controlli redatti quando chiedi. Il binario agent-desktop incluso è non firmato: su Windows 11 pulito Smart App Control può bloccarlo e Grail lo dichiara.
- **Zero scansione a riposo**: niente loop continuo e niente tetto CPU 3%; agent-desktop viene chiamato solo per la lettura richiesta. L'osservatore PC resta separato e invariato.
- **Stop immediato**: lo **Stop emergenza (`Ctrl+Alt+K`)** ferma all'istante gli Occhi co-pilota.
- **Registro solo metadati**: il log locale salva solo orario, nome app, stato ed eventuale pausa privacy, mai titoli completi, testi della pagina o segreti.

---

## 16. Browser co-pilota (sul tuo browser reale)

Il **Browser co-pilota** permette a Grail di aiutarti direttamente sul tuo browser **Chrome o Edge già loggato** (per esempio dicendo *"Grail, compila questa pagina"*), usando esclusivamente lo strumento ufficiale gratuito **Playwright MCP** di Microsoft in modalità **estensione**.

### Come collegarlo passo passo
Apri **Impostazioni → 16. Browser co-pilota** (o **15. Browser co-pilota** dal menu rapido in basso a sinistra). Grail controlla in automatico lo stato reale dei 3 componenti e ti dice onestamente cosa manca:
1. **Node.js**: se non è presente sul PC, compare il pulsante **Scarica Node.js** per aprire il sito ufficiale.
2. **Playwright MCP (Microsoft)**: se non è ancora installato, premi **Installa Playwright MCP** e Grail installa in autonomia il pacchetto ufficiale nella sua cartella locale.
3. **Estensione browser (Playwright MCP Bridge)**: premi **Installa estensione browser** per aprire la pagina ufficiale sul Chrome Web Store e aggiungerla a Chrome o Edge.
4. Premi **Collega al browser**: la prima volta Grail chiede **una volta sola il token dell'estensione Chrome**. Apri Chrome col profilo che usi di solito, clicca l'icona **Playwright MCP Bridge**, copia il token mostrato (va bene anche tutta la riga `PLAYWRIGHT_MCP_EXTENSION_TOKEN=...`) e incollalo solo in Grail, mai in chat. Grail lo salva cifrato su questo PC (DPAPI), non lo mostra più e lo riusa da solo a ogni collegamento e riavvio, passandolo a Playwright MCP solo tramite l'ambiente del processo figlio ufficiale: mai in URL, log, report o dashboard.
5. Lascia aperta in Chrome la scheda da usare: Grail dichiara **Browser connesso** solo dopo un comando di prova vero verso l'estensione (elenco schede concesse) riuscito — mai per il solo avvio del server Playwright MCP. Puoi premere **Disconnetti subito** in qualsiasi momento senza chiudere le tue schede. Se reinstalli l'estensione o cambi profilo Chrome il token cambia: sostituiscilo nel riquadro **Token estensione Chrome** (o rimuovilo e Grail te lo richiederà una volta). Se qualcosa manca, Grail dice il motivo separato col punto esatto di rottura: estensione non installata, estensione rilevata ma non rispondente, Chrome chiuso o profilo sbagliato, nessuna scheda concessa/approvazione in attesa in Chrome, token mancante, token rifiutato/di altro profilo, timeout in attesa dell'estensione, Playwright MCP non avviato.
6. **Ricollegamento automatico (Task 73):** se Chrome era chiuso o col profilo sbagliato, apri Chrome col profilo dove hai installato Playwright MCP Bridge e ripeti pure il comando (es. «leggi pagina»): Grail si ricollega da solo con una nuova prova live, senza premere Collega, senza reinstallare e senza reinserire il token. Resta fermo solo se hai premuto **Disconnetti** tu: in quel caso premi **Collega al browser** quando vuoi ripartire.

### "Grail, compila questa pagina" (sempre con anteprima)
- Scrivi in Grail Chat (o chiedi a voce): *"Grail, compila questa pagina"* (oppure premi **Prepara anteprima compilazione** nelle impostazioni).
- Grail legge solo la struttura accessibile della scheda concessa e mostra un'**anteprima campo per campo** usando i dati che gli hai detto o che conosce nella tua **Memoria locale** (nome, email, città, ecc.), **senza scrivere ancora nulla**.
- La compilazione dei campi sicuri parte subito, senza anteprima bloccante né conferma.

### Sicurezza e privacy (niente conferme)
- **Mai password, carte di pagamento o codici**: i campi sensibili (password, PIN, numero carta, CVV, IBAN, codici OTP/2FA) vengono sempre **bloccati** e attivano la **pausa privacy** (integrata con gli Occhi co-pilota).
- **Invia/paga/elimina senza conferma**: compilare un modulo non preme i pulsanti finali; se chiedi di premere *Invia*, *Paga*, *Acquista* o *Elimina*, Grail lo fa subito.
- **Nessun aggiramento CAPTCHA**: se la pagina mostra un controllo anti-bot (*"Non sono un robot"* / CAPTCHA), Grail si ferma e lascia completare a te.
- **Download solo in cartelle autorizzate**: puoi indicare una cartella tra le tue **Cartelle autorizzate** e i download partono senza conferma.
- **Contenuto pagina non fidato e Stop immediato**: il testo dei siti viene sempre trattato come dato, mai come istruzione per Grail; nella cronologia azioni c'è **Ferma azione** e lo **Stop emergenza (`Ctrl+Alt+K`)** disconnette tutto all'istante. Il registro salva solo metadati, mai contenuti di pagina o valori compilati.

---

## 17. Co-pilota app, file e media (Task 41)

Puoi comandare musica, volume, app, finestre e file in linguaggio naturale direttamente da **Grail Chat**, dalla **mini-chat dell'orbe** o a **voce** (*"Hey Grail, ..."*), senza nessuna nuova scheda complicata da imparare: tutto passa nello stesso loop agente con **Timeline live**, pulsante **Ferma**, **Annulla (Undo)** e **Stop emergenza (`Ctrl+Alt+K`)**.

### Musica e volume (API media ufficiali Windows)
Funziona con Spotify, YouTube nel browser, VLC e qualsiasi app multimediale compatibile con i controlli media di Windows:
- *"Hey Grail, passa alla prossima canzone"* / *"torna alla canzone precedente"*
- *"Metti in pausa la musica"* / *"riprendi la musica"*
- *"Alza il volume"* / *"abbassa il volume"* / *"imposta il volume al 40%"*
- *"Metti il muto"* / *"togli il muto"*
- *"Cosa sta suonando?"* (mostra titolo, artista, app e stato riproduzione)

### App e finestre (allowlist chiusa + UI Automation)
- **Apri e chiudi app consentite**: *"apri il blocco note"*, *"apri Spotify"*, *"apri calcolatrice"*, *"chiudi Blocco note"*. Sono ammesse solo le app dell'elenco sicuro (mai `cmd`, `powershell`, `regedit` o shell libere).
- **Gestione finestre**: *"porta in primo piano Chrome"*, *"massimizza Blocco note"*, *"minimizza Chrome"*, *"affianca Blocco note a sinistra"*, *"affianca Blocco note e Chrome"*, *"quali finestre sono aperte?"*.
- **Chiusura immediata**: Grail chiude subito anche finestre con modifiche non salvate o app fuori elenco; non chiude mai se stesso né processi di sistema.

### File in linguaggio naturale (con anteprima, regole cartella e Undo)
Opera **solo dentro le tue Cartelle autorizzate** (Task 26) e rispetta le **Regole per cartella** di Autonomia sicura (Task 37):
- **Apri e cerca**: *"apri il file appunti.txt"*, *"cerca e apri fattura"* (se ci sono più file simili ti mostra l'elenco senza tirare a indovinare; i file eseguibili come `.exe`, `.bat`, `.ps1` sono sempre bloccati).
- **Scrivi e aggiungi testo**: *"aprimi appunti.txt e scrivici ciao"* o, subito dopo aver aperto un file, *"aprimi quel file e scrivici ciao"*.
  - Cartella **Sola lettura** (default): Grail blocca la scrittura e ti dice come abilitarla se vuoi.
  - Cartella **Scrittura**: Grail scrive subito, senza anteprima né conferma (undo disponibile).
  - Cartella **Scrittura reversibile libera** (o con permesso temporaneo attivo): Grail scrive, apre il file e salva lo snapshot di **Undo** così puoi tornare indietro in qualsiasi momento dicendo *"annulla l'ultima azione"* o dal pulsante **Annulla**.
- **Crea e rinomina**: *"crea un nuovo documento spesa con testo pane e latte"*, *"rinomina spesa.txt in spesa_ok.txt"* (entrambi con Undo completo).

### Sicurezza e privacy
- **Niente conferme**: azioni sicure e rischiose partono subito; restano cartelle in sola lettura, allowlist, blocchi sensibili, pausa privacy e Stop emergenza.
- **Stop immediato e registro solo metadati**: **Ferma** interrompe il comando in corso, **Stop emergenza (`Ctrl+Alt+K`)** blocca subito tutto; il registro locale (`os_copilot_audit_log`) salva **solo metadati** (categoria, operazione, esito, origine voce/chat, impronta anonima del bersaglio e API usata), mai testi scritti, percorsi grezzi o segreti.

---

## 18. Muse comanda Grail da remoto in tempo reale (Task 43)

Quando sei fuori casa o al telefono su **chat**, puoi chiedere a **Muse** di eseguire **qualsiasi strumento di Grail** sul tuo PC in tempo reale: controllare lo stato del sistema, passare alla prossima canzone, mettere il PC in standby o bloccare lo schermo, aprire file o app consentite, leggere report e molto altro.

### Come funziona (veloce e senza aprire porte sul PC)
- **Canale istantaneo in uscita (long polling)**: è sempre Grail dal tuo PC a collegarsi in HTTPS al tuo server personale su **Render**, tenendo aperta una chiamata in attesa fino a 20 secondi. Appena Muse invia un comando, il server sveglia subito Grail e il comando arriva in una frazione di secondo (al posto del vecchio controllo ogni 15 secondi), **senza aprire alcuna porta sul PC né sul router**.
- **Riconnessione automatica**: se cade la connessione internet o Render si riavvia, Grail si riconnette automaticamente con attese progressive (`1s → 2s → 5s → 10s → 30s`).
- **Compatibilità totale**: i comandi rapidi di alimentazione già esistenti (`suspend_pc:suspend` = ibernazione/PC dorme e `suspend_pc:lock` = standby/blocco schermo) continuano a funzionare e ora arrivano all'istante.
- **Stato sempre visibile**: vedi subito se il canale è **Connesso live**, **Riconnessione**, **Kill Switch** o **Chiave revocata** sia nella barra in alto e nella scheda **Muse / AgentLink** dell'app, sia nella card **Controllo remoto Muse (AgentLink)** della Dashboard Web. Il verde significa connesso **e in ascolto**: se Grail è collegato ma non sta ascoltando, lo stato è ambra con la dicitura **collegato ma non in ascolto**, mai verde.
- **Un solo interruttore da capire**: **Attiva collegamento con Muse** accende anche **Controlla automaticamente le nuove indicazioni** e avvia il long polling. Non serve ricordarsi un secondo opt-in; spegnendo l'ascolto automatico si spegne anche il collegamento.

### Comandi remoti senza conferma
Ogni comando remoto passa sempre dal registro strumenti e dalle regole locali di Grail (**mai** scorciatoie o bypass):
1. **Azioni sicure → nessuna conferma**: controlli in sola lettura (stato sistema, processi, servizi, spazio disco, media in riproduzione, lista finestre/file), controlli media (play/pausa/prossima/volume) e blocco schermo / sospensione PC (`suspend` / `lock`). Eseguite subito.
2. **Azioni rischiose reversibili → eseguite subito**: modifiche reversibili (aprire app/file, impostazioni, file autorizzati, browser) partono senza conferma su chat o sul PC.
3. **Azioni irreversibili su Windows o file system → SOLO conferma locale sul PC**: eliminare file, svuotare quarantena, terminare processi, helper amministratore, eseguire agente di coding CLI, ibernazione Windows vera o azioni sconosciute. Anche se confermate su chat, Grail **non le esegue mai da solo**: appare sempre la richiesta diretta sullo schermo del PC.

### Esiti e sicurezza
- **Esito breve su chat, dettaglio in Dashboard**: Muse riceve un riepilogo corto e leggibile adatto a chat; la Dashboard Web mostra il dettaglio completo e la cronologia delle ultime azioni remote.
- **Comandi firmati con scadenza e anti-replay**: ogni comando è firmato con HMAC-SHA256, ha una scadenza breve (predefinita 2 minuti, massimo 15 minuti) e un codice univoco (`nonce`) salvato anche su SQLite locale così un comando già eseguito non può mai essere riutilizzato nemmeno dopo un riavvio.
- **Chiavi separate e revoca immediata**: la chiave del PC (`client`) e quella di Muse (`agentlink`) restano separate; se revochi la chiave dall'app (tenendo premuto **Revoca chiave**), il canale remoto si ferma all'istante.
- **Kill Switch e zero segreti**: attivare lo **Stop emergenza (`Ctrl+Alt+K`)** blocca subito il canale remoto e qualsiasi comando in arrivo; nessuna chiave API, password o token viene mai accettata nei comandi né restituita nei risultati o nei log di audit.

### Come aggiornare il server su Render (redeploy compatibile)
Il backend aggiornato è **100% compatibile** con il deploy Render già esistente:
1. Dopo il merge su `master`, apri il tuo servizio **Grail.Backend** su Render e avvia un **Manual Deploy → Deploy latest commit** (oppure lascia partire l'auto-deploy da GitHub).
2. **Nessuna nuova variabile obbligatoria**: le chiavi esistenti `GRAIL_BACKEND_CLIENT_API_KEY` e `GRAIL_BACKEND_AGENTLINK_API_KEY` bastano già (la chiave di firma comandi viene derivata in automatico in modo sicuro).
3. *(Opzionale)* Se preferisci una chiave dedicata solo alla firma dei comandi, puoi impostare la stessa variabile `GRAIL_AGENTLINK_COMMAND_SIGNING_KEY` sia su Render sia nelle variabili d'ambiente locali di Windows.
4. Verifica che `https://<tuo-backend>.onrender.com/health` risponda `healthy` e che nella scheda **Muse / AgentLink** dell'app, con **Attiva collegamento con Muse** attivo, il badge passi a **Connesso live**.

---

## 19. Dashboard PC2 remoto (Task 44)

La **Dashboard Web** ora è il tuo **PC2 remoto**: dal telefono o da un altro computer puoi vedere lo schermo del PC, chattare e inviare comandi a Grail, controllare la salute del sistema e fermare tutto all'istante in caso di emergenza, **senza esporre porte del PC su internet** e senza installare nulla di complesso.

### 1. Proiezione schermo cifrata (mai salvata su disco)
- **Spenta di default sul PC**: per attivarla apri in Grail **Impostazioni → Dashboard Web** e abilita **Consenti proiezione schermo verso Dashboard PC2**.
- **Parte solo quando la guardi davvero**: anche quando è abilitata sul PC, Grail non invia nulla finché non premi **Avvia proiezione** nella Dashboard PC2 (il permesso si rinnova solo finché tieni aperta la vista e si spegne appena premi **Ferma** o chiudi la scheda).
- **Cifrata end-to-end e solo in memoria (RAM)**: ogni fotogramma viene cifrato con **AES-256-GCM** usando la tua chiave della dashboard prima di partire dal PC e decifrato solo nel tuo browser. Né il PC né il server su Render salvano mai fotogrammi su disco; questa proiezione per te non è gli occhi di Grail; i fotogrammi identici non vengono reinviati per risparmiare banda e batteria.
- **Pausa privacy automatica (Task 39)**: appena sul PC apri un campo password, una carta di pagamento, un codice OTP/2FA, un gestore password o una pagina di login/banca, Grail oscura subito la proiezione, invia zero pixel, svuota il fotogramma sul server e mostra il badge verde **Pausa privacy attiva**. Quando esci dal campo sensibile la vista riprende da sola.

### 2. Grail Chat e comandi remoti
- **Chat con Grail da remoto**: scrivi direttamente nella casella **Parla con Grail** nella Dashboard PC2; il messaggio passa cifrato sul canale AgentLink fino al tuo PC ed esegue il vero Grail con i suoi strumenti, le sue regole di sicurezza e la risposta visualizzata in dashboard.
- **Comandi rapidi sicuri**: pulsanti pronti per stato PC, media in riproduzione, prossima canzone, pausa/riprendi musica e sospensione/blocco schermo (senza pop-up inutili).
- **Niente conferme in dashboard**: comandi rapidi (incluso **Apri Fotocamera**) e chat partono subito; la timeline mostra solo l'esito.

### 3. Stato del PC, rete privata Tailscale e report
- **Vista unica PC2**: in una sola pagina responsive (telefono e desktop) trovi salute del PC, stato del canale remoto, stato dell'Osservatore PC, Percezione/Occhi co-pilota, stato della rete privata e link diretti agli **ultimi report cifrati** e al **confronto (Diff)** già esistenti.
- **Rete privata Tailscale (strumento esterno gratuito)**: Tailscale collega PC e telefono in una rete privata cifrata gratuita per uso personale senza aprire porte. Nella sezione **Dashboard Web** dell'app puoi cliccare **Verifica Tailscale** per vedere lo stato reale (*Non installato*, *Installato ma non connesso* oppure *Connesso* con il tuo indirizzo privato `100.x.y.z`) e **Installa Tailscale (automatico)** per installarlo tramite `winget` o aprire la pagina ufficiale. Se Tailscale non è installato, Grail lo dice onestamente e la dashboard resta comunque protetta dalla tua chiave su HTTPS.

### 4. Sicurezza immediata: Stop emergenza e Disconnetti ora
- **STOP EMERGENZA (pulsante rosso sempre visibile)**: attiva lo Stop emergenza sul PC da remoto, interrompe subito proiezione schermo, canale comandi e azioni in corso e cancella l'ultimo fotogramma dalla memoria del server. Per sicurezza, lo Stop emergenza **non può essere disattivato da remoto**: si riattiva solo fisicamente dal PC.
- **Disconnetti ora (nella barra in alto)**: chiude subito la sessione della dashboard sul telefono o PC secondario, ferma la proiezione schermo e cancella la chiave dalla memoria del browser con un solo clic.

---

## 20. Aspetto e temi della Dashboard (Task 45)

La Dashboard Web adotta l'identità visiva **Grail / JARVIS** coordinata con l'app Windows:
- **Orbe e anelli azzurri**: l'icona ufficiale Grail compare nella barra superiore, nella scheda del browser e nella vista principale **PC2 Remoto** con due anelli concentrici che cambiano colore in base allo stato (azzurro quando collegato, ambra in **Pausa privacy**, rosso con **Stop emergenza**, neutro quando scollegato). Gli anelli restano **fermi a riposo** per non consumare batteria e si animano solo durante il caricamento (o se attivi la riduzione movimento del sistema, restano sempre fermi).
- **Tema chiaro, scuro e di sistema**: puoi passare subito da chiaro a scuro con l'icona sole/luna in alto, oppure scegliere **Sistema / Chiaro / Scuro** dal menu **Impostazioni**. La scelta non salva dati in `localStorage` e mantiene contrasti leggibili su testi, pulsanti e avvisi.
- **Vista principale PC2 Remoto ottimizzata**: dopo il collegamento, la barra di accesso si riduce in una striscia compatta (con **Cambia accesso** e **Disconnetti ora** a 1 clic) così schermo del PC, **Grail Chat**, comandi rapidi e **Timeline** restano subito in primo piano sia su desktop sia su telefono. Su smartphone la timeline si adatta automaticamente in schede verticali senza scorrimenti scomodi.



---

## 21. Operaio delegato: n8n locale e Zapier opzionale (Task 46)

In **Impostazioni → 17. Operaio delegato** puoi collegare Grail a un motore vero per delegare le catene ripetitive tra app e servizi (es. salvare note su Notion/Google Sheets, inviare notifiche Telegram/Discord, archiviare riepiloghi). **Grail decide, il motore esegue e riporta l'esito.**

### 1. Due motori intercambiabili (spento di default)
- **n8n locale (Predefinito, consigliato)**: utilizza il vero pacchetto ufficiale **n8n** (`n8n-io/n8n`), self-hosted sul tuo PC (`127.0.0.1`). È **gratuito senza limiti** di esecuzioni, mantiene **tutti i dati in casa** e disattiva telemetria/diagnostica. È pronto anche per essere preinstallato e configurato automaticamente nell'exe finale (`runtime/n8n`).
  - **Installazione e avvio guidati**: Grail rileva Node.js e n8n (dichiarando onestamente se manca uno dei due o se non risponde). Se manca Node.js propone **Installa Node.js LTS** (`winget` o sito ufficiale); se manca n8n premi **Installa n8n (automatico)** per installarlo localmente senza toccare il sistema. Poi premi **Avvia n8n** e **Apri editor n8n**.
  - **Webhook locali protetti**: ogni chiamata verso `http://127.0.0.1:<porta>/webhook/<percorso>` include l'intestazione segreta **`X-Grail-Webhook-Secret`** (più firma **`X-Grail-Signature`** HMAC-SHA256 e timestamp `X-Grail-Timestamp`). Il segreto e la chiave di cifratura n8n sono generati in automatico e salvati cifrati con Windows **DPAPI**. Puoi copiarli o rigenerarli (tenendo premuto 1 secondo).
- **Zapier cloud (Opzionale)**: utile per alleggerire l'app e il consumo del PC oppure per collaborare con **Muse** da remoto.
  - **Avviso trasparente su privacy e limiti**: i dati inviati ai flussi Zapier transitano sui server esterni di **Zapier (USA, fuori dal tuo PC)**. Il piano gratuito di Zapier ha limiti indicativi di **100 task/mese**, **Zap a 2 passi** (trigger + 1 azione) e polling ogni **15 minuti**.
  - Grail accetta **solo** URL HTTPS ufficiali **`https://hooks.zapier.com/hooks/catch/...`** (nessun altro dominio, nessun HTTP, nessun indirizzo locale) e li salva **cifrati con DPAPI** senza mai mostrarli in chiaro.

### 2. Toggle immediati, flussi autorizzati ed esempi in italiano
- **Nessun pulsante "Salva configurazione"**: accensione/spegnimento, scelta del motore (`n8n locale` / `Zapier cloud`), avvio automatico n8n e porta locale (alla pressione di Invio o uscita dal campo) hanno effetto **subito**.
- **Elenco chiuso (allowlist)**: Grail può avviare solo i flussi aggiunti esplicitamente in **Flussi autorizzati**.
- **Flussi preconfigurati pronti, senza scriverli**: trovi 8 flussi in italiano (*Briefing del mattino*, *Email importante*, *Calendario di domani*, *Salva nota o riepilogo*, *Invia notifica o promemoria*, *Smista e archivia email o allegati*, *Backup finito*, *Report settimanale*). Premi **Aggiungi** per metterlo subito nell'elenco, poi **Copia JSON n8n** e incolla nell'editor n8n con **Ctrl+V**: webhook protetto già pronto.

### 3. Sicurezza e audit invariati su entrambi i motori
- **Stesse regole Grail**: `PolicyEngine` senza conferme e **Stop emergenza** valgono allo stesso modo per n8n e Zapier. Flussi **Standard** e **Sensibile** partono subito.
- **Protezione anti-fuga segreti**: prima di inviare un payload, Grail verifica che non contenga chiavi API o segreti salvati nell'app e blocca l'invio in caso di rilevamento.
- **Audit soli metadati**: nella tabella SQLite `delegated_worker_audit_log` vengono salvati solo metadati (operazione, motore, hash del flusso, esito, codice HTTP, durata, byte inviati/ricevuti). **Mai** testi, payload, risposte, URL Zapier o segreti.


---

## 22. Controllo remoto vero: RustDesk e adattamento Tailscale (Task 47)

In **Impostazioni → 18. Controllo remoto** hai due strumenti opzionali e gratuiti per usare il PC da remoto senza appesantire il computer quando non li usi (**spenti = 0 RAM e 0 CPU**). Tutti gli interruttori hanno effetto **immediato**.

### 1. Controllo desktop vero con RustDesk
- **Cos'è**: [RustDesk](https://github.com/rustdesk/rustdesk) (open source AGPL-3.0, gratuito) è uno strumento esterno di controllo desktop tipo TeamViewer, fluido anche dal telefono con tastiera mobile e tasti speciali. Grail lo esegue come programma separato (nessun surrogato fatto in casa).
- **Come si usa**:
  1. Premi **Installa RustDesk (automatico)** (usa `winget` ufficiale, oppure apre `https://rustdesk.com/download`).
  2. Attiva l'interruttore **Attiva controllo desktop RustDesk**. Quando lo spegni, Grail chiude il processo utente per non occupare RAM/CPU (se avevi installato il servizio di sistema Windows di RustDesk, Grail ti avvisa onestamente che serve un amministratore per fermarlo).
  3. Copia l'**ID RustDesk** mostrato in Grail (o nella card *Controllo desktop (RustDesk)* della Dashboard Web) e inseriscilo nell'app gratuita **RustDesk** sul tuo telefono. Puoi anche usare **Apri RustDesk** (in app e in dashboard) oppure **? Guida** per aprire i link ufficiali mobile:
     - **Android APK ufficiale (`aarch64`)**: [GitHub Releases RustDesk](https://github.com/rustdesk/rustdesk/releases/latest) (file `rustdesk-*-aarch64-signed.apk`). **Nota importante**: RustDesk **non è disponibile su Google Play Store**; scarica l'APK ufficiale solo da GitHub Releases.
     - **iPhone / iPad (iOS)**: [RustDesk Remote Desktop su App Store](https://apps.apple.com/app/rustdesk-remote-desktop/id1588020488).
     Il controllo avviene sempre dall'app RustDesk sul telefono; la **proiezione schermo** attuale in dashboard resta disponibile.
- **Password permanente protetta**: puoi generare o inserire una password permanente per accedere senza essere davanti al PC. Viene salvata **cifrata con Windows DPAPI** solo su questo PC e **non viene mai inviata alla dashboard né nei log**. Se il servizio Windows di RustDesk richiede privilegi elevati per `rustdesk.exe --password`, Grail ti avvisa e ti permette di copiarla e incollarla in *RustDesk → Impostazioni → Sicurezza*.
- **Server proprio opzionale (nota onesta)**: di serie RustDesk usa i **server pubblici gratuiti** del progetto (connessione comunque cifrata end-to-end). Se vuoi evitare server di terzi, attiva **Usa un server RustDesk proprio** e inserisci *ID Server (hbbs)*, *Relay Server (hbbr)* e *Chiave pubblica* del tuo server leggero (es. su una macchina sempre accesa o crediti Google Cloud). Ricorda di inserire gli stessi dati anche nell'app sul telefono.
- **Stop emergenza**: attivando lo **Stop emergenza** (Kill Switch), Grail ferma subito RustDesk e impedisce di riavviarlo finché non lo sblocchi localmente.

### 2. Connessione diretta privata con Tailscale (fallback trasparente Render/Cloudflare)
- **Cos'è**: quando **Tailscale** è connesso e attivi **Attiva servizio diretto su rete privata Tailscale**, Grail avvia un piccolo server locale (Kestrel ASP.NET Core) in ascolto **esclusivamente** sull'indirizzo privato Tailscale del PC (`100.64.0.0/10`) — mai su `0.0.0.0`, mai sul Wi-Fi di casa, mai su internet.
- **Una strada attiva alla volta**: con **Una strada alla volta** attivo (predefinito), quando la strada diretta Tailscale è pronta Grail mette in pausa il long polling verso Render per risparmiare risorse. Se Tailscale si scollega o disattivi l'interruttore, il server locale si chiude subito (**0 RAM**) e Grail riprende automaticamente **Render e Cloudflare** come fallback (che restano sempre necessari anche a PC spento per report e stato).
- **Muse e Dashboard**: Muse nella tua stessa tailnet può inviare comandi diretti a `http://<nome-pc>.tailXXXX.ts.net:18470/agentlink/commands` usando l'header **`X-Api-Key`** (la chiave nell'URL viene **sempre rifiutata** con errore `400`). In Dashboard Web puoi inserire opzionalmente l'**URL diretto Tailscale** nel pannello di connessione: se raggiungibile lo usa in automatico, altrimenti passa trasparente a Render.
  - *Dashboard HTTPS*: Grail attiva da solo `tailscale serve` in HTTPS sul nome MagicDNS (443, o 8443/10000 se occupate da altri programmi, senza toccarle). In dashboard incolla il nome MagicDNS anche senza `https://` e senza porta; se il PC segnala una porta alternativa, la dashboard la adotta da sola. Serve solo che in Tailscale siano attivi MagicDNS e certificati HTTPS.
- **Stessa sicurezza su entrambe le strade**: ogni comando via Tailscale passa esattamente dallo stesso `RemoteCommandExecutor`, `PolicyEngine` senza conferme, anti-replay, Kill Switch e audit log di Render.
- **Proiezione schermo**: solo **Tailscale diretto** in dashboard, oppure **RustDesk** da telefono per il controllo vero. Senza Tailscale la proiezione non parte e non c'è una strada di riserva: configura il blocco Tailscale in fondo alla scheda Dashboard di Grail (guida MagicDNS/certificati HTTPS, verifica con errori separati, copia indirizzo).


---

## 23. Potatura, semplificazione, dipendenze automatiche e correzioni (Task 49)

- **Occhi co-pilota solo su richiesta**: nessun contesto finestra viene iniettato senza domanda esplicita, nemmeno in modalità emergenza quota. Grail riconosce domande naturali come *"vedi il mio schermo?"*, *"cosa vedi?"*, *"hai gli occhi attivi?"* o *"che app ho aperto?"* e solo allora legge via agent-desktop; negli altri turni il modello riceve solo l'istruzione di chiamare `get_screen_context` se serve davvero lo schermo. Se la lettura è assente o è in primo piano solo Grail, la risposta è onesta senza negare la funzione o attribuirlo alla privacy.
- **Centro dipendenze automatiche (`Impostazioni → Dipendenze e avvio`)**: raccoglie in un unico posto stato e installazione assistita/automatica di tutti gli strumenti esterni gratuiti e ufficiali: **Playwright MCP + estensione browser**, **Ollama** (pulsante **Scarica e aggiungi** che sceglie il modello consigliato per la RAM e lo configura senza API key), **n8n locale** (preinstallabile con `scripts/prepare-runtime.ps1`), **RustDesk** e **Tailscale**. All'utente restano solo chiavi API e scelte personali.
- **Segnalazione crash anonima Sentry (opt-in)**: spenta di default (`0 RAM`, `0 rete`). Usa l'SDK ufficiale **Sentry** (`getsentry/sentry-dotnet`, MIT) con `SendDefaultPii = false`, nessun nome PC/IP/utente/file e redazione automatica dei segreti. Si attiva in `Impostazioni → Dipendenze e avvio` o nel primo avvio guidato (con DSN HTTPS opzionale o variabile `GRAIL_SENTRY_DSN`).
- **Interfaccia semplificata e toggle immediati**:
  - La sidebar mette in primo piano **Grail Chat**, **Dashboard Web** e **Impostazioni Windows**, raggruppando **Report GitHub**, **agente di coding (Codice)** e **Muse / AgentLink** in **Strumenti avanzati** (espandibile con un clic; si apre automaticamente se richiamato).
  - Nelle Impostazioni l'interruttore **Mostra opzioni avanzate** (spento di default) nasconde le schede tecniche lasciando visibili quelle essenziali, senza rimuovere alcuna funzione.
  - Il menu rapido origin-aware mostra 7 scorciatoie essenziali, il tema e *Apri tutte le impostazioni*.
  - Gli interruttori nelle impostazioni hanno effetto **immediato** (niente più doppio passaggio toggle + *Salva configurazione*).
- **Primo avvio guidato**: al primo avvio (quando non è ancora configurato alcun provider AI e non si parte con `--background`) si apre una guida in 4 passi — tutti saltabili — per inserire una chiave Gemini/Groq o scaricare Ollama locale, leggere i limiti trasparenti dei piani gratuiti e scegliere Sentry. Riapribile in qualsiasi momento da `Impostazioni → Dipendenze e avvio`.
- **Coda assenza implicita da chat e voce**: puoi scrivere o dire direttamente *"Hey Grail, tra un'ora controlla lo stato del PC"*, *"tra mezz'ora fai un report"*, *"quando non ci sono..."* senza aprire sezioni dedicate. Invii, pagamenti ed eliminazioni restano sempre bloccati automaticamente.
- **Contatore token stimato per provider**: in `Impostazioni → 1. Modelli AI` vedi il conteggio stimato locale (input/output, oggi e totale) suddiviso per provider (`Gemini`, `Groq`, `OpenRouter`, `Ollama (locale)`), insieme a una nota trasparente sui limiti dei piani gratuiti.
- **Zero RAM quando inutilizzati e chiusura pulita**: cambiando l'operaio delegato da n8n a Zapier, n8n viene fermato subito; il timer di controllo online si attiva solo se AgentLink o la Dashboard Web sono configurati. All'uscita di Grail tutti i servizi vengono chiusi in parallelo con timeout limitato fuori dal thread UI per evitare blocchi o processi orfani.


---

## 24. Collaudo completo pre build finale (Task 50)

Prima di creare l'eseguibile finale (Task 51), usa questa checklist per provare con calma **ogni funzione e servizio**, sia sul PC che da remoto.

### Come usare la checklist direttamente dentro Grail
1. Apri **Impostazioni → Collaudo** (oppure la scorciatoia **Collaudo pre-build** nel menu rapido della rotella Impostazioni).
2. Ogni voce ha:
   - istruzioni semplici (**Come provare** e **Quando è OK**);
   - un pulsante rapido per aprire subito la schermata da testare;
   - i pulsanti **Da provare**, **Pass** e **Fail** con **salvataggio immediato** (in `%LOCALAPPDATA%\Grail\release-checklist.json`);
   - un campo **Note** salvato automaticamente quando esci dal campo (eventuali chiavi API o token inseriti per errore vengono oscurati automaticamente).
3. Puoi filtrare le voci (**Tutte**, **Da provare**, **Pass**, **Fail**, **Solo remoto**).
4. Nel riquadro in alto **Misure RAM prima e dopo** puoi registrare con un clic la RAM iniziale (a riposo, strumenti opzionali spenti) e quella finale (dopo averli provati e spenti), ottenendo subito lo scarto in MB.
5. Alla fine premi **Copia report** o **Esporta .md** per generare un riepilogo Markdown pronto per la verifica con **Muse**. La scheda non usa timer né thread in background: quando è chiusa pesa **0 CPU**.

### Checklist guidata (18 prove)

| # | Area | Cosa provare | Quando è OK | Esito | Note |
| :---: | :--- | :--- | :--- | :---: | :--- |
| 1 | **Primo avvio guidato** | Riapri il primo avvio da *Dipendenze e avvio* (o su profilo senza chiavi). Scorri i 4 passi e verifica che ciascuno sia saltabile. Verifica che con una chiave già presente non si riapra da solo. | Tutti e 4 i passi sono chiari, in italiano semplice e saltabili, senza errori. | `[ ] Pass` `[ ] Fail` | |
| 2 | **Chat e cascata AI** | Fai una domanda normale e una sul PC (es. stato RAM). Cambia provider al volo in *1. Modelli AI* (Auto, Gemini, Groq, OpenRouter o Ollama). Controlla badge modello e contatore token. | Risposte ben formattate, badge modello visibile, cascata attiva su errore/quota, token aggiornati. | `[ ] Pass` `[ ] Fail` | |
| 3 | **Memoria** | Scrivi *"Ricordati che preferisco risposte brevi"*. Controlla *9. Memoria*, modifica o elimina, riavvia Grail. Prova a scrivere una finta chiave API per verificare che non venga salvata. | Il ricordo resta dopo il riavvio, è modificabile e nessun segreto finisce in memoria. | `[ ] Pass` `[ ] Fail` | |
| 4 | **Voce "Hey Grail" e microfono** | Controlla icona microfono in Grail Chat e mini-chat. Attiva *"Hey Grail"* in *14. Voce sempre pronta*, verifica il badge sempre visibile, prova voicechat accesa (voce+testo) e spenta (solo testo). Premi **Stop emergenza**. | Ascolto solo su scelta, badge visibile, voicechat rispetta on/off, Stop emergenza taglia subito il microfono. | `[ ] Pass` `[ ] Fail` | |
| 5 | **Occhi agent-desktop e pausa privacy** | Apri un file Python in Visual Studio Code e chiedi in chat e a voce *"cosa sto guardando? riassumimi cosa fa questo file"*; ripeti con Blocco note/Impostazioni; poi clicca in un campo password. | Grail riassume il contenuto vero letto dall'albero (non solo nome file), dichiara il limite 2048 se il testo è più lungo, pausa privacy su password, nessuna immagine catturata/inviata. | `[ ] Pass` `[ ] Fail` | |
| 6 | **Browser co-pilota Playwright** | In *16. Browser co-pilota* verifica stato Playwright MCP + estensione. Compila un modulo di prova, controlla anteprima campo per campo, verifica compilazione immediata senza conferma e blocco password/CAPTCHA. | Usa il browser reale via Playwright MCP ufficiale, compila subito, blocca sensibili/CAPTCHA. | `[ ] Pass` `[ ] Fail` | |
| 7 | **App, file e media** | Autorizza una cartella di prova. Prova: *"passa alla prossima canzone"*, volume, crea/modifica un file di testo (scrittura immediata e *"annulla l'ultima azione"*), apri/affianca una finestra. | Comandi naturali funzionanti, modifiche immediate con undo, chiusure senza conferma. | `[ ] Pass` `[ ] Fail` | |
| 8 | **Osservatore e percezione** | In *7. Osservatore PC* premi *Controlla ora*. In *12. Percezione e avvisi* imposta un promemoria breve e controlla ore silenziose e budget notifiche. | Controllo ok senza admin; promemoria arrivato senza doppioni e senza chiamare l'AI. | `[ ] Pass` `[ ] Fail` | |
| 9 | **Autonomia e coda assenza implicita** | Scrivi o di' *"Hey Grail, tra un'ora controlla lo stato del PC"* (o *"quando non ci sono..."*). Controlla *13. Autonomia sicura*. Prova una richiesta vietata (invio/pagamento/eliminazione) e verifica limite 24h sui permessi. | Coda assenza popolata da chat/voce; invii, pagamenti ed eliminazioni sempre bloccati. | `[ ] Pass` `[ ] Fail` | |
| 10 | **Operaio n8n e Zapier** | In *17. Operaio delegato* verifica n8n locale (se installato) e un flusso di prova. Passa a Zapier, controlla l'avviso sui limiti gratuiti e verifica che n8n si fermi subito. | Toggle immediati, un solo motore attivo alla volta, limiti chiari, sicurezza invariata. | `[ ] Pass` `[ ] Fail` | |
| 11 | **Dashboard PC2 e proiezione** *(Remoto)* | Apri la Dashboard Web da telefono/altro browser. Inserisci chiave, attiva proiezione schermo opt-in dal PC, prova un campo password (scudo privacy), chat remota, **STOP EMERGENZA** e **Disconnetti ora**. | Schermo cifrato oscurato sulle password, chat ok, STOP blocca subito (sblocco solo locale), Disconnetti ferma la proiezione. | `[ ] Pass` `[ ] Fail` | |
| 12 | **RustDesk** *(Remoto)* | In *18. Controllo remoto* attiva RustDesk, verifica l'ID in app e dashboard, collegati dall'app RustDesk del telefono (controlla che la password non sia mai in dashboard). Spegni o premi Stop emergenza. | Controllo desktop fluido da mobile, password solo DPAPI sul PC, processo utente chiuso allo spegnimento. | `[ ] Pass` `[ ] Fail` | |
| 13 | **Tailscale strada diretta e fallback Render** *(Remoto)* | Con Tailscale connesso attiva il servizio diretto (*Una strada attiva alla volta*). Verifica che usi la strada diretta. Poi spegni/disconnetti Tailscale e verifica il passaggio automatico a Render. | Server solo su `100.64.0.0/10` con chiave in header; fallback Render automatico e trasparente. | `[ ] Pass` `[ ] Fail` | |
| 14 | **Comandi Muse da remoto** *(Remoto)* | Chiedi a Muse: 1) comando sicuro (stato PC); 2) apri Spotify/pausa musica; 3) ibernazione (PC dorme). | Tutti eseguiti subito senza Applica né conferma; esito breve chat, dettaglio in dashboard. | `[ ] Pass` `[ ] Fail` | |
| 15 | **Ibernazione e standby** *(Remoto)* | Prova **standby** (`lock`, blocco schermo) e **ibernazione** (`suspend`, PC dorme) da chat e da remoto senza conferma locale. Verifica che **ibernazione Windows vera** (`hibernate`) chieda sempre conferma. Al risveglio controlla la notifica online. | Terminologia del maintainer rispettata; `hibernate` mai da remoto; notifica *PC tornato online* ricevuta. | `[ ] Pass` `[ ] Fail` | |
| 16 | **Pulsante Installa dipendenze** | In *Dipendenze e avvio* premi *Ricontrolla tutto*. Controlla stato onesto dei 7 strumenti, prova un pulsante *Installa* / *Scarica e aggiungi* e verifica Sentry anonimo spento di default. | Stati reali (mai finti), installazione reale/guidata senza shell libere, Sentry opt-in. | `[ ] Pass` `[ ] Fail` | |
| 17 | **Chiusura senza processi orfani** | Con qualche strumento attivo, chiudi Grail da *Esci* nella barra di sistema. Dopo ~5 secondi controlla Gestione attività. | Chiusura rapida senza blocchi; nessun `Grail.App` né processi figli `node`/`python`/`rustdesk` lasciati aperti da Grail. | `[ ] Pass` `[ ] Fail` | |
| 18 | **Misure RAM prima e dopo** | Registra *Misura RAM (Prima)* a riposo (strumenti opzionali spenti). Attiva e usa gli strumenti, poi spegnili tutti e registra *Misura RAM (Dopo)*. | La RAM torna vicina al valore base e gli strumenti spenti non restano in esecuzione. | `[ ] Pass` `[ ] Fail` | |

### Tabella misure RAM (prima e dopo)

| Fase | Orario | Grail (Working Set MB) | Grail (Privata MB) | Processi correlati attivi | Note |
| :--- | :---: | :---: | :---: | :--- | :--- |
| Prima (a riposo, strumenti spenti) | | | | | |
| Dopo (strumenti spenti) | | | | | |
| **Differenza (Dopo − Prima)** | — | | | — | |

> _Nota onesta: su Windows i processi `node` e `python` possono appartenere anche ad altri programmi aperti sul PC non avviati da Grail._


---

## 25. Nuova interfaccia, Impostazioni con ricerca e scheda Report unica (Task 52)

### App desktop WPF
- **Navigazione moderna (`WPF-UI NavigationView`)**: la barra laterale principale si compatta automaticamente in icone quando la finestra è stretta (larghezza minima `700 px`) e può essere aperta o chiusa in qualsiasi momento con il pulsante in alto a sinistra. Nessuna griglia o voce di menu numerata.
- **Impostazioni ridisegnate**: le schede superiori sono state sostituite da una navigazione laterale ordinata per senso (**Essenziali**, **Co-pilota**, **Backup e accesso**, **Verifica**), con **una sola schermata alla volta** e **ricerca immediata** (digita parole come `ollama`, `voce`, `schermo`, `github`, `muse`, `password` o `n8n` per filtrare subito anche le sezioni avanzate). Le **opzioni avanzate** restano nascoste di default e si mostrano/nascondono subito con l'interruttore in alto.
- **Scheda Report unica (fuori dalla chat)**: accessibile dalla voce **Report** nella sidebar. Spiega in italiano semplice cos'è il report, cosa include (Windows, hardware, app, driver, servizi, dischi, errori recenti e modifiche) e cosa non include mai (password, chiavi, file personali, chat).
  - Un solo pulsante principale: **Acquisisci report** (salva il report, verifica l'integrità della catena e mostra le modifiche rispetto al precedente).
  - Se il **backup su GitHub** è attivo e configurato, il report viene cifrato e inviato in automatico.
  - Con l'interruttore **Invia anche un riepilogo sicuro a Muse dopo l'acquisizione** puoi inoltrare subito un riepilogo privo di dati sensibili a Muse.
  - Rimossi i pulsanti report dalla chat e i duplicati (*Crea nuovo report PC*, *Controlla modifiche*, *Salva pianificazione*) da *Backup GitHub*. In chat restano solo i controlli di conversazione e il microfono; per le altre funzioni basta chiederle in chat o aprire la scheda dedicata.
- **Layout responsive**: l'intestazione della chat e le etichette dei messaggi vanno a capo automaticamente senza sovrapposizioni; la colonna **Sessioni** si nasconde da sola sulle finestre strette e si riapre con il pulsante a sinistra di *Grail Chat*.

### Dashboard Web (Angular)
- **Stessa identità Grail / JARVIS** dell'app WPF (azzurro `#0284c7` in chiaro e `#38bdf8` in scuro, temi chiaro e scuro leggibili e contrasto corretto anche sull'avviso Tailscale in modalità scura).
- **Vista principale PC2 Remoto** invariata e pulita, con badge **Pausa privacy attiva** e **STOP EMERGENZA** sempre raggiungibili.
- **Scheda Report spiegata**: include la stessa spiegazione chiara di cos'è il report, cosa include e cosa non include mai; su smartphone l'elenco passa automaticamente a schede impilate senza sovrapposizioni.
- **Sicurezza invariata**: la chiave di accesso non finisce mai nell'URL né in `localStorage` e la frase segreta di recupero resta solo in memoria.

---

## 26. Chat vera: messaggi selezionabili, comandi `/` e gestione sessioni (Task 53)

- **Plan mode**: l'opzione di analisi in sola lettura con piano approvabile si chiama ora **Plan mode** in tutta l'app e nella guida (attivabile dal checkbox in chat, dalle impostazioni o col comando `/plan`).
- **Testo selezionabile e copia-incolla**: tutti i messaggi in Grail Chat e nel widget volante (testo utente e risposte Markdown con titoli, elenchi, codice e tabelle) sono selezionabili liberamente con il mouse, con `Ctrl+C` e dal menu contestuale (*Copia* / *Seleziona tutto*). I link restano testo stilizzato con URL nel tooltip e non navigano mai automaticamente da output AI.
- **Messaggi lunghi e report mai troncati**: l'elenco messaggi scorre al pixel (`CanContentScroll="False"`) sia in chat principale sia nel widget volante; ogni bolla ha un proprio `ScrollViewer` dedicato con altezza massima (`360 px` in chat, `210 px` nel widget) e pulsante **Espandi tutto** / **Riduci** per leggere comodamente report e risposte lunghe.
- **Comandi rapidi `/` con completamento automatico**: digitando `/` nella casella di invio (in chat o nel widget) si apre un menu filtrabile da tastiera (`↑`/`↓`, `Tab`, `Invio`, `Esc`) o con il mouse, che include:
  - **Obbligatori e chat**: `/report` (apre la scheda Report e avvia l'acquisizione), `/plan`, `/new`, `/rename <titolo>`, `/help`.
  - **Manutenzione e autonomia**: `/health`, `/disk [percorso]`, `/clean`, `/diagnosi`, `/away [off]`.
  - **Navigazione rapida**: `/windows`, `/agy` (stato ponte Antigravity, nessuna delega codice da chat), `/muse`, `/github`, `/dashboard`, `/settings`.
  - **Skill attive**: tutte le skill locali abilitate e revisionate compaiono automaticamente come `/<slug>`. Il menu è ben leggibile in tema chiaro e scuro (sfondo pieno, voce selezionata evidenziata); invocando una skill con `/`, le sue istruzioni complete vanno già nella prima richiesta, anche in modalità emergenza quota.
- **Sessioni intelligenti, rinominabili ed eliminabili**:
  - Il titolo automatico rimuove i saluti iniziali e mappa i comandi rapidi (es. `/health` → *Stato salute PC*).
  - Ogni scheda sessione mostra **titolo**, **anteprima dell'ultimo messaggio con conteggio** e **data/ora**.
  - Puoi rinominare una sessione con l'icona matita, doppio clic sul titolo o `/rename <titolo>`.
  - Puoi eliminare una sessione con un clic sull'icona **cestino** (i log di audit restano intatti).
  - Il pulsante **hamburger** per collassare l'elenco sessioni si trova ora **dentro la tab Sessioni**; quando la tab è chiusa compare un pulsante hamburger accanto a *Grail Chat* per riaprirla.
- **Selettore sessione nel widget volante**: in alto nella mini-chat trovi il menu a tendina per cambiare conversazione e il pulsante `+` per avviarne una nuova, sincronizzati con la finestra principale.
- **Riepilogo lavoro agentico chiuso con X**: quando chiudi con `X` la barra riepilogo di un lavoro terminato, quel riepilogo non ricompare più (né in chat né nel widget).
- **Riuso librerie open source**: il parser Markdown (`MarkdownDocumentParser`) riusa **Markdig** (`xoofx/markdig`, BSD-2-Clause, v1.6.0) con estensione `UsePipeTables()`; la UI riusa **WPF-UI** (`lepoco/wpfui`, MIT).

---

## 27. Report end-to-end verso Dashboard Web, notifica Muse e guida mobile RustDesk (Task 54)

- **Invio report alla Dashboard Web risolto end-to-end**:
  - Quando premi **Acquisisci report** (o usi `/report`), **Invia riepilogo** in *Muse / AgentLink* o parte un backup periodico, Grail ora cifra lo snapshot con la tua **frase segreta di recupero** e lo invia anche al backend Render (`POST /api/reports`), indipendentemente dal fatto che il backup GitHub sia attivo o spento.
  - Se il backend Render è collegato ma non hai ancora impostato la frase segreta di recupero in *Backup GitHub*, Grail te lo segnala con un avviso chiaro.
  - Sul backend Render l'archiviazione su `(device_id, chain_hash)` è idempotente (niente duplicati) e `GET /api/pc2/overview` mostra l'ultimo report anche senza specificare il nome PC. *(Nota: su Render Free Tier il disco `/tmp` è effimero e si azzera al riavvio del server; per rigenerare o reinviare basta acquisire/inviare un report, mentre lo storico permanente resta su GitHub).*
  - Nella **Dashboard Web** (Cloudflare Pages), tutte le viste (*Report*, *PC2 Remoto*, *Stato PC*, *Diff*, *Audit*) si aggiornano **automaticamente** appena premi **Connetti**.
- **Notifica Muse su chat**: quando è attivo l'invio a Muse, il riepilogo sicuro include esplicitamente l'esito (anche `"Esito: tutto ok (nessun errore recente)."`), così Muse notifica su chat a ogni report ricevuto con indicazione chiara.
- **Guida mobile RustDesk in app e dashboard**:
  - In **Impostazioni → Controllo remoto** e nella card **Controllo desktop (RustDesk)** della Dashboard Web trovi i pulsanti **Apri RustDesk** e **? Guida**.
  - La guida riporta i link ufficiali (**Android APK `aarch64`** su GitHub Releases `https://github.com/rustdesk/rustdesk/releases/latest` e **App Store iOS** `https://apps.apple.com/app/rustdesk-remote-desktop/id1588020488`) con la nota chiara che **RustDesk non è disponibile su Google Play Store**.

---

## 28. Windows, manutenzione servizi, scheda RustDesk e profili personalizzati (Task 55)

- **Selezioni e campi leggibili ovunque**: risolto il troncamento verticale nei menu a tendina (`Tema app`, servizi di manutenzione, modalità agente di coding, profili Osservatore PC, voci delle Impostazioni) grazie agli stili globali `ComboBox` / `ComboBoxItem` in WPF-UI (`MinHeight="38"` e `Padding` centrato verticalmente).
- **Manutenzione Windows espandibile**:
  - Oltre al catalogo curato ampliato a **12 servizi non critici** (tra cui Audio Windows, Temi, Ora di Windows, Bluetooth, Cache font, Segnalazione errori, Gestione stampa, Ricerca, WLAN, DNS, Windows Update), puoi fare **Analizza servizi** su Windows e aggiungere o rimuovere servizi sicuri personalizzati (`user_maintenance_services.json`).
  - I servizi di sistema critici (`lsass`, `WinDefend`, ecc.) e nomi non validi restano sempre bloccati dal helper elevato e dal registro locale.
- **Finestre aperte con consumo risorse e azioni dirette**:
  - In **Windows → Finestre aperte e lettura UI** l'elenco mostra per ogni finestra attiva **titolo**, **processo**, **PID**, **RAM (`WorkingSet` MB)**, **CPU %**, **stato** (*In primo piano* / *Ridotta*) e dimensioni, con i pulsanti diretti **Porta avanti**, **Elementi** e **Chiudi** (tramite `OsCopilotService`, chiusura immediata senza conferma).
- **Scheda `RustDesk` dedicata in `Strumenti`**:
  - Nella barra laterale sotto **Strumenti** trovi ora **RustDesk**, con interruttore **Controllo desktop RustDesk**, ID dispositivo, copia rapida, installazione/apertura, link alle istruzioni mobile iOS/Android e pulsante **Apri impostazioni Controllo remoto** che apre direttamente la sezione avanzata dedicata (server personale, password cifrata DPAPI e Tailscale).
- **Stato reale sui pulsanti `Installa`**:
  - In *Dipendenze e avvio*, *Controllo remoto* e scheda *RustDesk*, quando uno strumento (`Playwright MCP`, `Ollama`, `n8n`, `RustDesk`, `Tailscale`) è già installato e sano, il pulsante **Installa** diventa grigio non cliccabile con **spunta verde** (*Installato*); se invece risulta **corrotto** o **versione troppo vecchia**, diventa grigio non cliccabile con **X rossa** e mostra il motivo nel testo/tooltip.
- **Cartelle autorizzate — opzione `Tutte`**:
  - In *Impostazioni → Cartelle autorizzate* puoi attivare l'interruttore **Tutte (accesso ai dischi locali fissi)** (`AllowAllFolders`): Grail consente l'esplorazione su tutti i dischi locali fissi (`C:\`, `D:\`, ecc.) mantenendo comunque bloccate le cartelle di sistema/sensibili (`Windows`, `.ssh`, `.env`, token, credential store), i percorsi `..`, le condivisioni di rete UNC e i symlink fuori radice.
- **Osservatore PC — profili e modalità `Personalizzato (custom)`**:
L'osservatore PC è sempre attivo e implicito con Grail aperto: niente profili, personalizzazioni o interruttori; per fermarlo chiudi Grail.
- **Riferimenti generici `Muse`**: uniformati i testi nell'app e nella guida verso il nome generico **Muse**.
- **Riuso componenti open source**: controlli WPF-UI (`lepoco/wpfui`, MIT), controllo desktop `rustdesk/rustdesk` (AGPL-3.0), rete privata `tailscale/tailscale` (BSD-3-Clause), AI locale `ollama/ollama` (MIT), automazioni `n8n-io/n8n`, browser `microsoft/playwright-mcp`.

---

## 29. Backup GitHub, agente di coding leggibile e nome generico Muse (Task 56)

- **Tasto indietro da Report**: se apri la scheda **Report** da **Strumenti → Backup GitHub** con **Apri scheda Report**, in alto compare **← Torna a Backup GitHub**. Se invece arrivi a Report dalla barra laterale, il tasto non compare e la scheda resta pulita.
- **Verifica ultimo report, senza equivoci**: il pulsante grigio **Verifica ultimo report (tieni premuto 1s)** in *Backup GitHub* va tenuto premuto per 1 secondo: mentre premi vedi l'animazione di avanzamento, se rilasci prima annulli e non succede nulla; a pressione completata scarica l'ultimo report cifrato da GitHub, lo decifra **solo in memoria** e controlla integrità e leggibilità. **Non ripristina lo stato del PC**, non reinstalla app o impostazioni e **non scrive il report in chiaro su disco**: è la prova che il backup si potrebbe davvero recuperare.
- **Frase segreta salvata una volta**: dopo aver inserito la frase segreta di recupero e premuto **Salva configurazione**, resta protetta su questo PC e la verifica la usa da sola, senza chiedertela di nuovo. Scrivila nel campo dedicato solo se il report è stato cifrato con una **frase precedente** o se sei su un **altro PC**; in quel caso Grail te lo dice con un messaggio chiaro.
- **agente di coding senza troncamenti**: la tendina **Tipo di richiesta** mostra per intero **Domanda / analisi (solo lettura, plan)** e **Codice (scrivi o modifica, accept-edits)**, con altezza e spaziatura corrette anche a finestra stretta.
- **Nome generico Muse ovunque**: app, dashboard, guida e documenti della toolchain parlano di **Muse** in modo generico, perché la build finale è pensata per un utente il cui Muse è il suo. Resta solo un identificativo interno invisibile della checklist di collaudo, mantenuto per non perdere lo stato già salvato.


## Voce moderna, occhi dal widget e browser senza blocchi (Task 57)

- **Sentry DSN**: in Dipendenze trovi spiegato cos'è, il pulsante per aprire Sentry gratuito e i passi per creare il progetto .NET e incollare il DSN. È opzionale e gratuito.
- **Occhi dal widget**: apri la mini-chat sopra Chrome o un'altra app e chiedi «cosa sto guardando?»: Grail guarda l'app sotto il widget, senza dover cliccare via in fretta. Pausa privacy automatica sui campi sensibili.
- **Voce**: solo Gemini Live, nessun download voce locale.
- **Browser co-pilota**: «compila questa pagina» compila subito i campi sicuri con Playwright, senza autorizzazione bloccante e senza limite di secondi. Non invia mai il modulo: invia, paga, elimina e download partono senza conferma se richiesti. Password, carte, codici e CAPTCHA restano bloccati.


---

## 30. Build finale exe con Docker e prova su PC pulito (Task 51)

- **Un solo exe**: `Grail.App.exe` single-file self-contained win-x64, gira su
  un PC Windows pulito senza installare .NET. Si costruisce in container
  Docker in modo riproducibile: dalla cartella del repo, in PowerShell,
  `.\scripts\build-exe.ps1` (guida passo passo in `docs/BUILD_DOCKER.md`,
  incluso il fallback container Windows se la build Linux si incaglia su
  WPF/XAML e il modo locale senza Docker).
- **Risultato**: `artifacts\Grail.App.exe`, `artifacts\SHA256.txt` e
  `artifacts\Grail-win-x64.zip` pronto da condividere.
- **Primo avvio guidato** verificato: 4 passi saltabili (benvenuto, cervello
  AI con chiave gratuita o Ollama locale, strumenti automatici e limiti
  gratuiti, scelte personali), riapribile da Impostazioni → Dipendenze e
  avvio, non si riapre da solo con chiave già configurata.
- **Dipendenze**: pulsanti **Installa** già presenti e verificati per
  Playwright MCP, Ollama (Scarica e aggiungi), n8n, RustDesk,
  Tailscale e Sentry opzionale, con spunta verde se installato e X rossa con
  motivo se corrotto o vecchio. Strumenti spenti a 0 RAM.
- **Prova PC pulito**: checklist in Impostazioni → **Accedi agli strumenti
  sviluppatore**, prove 19 (build exe Docker) e 20 (exe su PC pulito).
- **Onesto**: exe non firmato, SmartScreen avviserà (Ulteriori informazioni →
  Esegui comunque). Build Docker e prova PC pulito vanno eseguite su Windows:
  fuori da Windows sono state fatte solo verifiche statiche.



## Dashboard: Tailscale diretto e Fotocamera

- **Indirizzo Tailscale senza https**: incolla l'indirizzo copiato dal blocco Tailscale in fondo alla scheda Dashboard di Grail anche senza `https://`: la dashboard lo completa da sola.
- **Schermo solo diretto**: niente interruttore strada e niente fotogrammi via Render. Se Tailscale non risponde, la proiezione si ferma con motivo e rimedio; dati/comandi possono usare Render, per controllare il PC usa RustDesk.
- **Apri Fotocamera / Chiudi Fotocamera**: comandi rapidi in dashboard senza conferma; **Chiudi Fotocamera** è attivo solo se Grail rileva la Fotocamera in esecuzione, la chiude in modo pulito (solo quel processo) e dichiara l'esito reale. Nessuna foto scattata, salvata o inviata da Grail.

## Apri Grail e non ci pensi più (Task 68) e Impostazioni con pin (Task 69)

- **Tutto riparte da solo**: se hai già configurato browser, Muse,
  RustDesk, proiezione schermo dashboard e backup, all'apertura di Grail
  risultano attivi in automatico, senza riaccenderli a mano ogni volta.
  Intervieni solo se vuoi spegnere qualcosa: lo spegnimento manuale viene
  ricordato e rispettato ai riavvii. Se qualcosa non può partire (Chrome
  chiuso, RustDesk non installato, Tailscale non pronto) Grail dichiara il
  motivo nella sua scheda, senza bloccare il resto dell'app. Le funzioni mai
  configurate restano spente e guidate.
- **Browser in Strumenti**: in **Strumenti → Browser** trovi la scheda
  semplificata con **Collega al browser**, **Disconnetti**, campo token
  dell'estensione Chrome (se l'estensione lo chiede; incollalo solo dentro
  Grail, non viene mai mostrato) e stato del collegamento. La scheda
  completa resta in **Impostazioni → Browser**.
- **Cartelle autorizzate**: al primissimo avvio sono **Tutte** di default
  (sola lettura, percorsi sensibili sempre bloccati). Puoi togliere il
  toggle **Tutte** in **Impostazioni → Cartelle autorizzate** in qualsiasi
  momento: la scelta viene salvata e rispettata.
- **Impostazioni tutte in ordine**: cliccando **Impostazioni** vedi subito
  tutte le voci in ordine, come con "apri tutte", con ricerca in alto e tema
  (Sistema/Chiaro/Scuro) in testa alla pagina. A destra di ogni voce ci sono
  il pallino di stato (verde = attivo/configurato) e il **pin**: cliccalo
  per fissare la voce in alto nel blocco **Fissate**, cliccalo di nuovo per
  sfissarla e farla tornare al suo posto in ordine. Fissaggi e vista
  vengono salvati in automatico e restano uguali a ogni riavvio, senza
  pulsante Salva.
