# Decisions

Decisioni prese da Lorenzo il 15 dicembre 2026:

- Priorità obiettivi: 1° portfolio/lavoro, 2° assistente PC quotidiano, 3° monitoraggio e recovery, 4° automazione GUI.
- Autonomia agente: conferma solo per le azioni rischiose; audit log sempre.
- Voce in entrata e in uscita, dopo la chat testuale.
- Backend su cloud gratuito/free tier; budget API Gemini: solo free tier, 0 €.
- Frontend web Angular, perché sta bene con .NET/C# e per impararlo.
- Antigravity: prima server MCP con gli strumenti PC, poi eventuale chiamata alla CLI `agy`.
- Un solo PC target. Recovery: sync cloud del report, niente chiavetta WinPE.
- Ruoli: Antigravity sviluppa, Adolf Muser revisiona e guida, Lorenzo approva merge e decisioni di prodotto.

## 2026-12-16 — Cloud gratuito per la sync del report (Task 11)
- Decisione di Lorenzo: repo GitHub privato dedicato (separato da Grail-Core) come destinazione della sync cifrata del report.
- Cifratura lato client AES-GCM prima dell'upload: su GitHub arriva solo il blob cifrato.
- Chiave protetta con DPAPI sul PC + passphrase di recovery scelta da Lorenzo e conservata fuori dal PC, per decifrare se il PC muore.
- Accesso via fine-grained personal access token limitato al solo repo dei report (Contents read/write), inserito nell'app e salvato in DPAPI; mai in repo, log o chat.
- Alternative scartate per ora: Google Drive (OAuth più macchinoso), Cloudflare R2 (nuovo account). Interfaccia di sync da tenere astratta per aggiungerle dopo.

## 2026-12-16 — Host frontend: Cloudflare Pages
- Dashboard Angular pubblicata su Cloudflare Pages (gratis, dominio stabile), backend su Render Free con CORS ristretto al dominio Pages. Scelta di Lorenzo tra Pages, Render Static Site, GitHub Pages e Vercel.

## 2026-12-16 — Librerie grafiche Task 25
- App WPF: WPF-UI (lepoco, MIT), stile Fluent Windows 11 con Mica/Acrylic e tema chiaro/scuro. Dashboard Angular: Spartan + Tailwind (MIT, stile shadcn). PrimeNG esclusa per licenza commerciale dal 2026. Requisiti Lorenzo: toggle squash, hold-to-confirm 1s sui delete, skeleton chat Gemini e AGY CLI, menu origin-aware almeno per le impostazioni.

## 2026-12-16 — Architettura solo-online
- Sul PC solo Grail app in background all'accensione: raccoglie e invia stato/report cifrati al backend Render, riceve indicazioni. Backend Render e dashboard Cloudflare sempre online. Rimossi avvio automatico locale backend/frontend, pallini locali ed email link a ogni accensione; codice inutilizzato da eliminare (Task 25B).

## 2026-12-16 — Scala AI Grail Chat
- Chat rinominata Grail Chat. Cascata: Groq free tier (gpt-oss-120b) -> Gemini 3.8 Flash -> Gemini 3.5 Flash-Lite, tutta gratuita; Grok xAI escluso perché senza free tier. Scala automatica su errore/quota, modello usato sempre mostrato, tool su tutti i modelli (Task 25C).

## 2026-12-17 — Fase JARVIS: decisioni di Lorenzo (sessione grill me, Task 30)
- Autonomia in background: Grail osserva e avvisa, Lorenzo agisce. Nessuna azione autonoma oltre l'osservazione.
- Osserva tutto (salute PC: disco/RAM/errori/aggiornamenti; sicurezza: accessi strani, programmi nuovi), ma avvisi rari e solo importanti.
- Avvisi: notifica Windows sul PC + riepilogo via AgentLink ad Adolf Muser, che lo gira a Lorenzo su WhatsApp.
- Presenza: icona tray propria a sinistra della freccia ^ (icona ufficiale orbe JARVIS con G azzurra scelta il 2026-12-16) + widget volante.
- Widget: orbe piccolo trascinabile, clic espande mini-chat; freccia nella mini-chat apre la finestra completa di Grail.
- Cadenza osservazione: controllo a ogni accensione del PC + ogni ora.

