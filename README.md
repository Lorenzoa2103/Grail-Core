<p align="center">
  <img src="src/Grail.App/Assets/grail-icon.png" alt="Icona di Grail" width="128">
</p>

<h1 align="center">Grail</h1>

<p align="center">
  <strong>Il tuo assistente personale sul PC Windows</strong><br>
  Chat e voce, occhi sullo schermo quando li accendi tu, browser co-pilota,<br>
  email e calendario in sola lettura, controllo remoto dal telefono e Muse collegato.
</p>

<p align="center">
  <a href="https://github.com/Lorenzoa2103/Grail-Core/releases/latest"><img alt="Ultima release" src="https://img.shields.io/github/v/release/Lorenzoa2103/Grail-Core"></a>
  <a href="LICENSE"><img alt="Licenza MIT" src="https://img.shields.io/badge/licenza-MIT-blue.svg"></a>
  <img alt="Windows 10/11 x64" src="https://img.shields.io/badge/Windows-10%2F11%20x64-0078D6.svg">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4.svg">
</p>

<p align="center">
  <a href="https://github.com/Lorenzoa2103/Grail-Core/releases/latest"><strong>⬇ Scarica l'ultima release</strong></a> ·
  <a href="GUIDA_ALL_USO.md">Guida all'uso</a> ·
  <a href="docs/release/v1.0.1-note-it.md">Note v1.0.1</a> ·
  <a href="https://grail-dashboard.lorenzoa2104.workers.dev">Dashboard web</a>
</p>

---

Grail è un assistente open source che vive sul tuo PC Windows e ti aiuta a usarlo
parlando o scrivendo in linguaggio naturale: controlla lo stato del computer, apre e
chiude applicazioni, legge le finestre quando glielo chiedi, compila i campi sicuri
nel browser, consulta email e calendario in sola lettura e ti raggiunge anche dal
telefono tramite una dashboard web. È gratuito, le chiavi AI sono solo tue e nessun
segreto è incluso nel progetto.

## 📸 Screenshot

![Chat principale di Grail](docs/images/01-chat.svg)

*Grail Chat: conversazioni salvate sul PC, cascata AI e microfono spento finché non lo attivi.*

<p align="center"><img src="docs/images/02-voce.svg" alt="Voce Gemini Live nel widget di Grail" width="420"></p>

*Widget voce: parli con Grail e il microfono attivo è verde e ben visibile.*

![Impostazioni e dipendenze di Grail](docs/images/03-dipendenze.svg)

*Dipendenze e avvio: strumenti opzionali installabili con un pulsante e fermi finché non servono.*

![Dashboard web remota di Grail](docs/images/04-dashboard.svg)

*Dashboard web: stato del PC, proiezione via Tailscale, comandi rapidi e Gemini Live da telefono o browser.*

## ✨ Cosa sa fare

- **Chat e voce** — Conversazione testuale e vocale con Gemini Live (microfono
  sempre spento finché non lo attivi tu); cascata AI gratuita con riserve, oppure
  modello locale Ollama senza chiave.
- **Occhi su richiesta** — Quando glielo chiedi, Grail legge la struttura accessibile
  delle finestre aperte (app, controlli, testo) per guidarti o agire. Niente
  screenshot e niente scansione continua.
- **Browser co-pilota** — Con Playwright compila i campi sicuri delle pagine web,
  uno alla volta, con etichette in italiano e inglese. Password, carte e campi
  sensibili restano sempre bloccati.
- **Strumenti Windows veri** — Stato del PC, processi, servizi, app installate,
  file autorizzati, manutenzione e impostazioni reversibili con undo: strumenti
  tipizzati e controllati, mai una shell libera.
- **Email e calendario** — Consultazione in sola lettura, briefing e promemoria.
- **Dashboard e controllo remoto** — Stato del PC e report cifrati da browser e
  telefono; proiezione schermo diretta via Tailscale e controllo remoto con RustDesk.
- **Muse collegato** — Ponte AgentLink: Grail invia report a Muse e riceve
  indicazioni, così l'assistente sul telefono e quello sul PC lavorano insieme.
- **Strumenti opzionali leggeri** — Playwright, n8n, RustDesk, Tailscale e altri si
  installano dai pulsanti **Installa** dentro Grail e restano fermi a 0 RAM finché
  non li attivi.

## 🚀 Installazione (2 minuti)

1. Scarica `Grail-win-x64.zip` dall'[ultima release](https://github.com/Lorenzoa2103/Grail-Core/releases/latest)
   e scompattalo dove vuoi. Niente installer e niente .NET da installare: è tutto
   dentro l'exe.
2. Avvia `Grail.App.exe`. Se Windows SmartScreen avvisa (exe non firmato, normale
   per un progetto open source giovane): **Ulteriori informazioni → Esegui comunque**.
3. Segui il **primo avvio guidato** (4 passi, tutti saltabili): inserisci una chiave
   AI gratuita (Gemini consigliata) oppure scarica Ollama locale senza chiave.
   A te restano solo le chiavi API e le scelte personali.
4. Gli strumenti opzionali si installano dai pulsanti **Installa** in
   *Impostazioni → Dipendenze e avvio*.

Verifica facoltativa del download: confronta l'impronta in `SHA256.txt` della
release con `Get-FileHash .\Grail.App.exe -Algorithm SHA256` in PowerShell.

