# Guida all'uso — GeminiForWindows

Guida pratica allo stato attuale del progetto (Task 1–16 su `master`, Fase 4 chiusa;
Task 17 impostazioni reversibili approvato in review, in attesa di merge).
Tre pezzi: **app desktop WPF** (l'assistente sul PC), **backend ASP.NET Core** (canale
report/AgentLink), **dashboard Angular** (frontend web del backend).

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

Da Visual Studio: apri la solution e F5 sul progetto `GeminiForWindows.App`.
Da terminale, dalla root del repo:

```powershell
dotnet run --project src\GeminiForWindows.App
```

Attenzione: la **X minimizza in tray**, non chiude il processo (hotkey, kill switch
e sync restano attivi). Per chiudere davvero: icona tray vicino all'orologio, tasto
destro, **Esci**. Se un rebuild fallisce con "file locked by GeminiForWindows.App",
l'app è ancora viva in tray: chiudila da lì o con
`Get-Process GeminiForWindows.App | Stop-Process`.

### Prima configurazione

1. Apri la sezione di configurazione chiave Gemini.
2. Incolla la chiave API e salva: finisce protetta con DPAPI in
   `%LOCALAPPDATA%\GeminiForWindows\`, mai nel repo. In alternativa variabile
   d'ambiente `GEMINI_API_KEY`.
3. Usa il test di connessione: deve rispondere ok col modello free tier di default
   (sovrascrivibile con `GEMINI_MODEL`).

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
  Apri/Nascondi, Kill Switch/Ripristina, Esci. Avvio con Windows opt-in da
  impostazioni (chiave Run HKCU, reversibile).
- **Voce (Gemini Live)**: pulsante Avvia/Ferma Voce esplicito, badge visibile
  **MICROFONO ATTIVO** quando il microfono è aperto. Gli strumenti vocali passano
  dalle stesse policy e conferme della chat. Modello sovrascrivibile con
  `GEMINI_LIVE_MODEL`.
- **Snapshot PC**: genera un report JSON versionato e redatto (hardware, build
  Windows, driver, app, servizi, rete, dischi, errori recenti; niente username,
  seriali, MAC, IP pubblici) in `%LOCALAPPDATA%\GeminiForWindows\snapshots\`.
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
- **Impostazioni Windows reversibili** (Task 17, dopo il merge): lista chiusa di
  impostazioni HKCU (tema app/sistema, trasparenza, estensioni file, file nascosti,
  allineamento taskbar, notifiche toast), valore precedente salvato prima della
  modifica, undo esplicito, conferma per modifica e undo.

## 3. Backend ASP.NET Core

Canale per report cifrati e AgentLink. Non riceve mai report in chiaro, chiave
Gemini, passphrase o token: una guardia rifiuta payload con dati in chiaro o segreti.

### Avvio locale

In un terminale dedicato (resta in esecuzione):

```powershell
cd src\GeminiForWindows.Backend
$env:BACKEND_CLIENT_API_KEY="una-chiave-lunga-client"
$env:BACKEND_AGENTLINK_API_KEY="una-chiave-lunga-agentlink-diversa"
dotnet run --urls http://localhost:5080
```

Deve comparire `Now listening on: http://localhost:5080`. Il warning sul certificato
di sviluppo è normale in locale; forzando `--urls http://...` lo salti.

### Chiavi e ruoli

Le chiavi le inventi tu, lunghe e casuali, solo da variabili d'ambiente del processo
(o del provider in deploy), mai nel repo:

- `BACKEND_CLIENT_API_KEY` — ruolo client: dashboard, invio/lettura report cifrati.
- `BACKEND_AGENTLINK_API_KEY` — ruolo agentlink: ponte AgentLink dell'app.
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
4. Campo chiave: lo stesso valore di `BACKEND_AGENTLINK_API_KEY`, carattere per
   carattere. **Salva**: finisce in DPAPI.
5. Prova **Invia riepilogo redatto** o il polling manuale. Le indicazioni ricevute
   compaiono in lista con pulsanti **Applica (Policy)** e **Ack / Ignora**.

Errori tipici: **403** = chiave client al posto di quella AgentLink o backend senza
`BACKEND_AGENTLINK_API_KEY`; **401 chiave revocata** = quel valore è stato revocato
prima, cambialo nel backend e nell'app.

## 5. Dashboard Angular

Frontend web del backend (non dell'app desktop): stato PC, elenco report cifrati,
diff con decifratura client-side, audit. Nessun segreto nel bundle: API key inserita
a runtime, tenuta in memoria o `sessionStorage`, mai `localStorage`; passphrase solo
in memoria.

### Avvio locale

Backend acceso (sezione 3), poi in un secondo terminale:

```powershell
cd src\GeminiForWindows.Dashboard
npm install
npm start
```

Apri `http://localhost:4200`, inserisci URL backend `http://localhost:5080` e la
chiave **client** (`BACKEND_CLIENT_API_KEY`). La passphrase di recovery serve solo
quando decifri un report nella vista diff: la decifratura avviene nel browser
(Web Crypto, PBKDF2 + AES-256-GCM) con verifica hash chain, il backend non vede
mai il chiaro.

Viste: **Stato** (health e ultimo report), **Report** (elenco envelope cifrati),
**Diff** (confronto tra due report decifrati localmente), **Audit** (metadati delle
operazioni). Errori mostrati in chiaro: 401 chiave mancante/invalida/revocata, 403
ruolo errato, 429 con tempo di attesa, rete/CORS.

Deploy statico gratuito previsto: Render Static Site o Cloudflare Pages, con
`BACKEND_CORS_ALLOWED_ORIGINS` sul backend impostata all'origine della dashboard
(in produzione il CORS è fail-closed: senza configurazione, nessuna origine passa).

## 6. Server MCP per Antigravity

Espone gli strumenti PC ad Antigravity in locale: trasporto solo stdio JSON-RPC,
nessuna porta di rete. Stesso registry chiuso, policy, conferme (finestra modale
con default No) e kill switch condiviso con l'app. Modalità `--read-only` per
bloccare ogni azione rischiosa. Configurazione `mcp_config.json` di esempio nel
README, senza credenziali reali.

## 7. Test

Dalla root del repo:

```powershell
dotnet build GeminiForWindows.slnx -c Release
dotnet test GeminiForWindows.slnx -c Release
cd src\GeminiForWindows.Dashboard
npm test -- --watch=false
npm run build -- --configuration production
```

## 8. Problemi frequenti

- **Build: file locked by GeminiForWindows.App** — app viva in tray: Esci dal menu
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