## 2026-12-17 — Fusione aceFelix/JARVIS in Grail
Lorenzo ha approvato il piano in FUSION_JARVIS.md: prendere idee e architettura da aceFelix/jarvis (Apache-2.0, reimplementazione C#, niente copia codice Python) nelle fasi 12-18 (cervello, memoria 4 strati, loop agente, mani, skills/subagenti, percezione, autonomia sicura) prima dell'exe finale Task 29. Grail mantiene i suoi punti forti: backend online cifrato, AgentLink/Muse con power remoto, cascata AI gratuita, policy tipizzata senza shell libera.

## 2026-12-17 — Co-pilota sistema operativo (grill me)
Decisioni Lorenzo: co-pilota su tutto il PC (app, file, browser, media); fa da solo, conferma solo invia/paga/elimina; wake word "Hey Grail" sempre in ascolto; icona microfono da ripristinare in chat e mini-chat widget; guarda sempre lo schermo ma si oscura/ferma su campi sensibili; lavora nel browser vero già loggato; voicechat on = voce+testo, off = solo testo, notifiche solo background/finestra chiusa; strumenti esterni solo gratuiti, scelta ad Adolf (Playwright MCP benvenuto). Fase 19 Task 38-41 dopo Task 34, prima dell'exe finale.

## 2026-12-17 — Fase ottimizzazione prima della build finale
Lorenzo ha chiesto una fase di ottimizzazione generale prima dell'exe finale, da fare a cura di Adolf Muser: risorse, memoria, CPU, chiamate REST, AI/token, tool. Fase 20 Task 42 in TASKS.md.

## 2026-12-17 — Muse comanda Grail da remoto + dashboard PC2 (grill me)
Decisioni Lorenzo: Adolf/Muse comanda da remoto tutti i tool Grail via long polling istantaneo AgentLink; sicure senza conferma, rischiose conferma WhatsApp, irreversibili SO/file solo conferma locale PC; dashboard trasformata in PC2 remoto (proiezione schermo, Grail, status, report), esito breve WhatsApp e dettaglio dashboard; poi fase styling dashboard dedicata. Regola fissa: ottimizzazione sempre penultima, build finale e deployment ultimi.

## 2026-12-17 — Strumenti esterni gratuiti
Lorenzo ha scelto Tailscale, openWakeWord, Playwright MCP e Sentry. Ollama locale predisposto ma non installato: nessuna API key per endpoint locale loopback.

## 2026-12-17 — n8n e principio exe finale open source
Lorenzo: fase n8n come operaio delegato di Grail. Exe finale open source per altri utenti/PC, strumenti auto-configurati, eccezioni API key e scelte personali; AI locali con pulsante "Scarica e aggiungi" automatico; target persona normale con qualche base.

## 2026-12-17 — Potatura, collaudo completo, altro PC
Task 47 potatura/semplificazione nella fase ottimizzazione; Fase 25 Task 48 collaudo Lorenzo di ogni funzione anche da remoto prima della build finale; prova su altro PC pulito nel task build finale.

## Principio vincolante tutto il progetto (Lorenzo 2026-12-17)
- Meno codice self-made, più librerie e strumenti esterni gratuiti, maturi e mantenuti.
- Vietato reimplementare in casa ciò che uno strumento esterno scelto già fa: es. browser = Playwright MCP ufficiale con estensione, wake word = openWakeWord, AI locale = Ollama, automazioni = n8n, rete privata = Tailscale, crash = Sentry.
- Se lo strumento scelto non è installato, Grail guida o automatizza l'installazione e lo dichiara onestamente; vietati surrogati silenziosi fatti in casa.
- In review Adolf verifica che il collegamento allo strumento esterno sia vero nel codice, non un'imitazione.
- Eccezioni solo motivate per iscritto in PROGRESS.md: sicurezza, licenza, peso, assenza alternative gratuite.

## Principio UX prodotto finale (Lorenzo 2026-12-17)
- Coda assenza e compiti programmati meccanismo implicito: "Hey Grail, tra un'ora fai questa cosa" deve funzionare dalla chat/voce senza sezioni dedicate da imparare.
- Chat entry point user friendly principale.
- Sezioni sidebar semplificate, niente doppie conferme: un toggle attivato vale subito, mai toggle + "Salva configurazione".
- Impostazioni restano esplicative come ora.
- Da applicare in Task 47 potatura/semplificazione e verificare in collaudo Task 48.

## 2026-12-17 — Dipendenze automatiche exe finale
Lorenzo: tutti gli strumenti e dipendenze installati automaticamente nella fase finale, es. openWakeWord, eccezioni solo API key e scelte personali. Adolf deve verificarlo nella review generale di ottimizzazione.

## Bug segnalato da Lorenzo 2026-12-17 — Occhi attivi ma chat nega lo schermo
- Screenshot 16:13: occhi co-pilota attivi, in chat Grail (Gemini 3.5 Flash-Lite) risponde di non vedere lo schermo e nega accesso continuo per privacy.
- Correzione obbligatoria: con occhi attivi il contesto schermo deve essere iniettato e usato; se manca, risposta onesta senza negare la funzione. Verificare nel collaudo Task 48 e correggere prima della build finale.

## Riuso codice GitHub 1k+ stelle (2026-12-17)
- **REGOLA RIUSO CODICE GITHUB (Lorenzo, 2026-12-17, vincolante per ogni progetto e ogni prompt ad Antigravity)**: l'agente di coding è esplicitamente autorizzato e incoraggiato a riusare codice da repository GitHub affermati con 1000+ stelle (es. harness agentici, librerie, componenti), invece di reinventare tutto da zero: risparmia tempo e token e funziona meglio. Valgono licenza compatibile (MIT/Apache/BSD) con attribuzione, adattamento al nostro stack e verifica nella review che il riuso sia reale. Se un tool reinventato da Antigravity funziona male, la correzione è sostituirlo con codice riusato da repo 1k+ stelle. Da esplicitare in ogni prompt, nella review generale di ottimizzazione e nel collaudo finale.

## Proiezione schermo e Tailscale (2026-12-18)
- **Proiezione schermo e Tailscale (Lorenzo, 2026-12-18)**: la dashboard PC2 è bella ma la proiezione via backend aggiorna un fotogramma ogni 2-3 secondi, poco pratica. Decisione: NON togliere la proiezione attuale; nella fase di ottimizzazione finale, dove la comunicazione con l'utente è più diretta, dichiarare onestamente che senza Tailscale la proiezione è limitata, lenta e brutta, e guidare installazione/registrazione Tailscale gratuita per la fluidità vera con connessione diretta PC-telefono. Ottimizzare comunque fotogrammi via backend (zone cambiate, compressione, cadenza adattiva) riusando codice da repo GitHub 1000+ stelle.

## Fase controllo remoto vero con RustDesk (2026-12-18)
- **Fase controllo remoto vero con RustDesk (Lorenzo, 2026-12-18)**: dopo la fase n8n e prima dell'ottimizzazione, integrare RustDesk (open source AGPL, 136k stelle, gratuito; Pro a pagamento non necessaria) come strumento esterno di controllo desktop vero tipo TeamViewer, fluido da mobile con tastiera del telefono e tasti speciali. Grail lo installa/configura automaticamente nell'exe finale, lo avvia/ferma, mostra ID e stato in dashboard e impostazioni; il controllo avviene dall'app RustDesk sul telefono, non dentro la dashboard. Server proprio opzionale (di serie server pubblici del progetto; server proprio leggero su macchina sempre accesa, es. crediti Google Cloud, se si vuole evitare terzi). La proiezione schermo attuale in dashboard resta. Riuso codice da repo GitHub 1000+ stelle come da regola vincolante.

## Adattamento Tailscale con Grail (2026-12-18)
- **Adattamento Tailscale con Grail (Lorenzo, 2026-12-18)**: Lorenzo ha installato Tailscale sul PC (hplorenzo7) e Adolf Muser è già nella stessa rete privata come muse, verificato live. Decisione per exe finale: Tailscale è acceleratore opzionale, NON sostituisce Render/Cloudflare che restano base e fallback senza registrazioni e servono a PC spento (report, stato, coda comandi). Con Tailscale: Grail espone servizio locale raggiungibile solo su rete privata Tailscale, comandi Adolf diretti senza Render, proiezione fluida, dashboard invisibile da internet. Senza Tailscale: tutto come oggi, proiezione limitata dichiarata onestamente. Da implementare nella fase controllo remoto RustDesk/ottimizzazione: rilevamento Tailscale reale già presente dal Task 44, guida installazione/registrazione gratuita, scelta automatica strada diretta se disponibile con fallback trasparente, stessa policy/conferme/audit su entrambe le strade. Riuso codice da repo GitHub 1000+ stelle.

## Operaio delegato n8n default, Zapier opzionale (2026-12-18)
- **Operaio delegato: n8n locale default, Zapier opzionale (Lorenzo, 2026-12-18)**: la fase n8n diventa operaio delegato a due motori intercambiabili. Default: n8n locale preinstallato e configurato automaticamente con l'exe finale, gratuito senza limiti, dati in casa. Opzionale: Zapier cloud per alleggerire app e consumo, usabile anche da Adolf Muser via connettore, con limiti piano gratuito e dati su server terzi dichiarati onestamente. Grail decide e delega, il motore esegue e riporta, stessa policy/conferme/audit. Riuso codice da repo GitHub 1000+ stelle.

## Architettura JARVIS finale (2026-12-18)
- **Architettura JARVIS finale (Lorenzo, 2026-12-18)**: Grail è il ponte verso tutto. Cuffie Bluetooth collegate al telefono, voice mode con Adolf Muser, Adolf raggiunge il PC via Tailscale e comanda Grail: proprietà transitiva cuffie-telefono-Adolf-Grail-PC. Lorenzo controlla il PC da cellulare con RustDesk, dashboard come finestra e fallback Render/Cloudflare senza Tailscale o a PC spento. Occhiali AI in futuro. JARVIS in cuffia sempre in ascolto non è possibile con cuffie Bluetooth: serve gesto di attivazione, poi conversazione vocale continua; sempre attivo vero con occhiali Meta o dispositivo dedicato. Pezzo mancante: Grail espone servizio locale solo su rete Tailscale per comandi diretti Adolf senza Render.

## Strumenti opzionali senza peso RAM (2026-12-18)
- **Strumenti opzionali senza peso RAM (Lorenzo, 2026-12-18)**: una strada attiva alla volta, l'altra ferma senza processi a consumare RAM. Playwright MCP gira su Node solo a co-pilota browser attivo e si ferma a disattivazione/chiusura. Tailscale sostituisce la strada standard quando disponibile senza disattivare cifratura e fallback Render, che resta per report/stato a PC spento. Zapier e n8n: motore scelto attivo, altro spento. Verificare in ottimizzazione finale che nessuno strumento inutilizzato pesi su RAM e CPU a riposo, con misure prima/dopo.