### Provalo in 30 secondi

- «Quanta RAM sto usando?» — risposta con i dati veri del PC.
- «Hey Grail, tra un'ora controlla lo stato del PC» — coda assenza implicita.
- Apri il widget sopra Chrome: «compila questa pagina» — campi sicuri compilati.
- `/report` in chat — report cifrato che arriva alla dashboard web.

## 🧭 Come funziona, in parole normali

Sul PC gira solo l'app Grail, in background nella tray. Quando parli o scrivi, il
modello AI scelto da te capisce la richiesta e, se serve agire sul computer, chiama
uno degli strumenti tipizzati di Grail: ogni strumento sa fare una cosa precisa
(leggere lo stato del PC, aprire un'app, compilare un campo) entro limiti chiari.
Fuori dal PC ci sono due pezzi online sempre raggiungibili: un piccolo backend che
fa da postino per report cifrati e messaggi, e la dashboard web da cui guardi lo
stato del PC dal telefono. I report viaggiano cifrati dal PC: chi li trasporta o li
conserva vede solo dati illeggibili, e la passphrase per leggerli resta tua.

```text
Telefono / browser ──► Dashboard web ──► Backend online ──► Grail sul PC Windows
        ▲                                                    │  chat · voce · occhi
        └──────────────── report cifrati ◄───────────────────┘  strumenti tipizzati
Muse ── AgentLink (report e indicazioni) ─────────────────► Grail
```

## 🔒 Sicurezza e privacy

- **Chiavi solo tue**: le chiavi API non sono nel repo né nella release; sul PC sono
  protette con DPAPI di Windows e non finiscono mai in URL o log.
- **Nessuna shell libera**: Grail agisce solo tramite strumenti tipizzati con
  allowlist, blocchi per i campi sensibili e redazione dei segreti negli output.
- **Kill switch sempre disponibile**: pulsante, scorciatoia `Ctrl+Shift+Esc`,
  hotkey globale `Ctrl+Alt+K` e menu tray fermano subito operazioni, microfono e
  nuovi turni.
- **Microfono e occhi spenti di default**: si attivano solo su tua azione o richiesta.
- **Report cifrati lato client** (AES-256-GCM, passphrase di recovery tua): backend
  e backup vedono solo blob cifrati.
- **Audit solo-metadati**: i registri locali salvano timestamp, strumento ed esito,
  mai contenuti, audio, trascrizioni o segreti.
- **Niente conferme sì/no** per le azioni normali e remote, entro le protezioni
  automatiche qui sopra; unica eccezione la vera ibernazione di Windows, solo
  locale e sempre con conferma.

## ⚠️ Limiti onesti

- Windows 10/11 x64; exe **non firmato digitalmente** (SmartScreen può avvisare).
- Backend e dashboard online sono componenti separati da configurare con le proprie
  chiavi; la dashboard linkata qui sopra è l'istanza del maintainer.
- La proiezione diretta dello schermo richiede Tailscale configurato; senza,
  resta RustDesk per il controllo remoto.
- Gli occhi leggono la struttura accessibile delle finestre: su alcune app
  (per esempio Electron/VS Code a freddo) possono volerci alcuni secondi, e il
  testo degli editor è letto fino a 2048 caratteri per volta.
- Alcuni strumenti opzionali sono binari di terzi non firmati: Windows Smart App
  Control può bloccarli su un PC pulito, e Grail lo dichiara invece di nasconderlo.
- Progetto giovane e in evoluzione: collaudo su PC pulito ancora in corso.

## 🔗 Link utili

- **Release**: https://github.com/Lorenzoa2103/Grail-Core/releases/latest
  (note v1.0.1 in [italiano](docs/release/v1.0.1-note-it.md) e
  [inglese](docs/release/v1.0.1-notes-en.md))
- **Dashboard web**: https://grail-dashboard.lorenzoa2104.workers.dev
- **Guida completa all'uso**: [GUIDA_ALL_USO.md](GUIDA_ALL_USO.md)
- **Costruire l'exe da sorgente**: [docs/BUILD_DOCKER.md](docs/BUILD_DOCKER.md)

  ```powershell
  .\scripts\build-exe.ps1
  ```
- **Componenti di terzi e licenze**: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

## 📄 Licenza

Grail è distribuito con licenza [MIT](LICENSE): puoi usarlo, modificarlo e
ridistribuirlo liberamente, mantenendo l'avviso di copyright. I componenti di
terzi restano dei rispettivi progetti e licenze.

---

<details>
<summary><strong>Documentazione tecnica</strong> — struttura della solution, build, configurazione, backend, dashboard, AgentLink, MCP e sicurezza in dettaglio</summary>

## Struttura della Solution

Solution: `Grail.slnx` (.NET 10 LTS, `Nullable` abilitato, `TreatWarningsAsErrors` attivo in `Directory.Build.props`).

- `src/Grail.App` — App desktop WPF (`net10.0-windows`, progetto di avvio).
- `src/Grail.Backend` — Backend ASP.NET Core Web API (`net10.0`, cross-platform/Docker ready per deploy su free tier).
- `src/Grail.Dashboard` — Dashboard web Angular SPA (stato PC, elenco report cifrati, diff client-side, audit log; deploy statico gratuito).
- `src/Grail.Core` — Agent Core, modelli e logica applicativa separata dalla UI (`net10.0`).
- `src/Grail.Tools` — Strumenti Windows tipizzati e validati (`net10.0-windows`).
- `src/Grail.ElevatedHelper` — Helper elevato separato (`net10.0-windows`, manifest `requireAdministrator`): unica parte che si eleva, una richiesta da lista chiusa via named pipe con ACL utente corrente, poi esce.
- `src/Grail.McpServer` — Server MCP locale (`stdio` JSON-RPC 2.0) che espone gli strumenti PC ad agente di coding con stesso registry chiuso, `PolicyEngine` senza conferme, kill switch e audit (`net10.0-windows`).
- `tests/Grail.Tests` — Test automatici xUnit (`net10.0-windows`).

## Prerequisiti

- Windows 10/11 (x64)
- .NET 10 SDK (o superiore con runtime Desktop `.NET 10`)
- Visual Studio 2022 (17.13+) o Visual Studio 2026 con workload **.NET desktop development** (opzionale se si usa la CLI `dotnet`)

## Build, Test e Avvio

```powershell
# Compilazione
dotnet build Grail.slnx

# Esecuzione test
dotnet test Grail.slnx

# Avvio dell'app WPF da CLI
dotnet run --project src/Grail.App
```

Da Visual Studio: aprire `Grail.slnx`, impostare `Grail.App` come progetto di avvio e premere `F5`.

## Configurazione chiave Gemini API (Free Tier)

La chiave API di Google AI Studio **non va mai inserita nel repository**. L'app la legge in quest'ordine di priorità:

1. **Variabile d'ambiente** `GRAIL_GEMINI_API_KEY` (processo o utente Windows). Opzionali: `GRAIL_GEMINI_MODEL` (default free tier: `gemini-3.5-flash-lite`) e `GRAIL_GEMINI_LIVE_MODEL` (default voce Live API: `gemini-2.5-flash-native-audio-latest`).
2. **DPAPI utente corrente** (`%LOCALAPPDATA%\Grail\gemini_api_key.dpapi`), salvabile direttamente dalla finestra principale dell'app tramite *Salva in DPAPI*.

Per verificare la connessione free tier:
- **Da app WPF**: avvia `Grail.App`, incolla la chiave e salva in DPAPI (oppure usa `GRAIL_GEMINI_API_KEY`), quindi clicca **Testa connessione Free Tier**.
- **Da CLI (test live opt-in)**:
  ```powershell
  $env:GRAIL_GEMINI_LIVE_TEST = "1"
  dotnet test Grail.slnx --filter OptInLiveCheck
  ```

## Storico Chat e Audit Log (SQLite)

Lo storico delle conversazioni e l'audit log delle chiamate API sono salvati localmente **fuori dal repository** in `%LOCALAPPDATA%\Grail\grail.db` (tabelle `conversations`, `chat_messages`, `api_audit_log`, `tool_audit_log`, `policy_audit_log`, `voice_session_audit_log`, `snapshot_audit_log`, `snapshot_chain_audit_log`, `report_sync_audit_log`, `mcp_audit_log`). L'audit log registra solo metadati non sensibili (timestamp UTC, operazione/strumento, modello/livello di rischio, decisione/esito, contatori di sessione vocale, metadati snapshot/diff/catena hash/sync e metadati delle chiamate MCP) — mai chiavi API, token GitHub, passphrase né contenuti, argomenti/output grezzi, percorsi utente, audio o trascrizioni.

## Strumenti Windows tipizzati e Policy Engine

- **Sola lettura (`ToolRiskLevel.ReadOnly`, nessuna shell libera)**: `get_system_status` (OS, uptime, CPU stimata, RAM, dischi), `list_processes` (top processi per RAM), `list_services` (servizi Windows), `read_event_log` (Application/System), `list_installed_apps` (registro Uninstall), `list_startup_items` (chiavi Run e cartelle Startup), `capture_system_snapshot` (snapshot JSON redatto del PC), `compare_system_snapshots` (diff redatto tra due snapshot), `verify_snapshot_chain` (verifica integrità catena hash SHA-256).
- **Azioni controllate senza conferma via `PolicyEngine`**: `start_app` (`ReversibleWrite`, allowlist chiusa senza shell: `notepad`, `calc`, `mspaint`, `explorer`, `taskmgr`, `mstsc`, `snippingtool`) e `kill_process` (`DestructiveOrAdmin`, blocca PID `<= 4`, il processo stesso e processi critici di sistema). Ogni output viene redatto da segreti e troncato prima di tornare al modello.

`PolicyEngine` applica una policy non interattiva: nessuna conferma sì/no (unica eccezione: vera ibernazione Windows `hibernate`, solo locale); restano registry chiuso, allowlist, cartelle in sola lettura, blocchi sensibili e autonomia e un `KillSwitch` globale (pulsante **Kill Switch (STOP)**, scorciatoia `Ctrl+Shift+Esc` in finestra, hotkey globale `Ctrl+Alt+K` e menu tray) che annulla le operazioni in corso e blocca nuovi turni e strumenti fino al ripristino.

## Tray Icon, Hotkey Globali e Avvio in Background Solo-Online

- **Architettura solo-online**: sul PC gira solo `Grail.App`; il backend (`Grail.Backend`) è sempre online su **Render Free** e la dashboard (`Grail.Dashboard`) su **Cloudflare Pages**. Nessun processo backend/frontend locale viene avviato sul PC.
- **System Tray**: icona in tray con stato del Backend online e menu (*Apri / Nascondi*, stato Backend online, *Stop emergenza / Ripristina Grail*, *Esci*); la chiusura della finestra minimizza in tray fino a *Esci*.
- **Hotkey globali OS-wide** (Win32 `RegisterHotKey`): `Ctrl+Alt+G` per mostrare/nascondere la finestra, `Ctrl+Alt+K` per lo Stop emergenza.
- **Avvio con Windows (opt-in utente)**: disattivato di default, attivabile/disattivabile da *Impostazioni Windows* (chiave utente `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Grail` con argomento `--background`, nessun privilegio admin) per avviare `Grail.App` in background nella tray all'accensione del PC.
- **Topbar solo-online**: mostra i 6 pallini di stato (**App**, **Backend online**, **Gemini**, **Backup GitHub**, **agente di coding**, **Muse**) con tooltip dettagliato. Gli indirizzi HTTPS pubblici (Render e Cloudflare) sono salvati senza segreti in `%LOCALAPPDATA%\Grail\online_endpoints.json`.

## Voce in entrata e uscita (Gemini Live API)

- **Attivazione esplicita**: il microfono è **sempre spento di default** e si apre solo cliccando **Avvia Voce** (cattura PCM 16 kHz mono e riproduzione PCM 24 kHz mono via Win32 `winmm`, zero NuGet esterni).
- **Indicatore visibile**: badge **MICROFONO ATTIVO** in finestra e tooltip aggiornato nella tray icon quando il microfono è in ascolto.
- **Sicurezza e Kill Switch**: la connessione WebSocket usa l'header `x-goog-api-key` (mai la chiave nell'URI); il Kill Switch interrompe immediatamente microfono, audio in uscita e sessione Live; le azioni richieste a voce passano dallo stesso `PolicyEngine` e dagli stessi blocchi degli strumenti testuali.
- **Audit privacy-first**: `voice_session_audit_log` registra solo metadati (`session_id`, inizio/fine UTC, modello, motivo chiusura, contatori chunk/tool), mai audio né trascrizioni.

