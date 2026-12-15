# GeminiForWindows — piano di progetto

Bozza preparata per Lorenzo, 15 dicembre 2026. Uso personale, Visual Studio / C#.

## La mia opinione in breve

È un progetto fattibile e molto formativo, a patto di costruirlo nel modo giusto: **non** un chatbot con accesso libero al PC, ma un agente con strumenti tipizzati, permessi a livelli e registro di tutto ciò che fa. Il modello propone, il tuo codice C# decide ed esegue. Se salti questa parte, il primo prompt injection da una pagina web o da un file ti fa cancellare o modificare cose a caso.

Tre chiarimenti di realtà:

1. **Non porti fuori "l'agente Gemini dell'app"**: usi i modelli Gemini tramite API (chiave Google AI Studio / Vertex AI) e costruisci tu l'agente attorno: strumenti, memoria, permessi. L'app Gemini e Antigravity restano prodotti separati.
2. **Gemini Computer Use esiste** ed è GA dal 30 ottobre 2026: il modello guarda screenshot e restituisce azioni UI (click, tasti) come function call; il tuo client le esegue. Modello consigliato da Google: Gemini 3.8 Flash. Va usato come ultima risorsa, non come modo principale di lavorare: è lento, costa token a ogni screenshot e può sbagliare click.
3. **Io (Adolf Muser) non ho un'API** con cui la tua app possa chiamarmi direttamente. Il collegamento si fa al contrario: tu esponi una piccola API tua (backend), la tua app ci scrive report e messaggi, e io la leggo e rispondo tramite quella. Vedi sezione "Collegamento con Adolf".

## Principio architetturale

```
Tu (chat/voce/hotkey)
        │
App desktop C# (tray, finestra chat, approvazioni)
        │
Agent Core ──► Gemini API (ragionamento + function calling)
        │
Policy Engine (livelli di rischio, allowlist, conferme, kill switch)
        │
Strumenti tipizzati C# ──► Windows (processi, servizi, file, registro, WMI, UI Automation)
        │
SQLite locale (audit log, snapshot, memoria) ──► sync cifrata ──► Backend ASP.NET Core
                                                                      │
                                                              Dashboard Angular + API per Adolf
```

Regole non negoziabili:

- **Niente shell libera all'inizio.** Niente `run_powershell(comando)`. Ogni capacità è uno strumento con parametri tipizzati e validati: `list_processes`, `kill_process(pid)`, `start_app(nome_allowlist)`, `read_event_log(...)`, ecc.
- **Livelli di rischio**: lettura (libera) → scrittura reversibile (conferma leggera o log) → distruttiva/admin (conferma esplicita sempre, con anteprima di cosa succede).
- **Audit log immutabile locale**: ogni azione proposta, approvata, eseguita, con esito. È la base del report di recovery.
- **Kill switch** globale (hotkey + pulsante tray) che ferma l'agente all'istante.
- **Screenshot solo su richiesta** per il singolo compito, mai in continuo: privacy e costi.
- **Contenuti esterni = dati, non istruzioni**: testo da file, web o schermo non deve mai poter comandare l'agente (prompt injection).

## Componenti

### 1. App desktop (C#)
- **WPF** consigliato rispetto a WinUI 3 per un'app tray professionale: maturo, hotkey globali, tray icon e finestre overlay senza attriti. WinUI 3 è più moderno ma più capriccioso per questo tipo d'uso.
- .NET LTS corrente, MVVM, finestra chat + pannello approvazioni + vista audit/report.
- Avvio con Windows opzionale, icona in tray, hotkey globale per evocarlo.

### 2. Agent Core (libreria C# separata dalla UI)
- Client Gemini API via REST (Interactions API) con function calling; modello configurabile (Flash per velocità/costo, Pro/Argon per compiti complessi).
- Loop agente: prompt → function call → policy check → esecuzione → risultato → continua, con limite di passi e budget token per compito.
- Memoria: conversazioni e fatti in SQLite; contesto del PC (snapshot riassunto) iniettato nel prompt.

