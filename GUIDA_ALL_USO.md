# Guida all'uso — Grail

Guida pratica allo stato attuale del progetto (Task 1–19 completati su `master`, Fase 5 chiusa;
Task 20: rinomina completa dell'app in **Grail** con taglio netto, nessuna compatibilità con il vecchio nome).
Tre pezzi: **app desktop WPF** (`Grail.App`), **backend ASP.NET Core** (`Grail.Backend`),
**dashboard Angular** (`Grail.Dashboard`). Il repository GitHub resta `Grail-Core`.

Regola generale di sicurezza, valida ovunque: il modello propone, il codice decide.
Strumenti tipizzati da lista chiusa, policy engine fail-closed, conferma locale per le
azioni rischiose, kill switch sempre disponibile, audit con soli metadati. Nessun
segreto nel repo: chiavi in variabili d'ambiente o DPAPI, mai in chat o nei log.

---

## 1. Prerequisiti

- Windows con .NET 10 SDK (per app, backend e test).
- Node.js LTS per la dashboard: `winget install OpenJS.NodeJS.LTS`, poi riapri
  PowerShell e verifica `node --version` e `npm --version`.
  Se PowerShell blocca `npm.ps1` (policy di esecuzione): usa `npm.cmd`, oppure una
  volta sola `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`.
- Una chiave Gemini API (free tier) da Google AI Studio.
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

1. Apri la sezione di configurazione chiave Gemini.
2. Incolla la chiave API e salva: finisce protetta con DPAPI in
   `%LOCALAPPDATA%\Grail\`, mai nel repo. In alternativa variabile
   d'ambiente `GRAIL_GEMINI_API_KEY`.
3. Usa il test di connessione: deve rispondere ok col modello free tier di default
   (sovrascrivibile con `GRAIL_GEMINI_MODEL`).

### UI e funzionalità

- **Chat**: conversazione testuale con Gemini, storico in SQLite locale. Il modello
  può chiamare strumenti tipizzati (stato sistema, processi, servizi, app installate,
  startup, Event Log, snapshot, diff, verifica hash chain): letture libere, azioni
  rischiose solo dopo tua conferma in finestra modale con default "No".
- **Avvio app / kill processo**: `start_app` solo da allowlist chiusa (notepad, calc,
  mspaint, explorer, taskmgr, mstsc, snippingtool) con conferma; `kill_process` con
  conferma e protezioni su processi critici e di sistema.
- **Kill Switch**: pulsante in UI e hotkey globale `Ctrl+Alt+K`. Blocca subito ogni
  strumento, anche MCP e Antigravity CLI (stato condiviso tra processi). Ripristino
  solo esplicito.
- **Tray e hotkey**: `Ctrl+Alt+G` mostra/nasconde la finestra; menu tray con
  Apri/Nascondi, stato sintetico Backend/Frontend, Kill Switch/Ripristina, Esci.
  Avvio con Windows opt-in da impostazioni (chiave Run utente `HKCU`, reversibile;
  con `--background` parte direttamente in tray).
- **Servizi in Background — Backend + Frontend sempre attivi (opt-in)**:
  topbar in alto con pallini rosso/verde per **App**, **Backend** e **Frontend** +
  expander **Servizi in Background** (disattivo di default). Quando attivo (e con
  *Avvia automaticamente con Windows* attivo), all'accensione del PC partono tutti e tre
  senza privilegi admin, con riavvio automatico in caso di crash (backoff esponenziale e
  limite crash consecutivi). Porte locali configurabili su loopback `127.0.0.1`
  (default: **Backend `5080`**, **Frontend `4200`**). Nessuna chiave o segreto viene
  passato nei comandi di avvio (le chiavi backend restano nelle variabili d'ambiente
  utente). Kill Switch e *Esci* dalla tray chiudono in modo pulito tutti i processi figli.
- **Email informativa all'accensione PC (opt-in)**: expander dedicato nell'app.
  Quando attivo (insieme ad *Avvia automaticamente con Windows*), invia un'email
  informativa con il link HTTPS della dashboard Cloudflare Pages **solo all'avvio
  automatico col PC (`--background`)**, al massimo una volta per accensione (mai
  all'apertura manuale dell'app). Usa SMTP con TLS/STARTTLS (es. `smtp.gmail.com:587`
  con App Password Google): nessuna password in chiaro, salvata solo in DPAPI o
  variabile d'ambiente `GRAIL_STARTUP_EMAIL_SMTP_PASSWORD`. Pulsante *Invia email di
  test* per verificare la configurazione. Vedi sezione 5.2.
- **Voce (Gemini Live)**: pulsante Avvia/Ferma Voce esplicito, badge visibile
  **MICROFONO ATTIVO** quando il microfono è aperto. Gli strumenti vocali passano
  dalle stesse policy e conferme della chat. Modello sovrascrivibile con
  `GRAIL_GEMINI_LIVE_MODEL`.
- **Snapshot PC**: genera un report JSON versionato e redatto (hardware, build
  Windows, driver, app, servizi, rete, dischi, errori recenti; niente username,
  seriali, MAC, IP pubblici) in `%LOCALAPPDATA%\Grail\snapshots\`.
- **Diff / Integrità**: confronta due snapshot (app aggiunte/rimosse/aggiornate,
  servizi, driver, dischi, errori) e verifica la hash chain SHA-256 dei report.
- **Sync cifrata (opt-in)**: expander dedicato. Attiva l'opt-in, imposta owner/repo/
  branch del repo report, incolla token fine-grained e passphrase di recovery,
  **Salva**, poi **Snapshot PC** e **Sincronizza ora**. Sul repo finiscono solo blob
  cifrati AES-256-GCM; **Verifica / Ripristina ultimo** decifra in memoria con la
  sola passphrase e controlla integrità e hash chain. Senza snapshot locale la sync
  resta vuota: genera prima lo snapshot.
- **Ponte AgentLink (opt-in)**: vedi sezione 4.
- **Antigravity CLI `agy` (opt-in)**: expander dedicato, allowlist vuote di default:
  devi indicare eseguibile e workspace consentiti. Ogni avvio richiede conferma
  locale, timeout con kill dell'albero processi, output redatto.
- **Impostazioni Windows reversibili**: lista chiusa di
  impostazioni HKCU (tema app/sistema, trasparenza, estensioni file, file nascosti,
  allineamento taskbar, notifiche toast), valore precedente salvato prima della
  modifica, undo esplicito, conferma per modifica e undo.
- **Helper elevato separato**: `Grail.ElevatedHelper.exe` si eleva via UAC solo per una
  singola operazione da lista chiusa (stato/riavvio servizi non critici e flush DNS) via
  named pipe con ACL utente corrente, poi esce. L'app principale non gira mai come admin.
- **UI Automation e fallback Computer Use**: lettura libera redatta di finestre/controlli,
  click/testo con selettori stabili e conferma; screenshot/click coordinate solo come
  fallback esplicito con conferma e motivazione.

## 3. Backend ASP.NET Core

Canale per report cifrati e AgentLink. Non riceve mai report in chiaro, chiave
Gemini, passphrase o token: una guardia rifiuta payload con dati in chiaro o segreti.

### Avvio locale

In un terminale dedicato (resta in esecuzione):

```powershell
cd src\Grail.Backend
$env:GRAIL_BACKEND_CLIENT_API_KEY="una-chiave-lunga-client"
$env:GRAIL_BACKEND_AGENTLINK_API_KEY="una-chiave-lunga-agentlink-diversa"
dotnet run --urls http://localhost:5080
```

Deve comparire `Now listening on: http://localhost:5080`. Il warning sul certificato
di sviluppo è normale in locale; forzando `--urls http://...` lo salti.

### Chiavi e ruoli

Le chiavi le inventi tu, lunghe e casuali, solo da variabili d'ambiente del processo
(o del provider in deploy), mai nel repo:

- `GRAIL_BACKEND_CLIENT_API_KEY` — ruolo client: dashboard, invio/lettura report cifrati.
- `GRAIL_BACKEND_AGENTLINK_API_KEY` — ruolo agentlink: ponte AgentLink dell'app.
- Le due chiavi devono essere **diverse**: usare la chiave client sul ponte dà 403
  (ruolo errato), e viceversa.
- Revoca: `POST /api/auth/revoke` o pulsante Revoca nell'app. La revoca è persistita
  nel database SQLite del backend: una chiave revocata resta rifiutata (401) anche
  se la reinserisci identica. In quel caso cambia valore alla chiave ovunque.
- Rate limiting per chiave: oltre soglia risponde 429 con `Retry-After`.

Endpoint principali: `GET /health` (pubblico), `POST/GET /api/reports`,
`GET /api/reports/latest`, `GET /api/reports/{id}` (solo envelope cifrato),
`GET /api/audit`, endpoint `/agentlink/*` per report redatti, messaggi, inbox e
risposte con scadenza e ack.

Deploy gratuito previsto: Render Free Web Service con Dockerfile incluso e chiavi
da variabili d'ambiente del provider. Attenzione: su Render Free il disco è
effimero e SQLite si azzera ai redeploy; la fonte durevole dei report resta il repo
`Grail-Reports` della sync cifrata.

## 4. Ponte AgentLink nell'app

Collega l'app al backend: report e riepiloghi redatti in uscita, indicazioni in
entrata trattate come dati non fidati e mai eseguite senza policy e conferma locale.
Solo polling in uscita dall'app, nessuna porta in ascolto sul PC.

1. Backend avviato con entrambe le chiavi (sezione 3).
2. Nell'app apri l'expander **Ponte AgentLink — Adolf Muser**, attiva l'opt-in.
3. URL backend: `http://localhost:5080`. Device ID: a piacere, es. `pc-lorenzo`.
4. Campo chiave: lo stesso valore di `GRAIL_BACKEND_AGENTLINK_API_KEY`, carattere per
   carattere. **Salva**: finisce in DPAPI.
5. Prova **Invia riepilogo redatto** o il polling manuale. Le indicazioni ricevute
   compaiono in lista con pulsanti **Applica (Policy)** e **Ack / Ignora**.

Errori tipici: **403** = chiave client al posto di quella AgentLink o backend senza
`GRAIL_BACKEND_AGENTLINK_API_KEY`; **401 chiave revocata** = quel valore è stato revocato
prima, cambialo nel backend e nell'app.

## 5. Dashboard Angular

Frontend web del backend (non dell'app desktop): stato PC, elenco report cifrati,
diff con decifratura client-side, audit. Nessun segreto nel bundle: API key inserita
a runtime, tenuta in memoria o `sessionStorage`, mai `localStorage`; passphrase solo
in memoria.

### Avvio locale

Backend acceso (sezione 3), poi in un secondo terminale:

```powershell
cd src\Grail.Dashboard
npm install
npm start
```

Apri `http://localhost:4200`, inserisci URL backend `http://localhost:5080` e la
chiave **client** (`GRAIL_BACKEND_CLIENT_API_KEY`). La passphrase di recovery serve solo
quando decifri un report nella vista diff: la decifratura avviene nel browser
(Web Crypto, PBKDF2 + AES-256-GCM) con verifica hash chain, il backend non vede
mai il chiaro.

Viste: **Stato** (health e ultimo report), **Report** (elenco envelope cifrati),
**Diff** (confronto tra due report decifrati localmente), **Audit** (metadati delle
operazioni). Errori mostrati in chiaro: 401 chiave mancante/invalida/revocata, 403
ruolo errato, 429 con tempo di attesa, rete/CORS.

Deploy statico gratuito scelto: **Cloudflare Pages** (frontend) + **Render Free**
(backend). Vedi le istruzioni passo passo nella sezione 5.1 qui sotto.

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
   - `GRAIL_BACKEND_CORS_ALLOWED_ORIGINS` = (la compilerai al punto C appena hai il dominio Pages; finché è vuota il backend in produzione è **fail-closed** e blocca ogni origine browser).
4. Avvia il deploy e annota l'URL pubblico del backend (es. `https://grail-backend.onrender.com`). Verifica `https://<tuo-backend>.onrender.com/health`.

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

#### Parte C — Restringi il CORS sul backend al solo dominio Pages
1. Torna su Render → **Environment Variables** del backend.
2. Imposta `GRAIL_BACKEND_CORS_ALLOWED_ORIGINS` = `https://<tuo-progetto>.pages.dev` (solo HTTPS esatto, niente `*`, niente path).
3. Salva e riavvia il servizio Render.
4. Apri `https://<tuo-progetto>.pages.dev` dal browser o telefono: il campo **Backend URL** è già compilato; inserisci la `GRAIL_BACKEND_CLIENT_API_KEY` una sola volta (ricordata in `sessionStorage` per la sessione del browser, mai in GET/URL e mai nel bundle) e clicca **Connetti**.

### 5.2 Email informativa all'accensione del PC (opt-in)

Per ricevere un'email con il link della dashboard a ogni accensione del PC (e **solo** all'avvio automatico con Windows, non quando apri Grail manualmente):

1. **Prepara una App Password SMTP** (esempio con Gmail — nessuna password principale dell'account):
   - Vai su Account Google → **Sicurezza** → attiva la **Verifica in 2 passaggi** (se non già attiva) → **Password per le app**.
   - Crea una nuova password chiamata `Grail PC` e copia il codice di 16 caratteri.
2. **Configura in `Grail.App`**:
   - Apri l'expander **Email Informativa all'Accensione PC (Dashboard Cloudflare Pages — Opt-in)**.
   - Attiva la spunta di opt-in.
   - Compila **Email destinatario**, **Link Dashboard HTTPS** (`https://<tuo-progetto>.pages.dev`, senza chiavi o parametri), **Host SMTP** (`smtp.gmail.com`), **Porta** (`587`, TLS/STARTTLS sempre forzato) e **Utente SMTP** (la tua email).
   - Incolla la App Password nel campo password e clicca **Salva impostazioni email** (viene cifrata in DPAPI per l'utente corrente in `%LOCALAPPDATA%\Grail\startup_email_password.dpapi`; in alternativa puoi usare la variabile d'ambiente `GRAIL_STARTUP_EMAIL_SMTP_PASSWORD`).
3. Clicca **Invia email di test** per verificare l'invio immediato.
4. Assicurati che sia attiva anche la spunta **Avvia automaticamente con Windows** (con `--background`): alla prossima accensione del PC riceverai l'email informativa (al massimo una per accensione, auditata solo con metadati in SQLite).

## 6. Server MCP per Antigravity

Espone gli strumenti PC ad Antigravity in locale: trasporto solo stdio JSON-RPC,
nessuna porta di rete. Stesso registry chiuso, policy, conferme (finestra modale
con default No) e kill switch condiviso con l'app. Modalità `--read-only` per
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
- **Backend: non compare "Now listening"** — riparti con
  `dotnet run --urls http://localhost:5080`.
- **AgentLink 403** — chiave client al posto di quella AgentLink.
- **AgentLink 401 revocata** — cambia valore alla chiave in backend e app.
- **Sync: 0 in coda, nessuno snapshot** — genera prima **Snapshot PC**, poi
  **Sincronizza ora**, infine **Verifica / Ripristina**.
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
3. **Configurazione MCP Antigravity** (se usata): aggiorna `~/.gemini/antigravity/mcp_config.json`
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
   e **Verifica / Ripristina ultimo**.
4. **Backend + Ponte AgentLink + Dashboard (opzionale)**:
   - Avvia il backend con `GRAIL_BACKEND_CLIENT_API_KEY` e `GRAIL_BACKEND_AGENTLINK_API_KEY`:
     ```powershell
     cd src\Grail.Backend
     $env:GRAIL_BACKEND_CLIENT_API_KEY="<nuova-chiave-client>"
     $env:GRAIL_BACKEND_AGENTLINK_API_KEY="<nuova-chiave-agentlink>"
     dotnet run --urls http://localhost:5080
     ```
   - Nell'app apri **Ponte AgentLink**, attiva l'opt-in, inserisci URL, Device ID e la
     nuova `GRAIL_BACKEND_AGENTLINK_API_KEY`, poi **Salva**.
   - Avvia la dashboard da `src\Grail.Dashboard` (`npm ci && npm start`) e connettiti con
     la nuova `GRAIL_BACKEND_CLIENT_API_KEY`.
5. **Avvio automatico (opzionale)**: se lo desideri, riattiva la spunta *Avvia con Windows*
   nell'app (creerà la nuova voce `HKCU\...\Run\Grail`).