## Snapshot di stato PC (JSON versionato)

- **Raccolta in sola lettura (nessuna shell libera)**: pulsante **Snapshot PC** in finestra e strumento `capture_system_snapshot` (`ReadOnly`) raccolgono hardware (CPU/RAM/GPU), build Windows, driver, app installate, servizi, interfacce di rete, dischi ed errori recenti (Event Log `Application`/`System`) tramite API native .NET/Win32/Registry.
- **Redazione prima del salvataggio**: `SnapshotRedactor` rimuove nomi utente, percorsi personali (`C:\Users\...`), seriali/product key, indirizzi MAC, segreti e IP pubblici (preservando IP privati/locali e versioni app) prima di scrivere il file JSON con `schema_version: "1.0"`.
- **Storage, hash chain SHA-256 e diff**: i file JSON sono salvati atomicamente fuori dal repo in `%LOCALAPPDATA%\Grail\snapshots\snapshot-<timestamp>-<id>.json` e concatenati in `snapshot-chain.json` tramite hash SHA-256 del contenuto (`content_sha256`) legato al `chain_hash` del report precedente (dal valore `GENESIS` 64 zeri). `SnapshotDiffEngine` confronta due snapshot riapplicando la redazione del Task 9 ed evidenziando cambiamenti rilevanti (app aggiunte/rimosse/aggiornate, servizi, driver, dischi, errori recenti, build Windows, hardware, rete); il pulsante **Diff / Integrità** e gli strumenti `compare_system_snapshots` / `verify_snapshot_chain` verificano la catena e mostrano il diff con audit solo-metadati in `snapshot_audit_log` e `snapshot_chain_audit_log`.