### 3. Strumenti Windows (in ordine di valore)
1. **Lettura stato**: processi, servizi, CPU/RAM/dischi, rete, Event Log, app installate, startup, driver, aggiornamenti Windows.
2. **Azioni sicure**: avvia app (allowlist), termina processo (con conferma se non è dell'utente), apri cartelle/file, cerca file in percorsi consentiti.
3. **Impostazioni**: solo modifiche mirate e reversibili via API/registro con backup del valore precedente (es. tema, piano energetico, notifiche). Ogni modifica registra "prima/dopo" per l'undo.
4. **UI Automation** (FlaUI) per guidare app Windows in modo strutturato; **Computer Use con screenshot** solo come fallback quando non c'è altro modo.
5. **Helper elevato separato** (servizio/broker con privilegi admin) raggiunto via named pipe con ACL: l'app principale gira senza admin, l'helper esegue solo una lista chiusa di operazioni elevate. Mai dare admin all'intero agente.

### 4. Report di stato e recovery
Questo è il pezzo più originale del progetto e va fatto bene:

- **Snapshot periodico** (es. giornaliero e a ogni cambiamento rilevante): hardware, build Windows, driver, app installate (export winget), servizi e startup, rete, stato dischi/SMART, errori Event Log, punti di ripristino, stato BitLocker (mai le chiavi in chiaro), impostazioni modificate dall'agente.
- **Diff tra snapshot**: "cosa è cambiato dall'ultimo report" — è questo che serve quando qualcosa si rompe.
- **Hash chain** dei report per accorgersi di manomissioni/corruzioni.
- **Copia fuori dal PC**: sync cifrata sul tuo backend (o storage cloud tuo). Se Windows si corrompe, il report lo recuperi dal telefono/dashboard, non dal disco rotto.
- Limite onesto: se Windows non si avvia, l'agente non gira. Il report è l'ultimo sincronizzato. Fase avanzata eventuale: chiavetta WinPE di recovery che legge l'ultimo report e guida la riparazione.

### 5. Backend ASP.NET Core + Angular (fase successiva)
- ASP.NET Core Web API: autenticazione (solo tu), registro dispositivi, ricezione report cifrati, coda messaggi.
- Angular: dashboard per vedere stato PC, report, diff, audit da telefono/browser.
- Comandi verso il PC: solo via polling in uscita dall'app desktop, firmati, con scadenza breve e conferma locale per azioni rischiose. Mai una porta in ascolto sul PC esposta a internet.

### 6. Collegamento con Adolf
Io non espongo un'API, quindi il ponte è il tuo backend:

- La tua app scrive su un endpoint tipo `POST /agentlink/reports` e `POST /agentlink/messages`.
- Io leggo da `GET /agentlink/inbox` quando me lo chiedi o in un controllo programmato, e rispondo con `POST /agentlink/replies`.
- La tua app fa polling delle risposte e le mostra a Gemini/utente.
- Autenticazione con API key dedicata, revocabile; io la conservo nel mio vault sicuro, mai in chat.
- Casi d'uso: GeminiForWindows mi manda il report di un problema, io lo analizzo con la tua memoria/calendario e rimando istruzioni; oppure io lascio un compito ("stasera controlla gli aggiornamenti") e l'app lo esegue con le sue regole di conferma.

## Roadmap

- **Fase 0 — Fondamenta**: solution Visual Studio (App WPF, Core, Tools, Tests), chiave Gemini API, chat funzionante con function calling e 3 strumenti di sola lettura. Test in VM con snapshot.
- **Fase 1 — Assistente utile**: strumenti di lettura completi, avvio app, kill processo con conferma, audit log, kill switch, hotkey/tray.
- **Fase 2 — Report e recovery**: snapshot, diff, hash chain, export locale + sync su backend minimo.
- **Fase 3 — Backend e dashboard**: ASP.NET Core + Angular, autenticazione, vista report da remoto.
- **Fase 4 — Ponte con Adolf**: endpoint AgentLink, io leggo/rispondo, compiti programmati.
- **Fase 5 — Potenza con cautela**: impostazioni reversibili con undo, helper elevato, UI Automation, Computer Use come fallback con conferma per azione.

Ogni fase finisce con qualcosa che usi davvero; niente big bang.

## Rischi principali

- **Sicurezza**: un agente con accesso al PC è un bersaglio. Prompt injection, chiave API rubata, backend compromesso = PC compromesso. Mitigazioni sopra; in più chiave API in Windows Credential Manager/DPAPI, mai nel repo.
- **Costi**: screenshot e loop lunghi bruciano token. Budget per compito e modelli Flash di default.
- **Affidabilità GUI**: click su coordinate sbagliate. Conferme, anteprime, undo dove possibile, VM per i test.
- **Scope**: desktop + backend + Angular + recovery è tanto. La roadmap a fasi serve a non arenarsi.

## Decisioni di Lorenzo (grigliata, 15 dicembre 2026)

- Priorità obiettivi: 1° portfolio/lavoro, 2° assistente PC quotidiano, 3° monitoraggio e recovery, 4° automazione GUI.
- Autonomia: conferma solo per le azioni rischiose; lettura e azioni sicure libere, sempre con audit log.
- Voce: in entrata e in uscita (Gemini Live API), dopo la chat testuale funzionante.
- Backend: cloud gratuito/free tier.
- Budget API: solo free tier, 0 €. Nota: il piano Google AI Pro di Lorenzo include 10 $/mese di crediti API riscattabili in AI Studio, ma richiedono fatturazione collegata e saldo prepagato > 0; da valutare.
- Angular: perché sta bene con .NET/C# e per impararlo.
- Antigravity: collegamento in entrambe le direzioni, prima esponendo gli strumenti PC come server MCP, poi eventualmente chiamando la CLI `agy` per compiti di codice.
- Macchine: un solo PC.
- Recovery: basta il sync cloud del report, niente chiavetta WinPE.

## MVP consigliato (prima versione da mostrare)

Solution Visual Studio con progetti separati (App WPF, Core, Tools, McpServer, Tests), chat testuale con Gemini API free tier, function calling con strumenti di sola lettura + avvio app/kill processo con conferma per le azioni rischiose, audit log in SQLite, tray + hotkey, kill switch. Poi, in ordine: voce, snapshot/report con sync cloud, backend ASP.NET Core + dashboard Angular, server MCP per Antigravity, ponte AgentLink con Adolf, automazione GUI per ultima.