## Sync Cifrata dei Report (GitHub Privato — Opt-in)

- **Opt-in esplicito**: disattivata di default, attivabile/disattivabile dalla sezione **Sync Cifrata Report** in `MainWindow` configurando owner, nome repo privato dedicato (es. separato da `Grail-Core`) e branch. Nessun valore reale è hardcoded nel codice.
- **Cifratura client-side prima dell'upload**: ogni report è cifrato con **AES-256-GCM** usando una chiave dati casuale (DEK 256-bit) e nonce casuale a 12 byte per report; la DEK è avvolta (key wrapping AES-256-GCM con AAD sui metadati della catena) con una KEK derivata dalla passphrase di recovery tramite **PBKDF2-HMAC-SHA256** (600.000 iterazioni, salt 16 byte). Sul PC la KEK derivata e il fine-grained PAT GitHub (limitato a Contents R/W sul solo repo report) sono protetti in DPAPI (`%LOCALAPPDATA%\Grail\`); il recovery da un altro dispositivo funziona con la **sola passphrase**.
- **Contenuto remoto minimo e coda offline**: nel repo remoto vengono caricati solo blob cifrati (`blobs/<seq>-<hashprefix>.enc.json`) e `latest.json` con metadati minimi (versione formato, timestamp, hash catena). L'upload via GitHub Contents API (`IReportSyncTransport` astratta per estensioni future) gestisce conflitti `sha` (HTTP 409/422), retry con backoff esponenziale e coda offline persistente in `%LOCALAPPDATA%\Grail\sync\sync-queue.json` in ordine di catena senza perdere snapshot.
- **Restore e verifica**: scarica `latest.json` e l'ultimo blob, decifra in memoria con la sola passphrase, verifica tag AES-GCM e integrità della hash chain SHA-256; passphrase errata o blob manomesso falliscono chiaramente senza scrivere nulla in chiaro su disco. Ogni esito è registrato in `report_sync_audit_log` con soli metadati e redazione automatica dei token negli errori.

## Backend ASP.NET Core (Free Tier & AgentLink)

Il progetto `src/Grail.Backend` (`net10.0`, pronto per Linux/Docker) espone la Web API di ricezione report cifrati e il ponte AgentLink con Muse:

- **Health check pubblico**: `GET /health` (verifica anche la connettività SQLite, senza esporre segreti).
- **Autenticazione con API key dedicata e revocabile** (`X-Api-Key` in header, mai in query string; confronto constant-time SHA-256; fail-closed se nessuna chiave è configurata):
  - Ruolo `client` (`GRAIL_BACKEND_CLIENT_API_KEY`): upload/lettura report cifrati (`POST /api/reports`, `GET /api/reports`, `GET /api/reports/latest`, `GET /api/reports/{id}`), lettura audit (`GET /api/audit`), invio report/messaggi AgentLink (`POST /agentlink/reports`, `POST /agentlink/messages`), polling/ack indicazioni in entrata (`GET /agentlink/replies`, `POST /agentlink/replies/{id}/ack`) e revoca chiavi (`POST /api/auth/revoke`).
  - Ruolo `agentlink` (`GRAIL_BACKEND_AGENTLINK_API_KEY`): lettura inbox (`GET /agentlink/inbox`, `POST /agentlink/inbox/{id}/ack`) e invio indicazioni con scadenza, eseguite subito senza conferma locale (`POST /agentlink/replies`).
  - Rotazione e revoca: `GRAIL_BACKEND_API_KEYS` supporta chiavi multiple (`keyId:role:secret` separate da `;`), `GRAIL_BACKEND_REVOKED_KEY_IDS` revoca per ID via env var e `POST /api/auth/revoke` revoca subito a runtime in SQLite.
- **Zero report in chiaro e zero segreti**: `PayloadSecurityGuard` accetta su `POST /api/reports` solo envelope `AES-256-GCM` validi (`format_version: "1.0"`) e rifiuta (`400 Bad Request`) campi di snapshot in chiaro, chiavi Gemini (`AIza...`), token GitHub, chiavi private PEM o passphrase su qualsiasi endpoint.
- **Rate limiting e audit solo-metadati**: fixed-window rate limiter per `key_id` (`GRAIL_BACKEND_RATE_LIMIT_PERMITS`, default `60`; `GRAIL_BACKEND_RATE_LIMIT_WINDOW_SECONDS`, default `60`, risposta `429` con `Retry-After`) e tabella `backend_audit_log` con soli metadati (metodo, path, `key_id`, ruolo, status, esito e summary breve — mai chiavi grezze né payload).

### Avvio locale del backend

```powershell
$env:GRAIL_BACKEND_CLIENT_API_KEY = "<genera-chiave-casuale-client>"
$env:GRAIL_BACKEND_AGENTLINK_API_KEY = "<genera-chiave-casuale-agentlink>"
dotnet run --project src/Grail.Backend
```

### Deploy sul free tier scelto (Render — Free Web Service con Docker)

Scelta consigliata a costo **0 €** (nessuna carta richiesta, HTTPS automatico, deploy da GitHub):

1. Crea un nuovo **Web Service** su [Render](https://render.com) collegando il repository `Grail-Core` sul branch `master`.
2. Imposta **Language / Runtime** su **Docker**, **Dockerfile Path** su `src/Grail.Backend/Dockerfile`, **Docker Build Context Directory** su `.` (root del repo) e **Instance Type** su **Free**.
3. Imposta **Health Check Path** su `/health`.
4. Nella sezione **Environment Variables** di Render aggiungi (usando chiavi casuali lunghe generate localmente, **mai** salvate nel repo):
   - `GRAIL_BACKEND_CLIENT_API_KEY` = `<chiave-casuale-client>`
   - `GRAIL_BACKEND_AGENTLINK_API_KEY` = `<chiave-casuale-agentlink>`
   - `GRAIL_BACKEND_DB_PATH` = `/tmp/grail-backend.db` (opzionale, già default nel Dockerfile)
   - `GRAIL_BACKEND_RATE_LIMIT_PERMITS` = `60` (opzionale)
   - `GRAIL_BACKEND_RATE_LIMIT_WINDOW_SECONDS` = `60` (opzionale)
   - `GRAIL_BACKEND_REVOKED_KEY_IDS` = *(vuoto; aggiungi uno o più `key_id` separati da virgola per revocare una chiave via redeploy)*
   - `GRAIL_BACKEND_CORS_ALLOWED_ORIGINS` = *(facoltativa: dashboard Cloudflare HTTPS `*.workers.dev`/`*.pages.dev` autorizzata di default, anche da telefono; imposta origini HTTPS esatte solo per domini personalizzati. In Development `http://localhost:4200` è abilitato di default)*
5. Avvia il deploy e verifica `GET https://<tuo-servizio>.onrender.com/health` (`200 OK`, `"status": "healthy"`).

> **Nota sul free tier Render**: il filesystem `/tmp` del piano Free è effimero (si azzera a ogni redeploy/sleep). La persistenza a lungo termine dei report cifrati resta garantita dal repo GitHub privato del Task 11, mentre il backend funge da gateway API, coda AgentLink e vista di stato; in seguito potrà essere collegato a uno storage persistente esterno senza cambiare gli endpoint.

## Dashboard Angular (Stato PC, Report, Diff, Audit)

Il progetto `src/Grail.Dashboard` è una SPA Angular statica che consuma le API del backend senza mai includere segreti nel bundle o nel repo:

- **Credenziali solo a runtime**: URL backend e API key ruolo `client` (`X-Api-Key`, sempre in header e mai in query string) sono inseriti dall'utente a runtime e conservati solo in memoria (o opzionalmente in `sessionStorage`, mai `localStorage`), con pulsante **Disconnetti** che ripulisce tutto.
- **Zero report in chiaro dal backend**: il backend restituisce solo envelope `AES-256-GCM` (`GET /api/reports`, `GET /api/reports/latest`, `GET /api/reports/{id}`); la decifratura (`PBKDF2-HMAC-SHA256` + `AES-256-GCM` + verifica `SHA-256` e hash chain) e il **Diff** tra snapshot avvengono interamente nel browser via Web Crypto API con passphrase tenuta solo in memoria.
- **Gestione errori chiara**: distingue e mostra chiaramente `401` (chiave mancante/non valida/revocata), `403` (ruolo errato, es. `agentlink` invece di `client`), `429` con attesa `Retry-After` ed errori di rete/CORS.

### Avvio locale della dashboard

```powershell
cd src/Grail.Dashboard
npm ci
npm start
# Test e build di produzione:
npm test -- --watch=false
npm run build -- --configuration production
```

Apri `http://localhost:4200` (con il backend locale avviato in `Development`, CORS su `http://localhost:4200` è già attivo).

### Deploy statico gratuito (0 €)

1. **Render Static Site** (o **Cloudflare Pages**): collega `Grail-Core` (`master`), imposta Root Directory `src/Grail.Dashboard`, Build Command `npm ci && npm run build -- --configuration production`, Publish Directory `dist/grail-dashboard/browser`.
2. Su Render Static Site aggiungi la rewrite rule SPA `/*` -> `/index.html` (`Rewrite`) così i refresh su `/reports`, `/diff`, `/audit` funzionano.
3. Se la dashboard è su Cloudflare (`*.workers.dev`/`*.pages.dev`) non serve altro per il CORS; per un dominio personalizzato aggiungi la sua origine HTTPS esatta in `GRAIL_BACKEND_CORS_ALLOWED_ORIGINS` del backend su Render.

## Ponte AgentLink con Muse (Task 15 — Opt-in)

L'app WPF include l'expander **Ponte AgentLink — Muse (Opt-in, solo polling in uscita)** (disattivato di default) per comunicare con il backend ASP.NET Core del Task 12:

- **Chiave dedicata e revocabile**: salvata cifrata in DPAPI (`%LOCALAPPDATA%\Grail\agentlink_api_key.dpapi`, oppure sovrascrivibile con `GRAIL_AGENTLINK_API_KEY`), separata dalla chiave Gemini e dal token GitHub, con pulsante **Revoca Chiave** (`POST /api/auth/revoke` + rimozione locale DPAPI).
- **Guardia in uscita lato client (`AgentLinkOutboundGuard`)**: invia al backend solo envelope `AES-256-GCM` (`POST /api/reports`) o metadati/riepiloghi redatti (`POST /agentlink/reports`, `POST /agentlink/messages`). Blocca prima di qualsiasi chiamata HTTP snapshot in chiaro, chiavi Gemini (`AIza...`), token GitHub, passphrase, chiavi private e segreti locali attivi.
- **Polling solo in uscita**: nessuna porta in ascolto sul PC. L'app esegue `GET /agentlink/replies` solo su richiesta o con timer opt-in, filtra localmente i messaggi scaduti (`expires_utc`) e invia ack (`POST /agentlink/replies/{id}/ack` con esito `acknowledged`, `executed` o `rejected`).
- **Indicazioni in entrata eseguite da sole**: comandi e indicazioni Muse vengono applicati automaticamente al polling, senza pulsante Applica né conferma locale, passando da `PolicyEngine` non interattivo, `KillSwitch`, allowlist e framing `[AGENTLINK_UNTRUSTED_DATA]` verso chat/tool registry. La vera ibernazione Windows da remoto viene respinta.
- **Audit locale solo metadati**: tabella SQLite `agentlink_audit_log` senza mai chiavi, contenuti dei messaggi o testi delle indicazioni.

## Server MCP per agente di coding (solo locale via `stdio`)

Il progetto `src/Grail.McpServer` espone gli stessi 11 strumenti tipizzati di `ToolsCatalog.CreateDefaultRegistry(snapshotService)` a client MCP locali come **agente di coding** tramite **JSON-RPC 2.0 su `stdio`** (nessuna porta TCP/HTTP in ascolto, mai esposto in rete; diagnostica esclusivamente su `stderr`).

### Garanzie di sicurezza (nessuna scorciatoia per il client MCP)

- **Stesso registry chiuso**: solo gli strumenti tipizzati registrati (nessuna shell libera; chiamate fuori registry bloccate con `DeniedToolNotAllowed`).
- **Stesso `PolicyEngine` senza conferme**: gli strumenti eseguono subito; in modalità `--read-only` (o `GRAIL_MCP_CONFIRMATION_MODE=deny` legacy) il server blocca ogni azione non `ReadOnly`. `hibernate` via MCP viene negato.
- **Kill switch globale condiviso**: attivare il Kill Switch nell'app WPF (pulsante, `Ctrl+Shift+Esc`, `Ctrl+Alt+K` o tray) scrive il marker locale `%LOCALAPPDATA%\Grail\kill_switch.engaged` (fuori dal repo) e blocca immediatamente anche tutte le chiamate MCP fino al ripristino.
- **Redazione e troncamento identici al function calling**: ogni output e messaggio di errore passa da `ToolOutputSanitizer.Sanitize` (redazione segreti/chiavi/token e troncamento a 4000 caratteri).
- **Audit solo metadati**: ogni chiamata JSON-RPC (`initialize`, `ping`, `tools/list`, `tools/call`, errori) viene registrata in SQLite (`mcp_audit_log`, più `policy_audit_log` e `tool_audit_log` per ogni tool) con soli metadati (mai payload, argomenti, output o segreti).

### Collegamento ad agente di coding (senza credenziali nel file)

1. Compila il server in Release:
   ```powershell
   dotnet build src/Grail.McpServer/Grail.McpServer.csproj -c Release
   ```
2. Aggiungi il server nella configurazione MCP locale di agente di coding (es. `~/.gemini/antigravity/mcp_config.json`), sostituendo `<PERCORSO_REPO>` con il percorso locale del repository (nessuna chiave API o segreto necessario nella configurazione):
   ```json
   {
     "mcpServers": {
       "grail": {
         "command": "<PERCORSO_REPO>\\src\\Grail.McpServer\\bin\\Release\\net10.0-windows\\Grail.McpServer.exe",
         "args": ["--stdio"]
       }
     }
   }
   ```
   Per forzare la modalità solo lettura (blocca `start_app` e `kill_process`), usa `"args": ["--stdio", "--read-only"]`.

## Ponte Antigravity: Muse coordinatore da remoto (Task 70)

La chat Grail non richiama più AGY (percorso lento rimosso, niente fallback). Con PC acceso e Grail aperto, Muse da remoto coordina Antigravity CLI tramite il ponte Grail: comandi remoti tipizzati `antigravity_prompt`, `antigravity_continue`, `antigravity_status`, `antigravity_events`, `antigravity_stop` (AgentLink e Tailscale diretto, stessa policy/audit esistenti), CLI ufficiale headless `agy -p --output-format stream-json` con eventi NDJSON, `conversation_id` per la continuazione, `--mode plan|accept-edits`, `--print-timeout`, stop con kill albero processi. La scheda **Ponte Antigravity** mostra installato/autenticato/ultima sessione. Decisioni e merge restano al maintainer.

- **Opt-in e allowlist esplicita (fail-closed)**: disattivata di default (`%LOCALAPPDATA%\Grail\antigravity_cli_config.json`). Richiede percorso assoluto esplicito del binario `agy.exe`/`agy` (nessuna risoluzione via `PATH`, shell `cmd`/`powershell`/`pwsh`/`bash` esplicitamente vietate) e elenco esplicito delle cartelle di progetto consentite.
- **Confine stretto del progetto**: nessun lavoro fuori dai workspace in allowlist; blocco traversal (`..`), sottocartelle assolute e symlink/junction che puntano fuori dal progetto.
- **Nessuna shell libera**: esecuzione diretta con `UseShellExecute = false` e argomenti passati esclusivamente tramite `ProcessStartInfo.ArgumentList` (`-p <prompt> --output-format stream-json --add-dir <dir> --mode <plan|accept-edits> --print-timeout <s>s [--conversation <id>|--continue]`).
- **Policy esistente**: prompt/continuazione sono `DestructiveOrAdmin` e passano da `PolicyEngine` senza conferma locale (Task 71: esecuzione immediata entro kill switch e allowlist); stato/eventi sono sola lettura, stop immediato. Nessun tool Antigravity nel registry chat/voce/MCP.
- **Timeout + Kill Switch globale**: timeout configurabile (`5..600s`, default `120s`) e Kill Switch globale (in-process + `SharedKillSwitchState` cross-process) terminano immediatamente l'intero albero processi (`Process.Kill(entireProcessTree: true)`).
- **Output e audit sicuri**: stdout/stderr catturati in modo limitato, redatti (`SecretRedactor` + `ToolOutputSanitizer` + PEM) e troncati; tabella SQLite `antigravity_cli_audit_log` con soli metadati (mai prompt, output, percorsi utente completi o segreti).

## Impostazioni Windows reversibili con undo (Task 17)

Gestione sicura e reversibile di una lista chiusa di impostazioni utente corrente (`HKCU`, nessun privilegio admin, nessuna shell e nessun accesso libero al registro) dall'app WPF (expander **Impostazioni Windows reversibili**) e tramite gli strumenti `list_windows_settings` (`ReadOnly`), `set_windows_setting` (`ReversibleWrite`) e `undo_windows_setting` (`ReversibleWrite`):

- **Lista chiusa tipizzata**: `apps_theme`, `system_theme`, `transparency_effects`, `file_extensions`, `hidden_files`, `taskbar_alignment`, `toast_notifications`, ciascuna con valori ammessi espliciti e controllo del tipo `DWORD` esistente.
- **Backup preventivo e undo esplicito**: prima di ogni scrittura il valore precedente (o la sua assenza) viene salvato in SQLite (`settings_change_journal`, stato `Pending` → `Applied`); l'undo ripristina il valore esatto (o rimuove la chiave se assente) e rifiuta di sovrascrivere se rileva modifiche esterne (`BlockedConflict`).
- **PolicyEngine, Kill Switch e audit**: nessuna conferma: modifiche e undo immediati via `PolicyEngine`, rispetto del Kill Switch globale (in-process e `SharedKillSwitchState` cross-process) e audit solo-metadati in `settings_audit_log` (mai valori o percorsi del registro).

## Helper elevato separato (Task 18)

Operazioni amministrative da lista chiusa tramite processo separato `Grail.ElevatedHelper.exe`: l'app/agente non gira mai come admin, solo l'helper si eleva (richiesta UAC) per una singola richiesta e poi si chiude. Dall'app WPF (expander **Helper elevato**) o dallo strumento `elevated_helper` (`DestructiveOrAdmin`):

- **Lista chiusa**: stato e riavvio di pochi servizi Windows non critici (Spooler di stampa, Windows Search, Windows Update, BITS, Client DNS) e svuotamento cache DNS. Nessuna shell, nessun servizio arbitrario, nessun percorso o parametro libero.
- **Solo elevazione Windows**: nessuna conferma Grail; resta l'approvazione UAC di Windows. Kill switch rispettato.
- **Named pipe con ACL**: pipe per-richiesta con DACL ristretta al SID dell'utente corrente e rifiuto client remoti; l'helper valida la richiesta come input non fidato (schema chiuso, limite 8 KB, operazioni e servizi solo da allowlist).
- **Timeout e audit**: timeout con terminazione dell'helper, audit soli metadati lato app (`elevated_audit_log` in SQLite) e lato helper (`%LOCALAPPDATA%\Grail\elevated_helper_audit.log`).
- **Build**: l'eseguibile helper deve trovarsi accanto all'app (`Grail.ElevatedHelper.exe` nella stessa cartella di output) perché il trasporto lo cerca lì.

## UI Automation e fallback Computer Use (Task 19)

Strumenti tipizzati per leggere e interagire con finestre e controlli di altre applicazioni Windows tramite API native UI Automation (`System.Windows.Automation`, zero NuGet aggiuntivi):

- **Lettura libera (`ReadOnly`)**: `ui_list_windows` (elenco finestre aperte con filtri opzionali) e `ui_get_window_controls` (albero controlli con profondità/nodi limitati). I contenuti letti sono sempre trattati come dati non fidati, redatti (`ToolOutputSanitizer`), troncati, e i campi password (`IsPassword`) non vengono mai letti (`[PASSWORD_REDACTED]`).
- **Interazioni mirate (`ReversibleWrite`, nessuna conferma)**: `ui_click_control` (`InvokePattern` / `TogglePattern` / `SelectionItemPattern`) e `ui_set_control_text` (`ValuePattern`, bloccato su campi password). Accettano **solo selettori stabili** (`automation_id` oppure `control_type` + `name`, rifiutando selettori deboli/ambigui e senza mai usare coordinate cieche).
- **Protezione anti-auto-approvazione**: ogni azione di modifica e fallback blocca l'interazione su finestre appartenenti al processo `Grail.App` stesso.
- **Fallback Computer Use (`DestructiveOrAdmin`, mai di default)**: solo `ui_computer_use_fallback` (`click_at` con coordinate relative vincolate ai bordi della finestra target o `type_text`), con motivazione esplicita e nessuna conferma. Task 76: nessuno screenshot degli occhi/tool e nessun fallback immagine.
- **Occhi (Task 76)**: agent-desktop di Vercel Labs (Apache-2.0, ~29k stelle) incluso come binario nativo in `agent-desktop/` accanto all'exe, chiamato in locale in modo invisibile (niente account/Node/setup utente; binario non firmato, Smart App Control può bloccarlo su Windows 11 pulito e Grail lo dichiara). Legge l'albero di accessibilità Windows: app, controlli e testo editor/documento (max 2048 caratteri per lettura, limite dichiarato con i numeri; Electron/VS Code a freddo può richiedere 10–25 s di assestamento). La proiezione dashboard via Tailscale e RustDesk non sono gli occhi e restano separate.
- **Kill switch e audit**: kill switch in-process e cross-process rispettato sempre; audit SQLite `ui_automation_audit_log` con soli metadati (mai titoli, testo digitato o segreti).

</details>
