# Decisions

Decisioni prese dal maintainer il 15 dicembre 2026:

- Priorità obiettivi: 1° portfolio/lavoro, 2° assistente PC quotidiano, 3° monitoraggio e recovery, 4° automazione GUI.
- Autonomia agente: conferma solo per le azioni rischiose; audit log sempre.
- Voce in entrata e in uscita, dopo la chat testuale.
- Backend su cloud gratuito/free tier; budget API Gemini: solo free tier, 0 €.
- Frontend web Angular, perché sta bene con .NET/C# e per impararlo.
- agente di coding: prima server MCP con gli strumenti PC, poi eventuale chiamata alla CLI `agy`.
- Un solo PC target. Recovery: sync cloud del report, niente chiavetta WinPE.
- Ruoli: agente di coding sviluppa, Muse revisiona e guida, il maintainer approva merge e decisioni di prodotto.

## 2026-12-16 — Cloud gratuito per la sync del report (Task 11)
- Decisione del maintainer: repo GitHub privato dedicato (separato da Grail-Core) come destinazione della sync cifrata del report.
- Cifratura lato client AES-GCM prima dell'upload: su GitHub arriva solo il blob cifrato.
- Chiave protetta con DPAPI sul PC + passphrase di recovery scelta dal maintainer e conservata fuori dal PC, per decifrare se il PC muore.
- Accesso via fine-grained personal access token limitato al solo repo dei report (Contents read/write), inserito nell'app e salvato in DPAPI; mai in repo, log o chat.
- Alternative scartate per ora: Google Drive (OAuth più macchinoso), Cloudflare R2 (nuovo account). Interfaccia di sync da tenere astratta per aggiungerle dopo.

## 2026-12-16 — Host frontend: Cloudflare Pages
- Dashboard Angular pubblicata su Cloudflare Pages (gratis, dominio stabile), backend su Render Free con CORS ristretto al dominio Pages. Scelta del maintainer tra Pages, Render Static Site, GitHub Pages e Vercel.

## 2026-12-16 — Librerie grafiche Task 25
- App WPF: WPF-UI (lepoco, MIT), stile Fluent Windows 11 con Mica/Acrylic e tema chiaro/scuro. Dashboard Angular: Spartan + Tailwind (MIT, stile shadcn). PrimeNG esclusa per licenza commerciale dal 2026. Requisiti il maintainer: toggle squash, hold-to-confirm 1s sui delete, skeleton chat Gemini e agente di coding CLI, menu origin-aware almeno per le impostazioni.

## 2026-12-16 — Architettura solo-online
- Sul PC solo Grail app in background all'accensione: raccoglie e invia stato/report cifrati al backend Render, riceve indicazioni. Backend Render e dashboard Cloudflare sempre online. Rimossi avvio automatico locale backend/frontend, pallini locali ed email link a ogni accensione; codice inutilizzato da eliminare (Task 25B).

## 2026-12-16 — Scala AI Grail Chat
- Chat rinominata Grail Chat. Cascata: Groq free tier (gpt-oss-120b) -> Gemini 3.8 Flash -> Gemini 3.5 Flash-Lite, tutta gratuita; Grok xAI escluso perché senza free tier. Scala automatica su errore/quota, modello usato sempre mostrato, tool su tutti i modelli (Task 25C).

## 2026-12-17 — Fase JARVIS: decisioni del maintainer (sessione grill me, Task 30)
- Autonomia in background: Grail osserva e avvisa, il maintainer agisce. Nessuna azione autonoma oltre l'osservazione.
- Osserva tutto (salute PC: disco/RAM/errori/aggiornamenti; sicurezza: accessi strani, programmi nuovi), ma avvisi rari e solo importanti.
- Avvisi: notifica Windows sul PC + riepilogo via AgentLink ad Muse, che lo gira al maintainer su chat.
- Presenza: icona tray propria a sinistra della freccia ^ (icona ufficiale orbe JARVIS con G azzurra scelta il 2026-12-16) + widget volante.
- Widget: orbe piccolo trascinabile, clic espande mini-chat; freccia nella mini-chat apre la finestra completa di Grail.
- Cadenza osservazione: controllo a ogni accensione del PC + ogni ora.

## 2026-12-17 — Fusione aceFelix/JARVIS in Grail
Il maintainer ha approvato il piano in FUSION_JARVIS.md: prendere idee e architettura da aceFelix/jarvis (Apache-2.0, reimplementazione C#, niente copia codice Python) nelle fasi 12-18 (cervello, memoria 4 strati, loop agente, mani, skills/subagenti, percezione, autonomia sicura) prima dell'exe finale Task 29. Grail mantiene i suoi punti forti: backend online cifrato, AgentLink/Muse con power remoto, cascata AI gratuita, policy tipizzata senza shell libera.

## 2026-12-17 — Co-pilota sistema operativo (grill me)
Decisioni il maintainer: co-pilota su tutto il PC (app, file, browser, media); fa da solo, conferma solo invia/paga/elimina; wake word "Hey Grail" sempre in ascolto; icona microfono da ripristinare in chat e mini-chat widget; guarda sempre lo schermo ma si oscura/ferma su campi sensibili; lavora nel browser vero già loggato; voicechat on = voce+testo, off = solo testo, notifiche solo background/finestra chiusa; strumenti esterni solo gratuiti, scelta ad Muse (Playwright MCP benvenuto). Fase 19 Task 38-41 dopo Task 34, prima dell'exe finale.

## 2026-12-17 — Fase ottimizzazione prima della build finale
Il maintainer ha chiesto una fase di ottimizzazione generale prima dell'exe finale, da fare a cura di Muse: risorse, memoria, CPU, chiamate REST, AI/token, tool. Fase 20 Task 42 in TASKS.md.

## 2026-12-17 — Muse comanda Grail da remoto + dashboard PC2 (grill me)
Decisioni il maintainer: Muse/Muse comanda da remoto tutti i tool Grail via long polling istantaneo AgentLink; sicure senza conferma, rischiose conferma chat, irreversibili SO/file solo conferma locale PC; dashboard trasformata in PC2 remoto (proiezione schermo, Grail, status, report), esito breve chat e dettaglio dashboard; poi fase styling dashboard dedicata. Regola fissa: ottimizzazione sempre penultima, build finale e deployment ultimi.

## 2026-12-17 — Strumenti esterni gratuiti
Il maintainer ha scelto Tailscale, openWakeWord, Playwright MCP e Sentry. Ollama locale predisposto ma non installato: nessuna API key per endpoint locale loopback.

## 2026-12-17 — n8n e principio exe finale open source
il maintainer: fase n8n come operaio delegato di Grail. Exe finale open source per altri utenti/PC, strumenti auto-configurati, eccezioni API key e scelte personali; AI locali con pulsante "Scarica e aggiungi" automatico; target persona normale con qualche base.

## 2026-12-17 — Potatura, collaudo completo, altro PC
Task 47 potatura/semplificazione nella fase ottimizzazione; Fase 25 Task 48 collaudo il maintainer di ogni funzione anche da remoto prima della build finale; prova su altro PC pulito nel task build finale.

## Principio vincolante tutto il progetto (Il maintainer 2026-12-17)
- Meno codice self-made, più librerie e strumenti esterni gratuiti, maturi e mantenuti.
- Vietato reimplementare in casa ciò che uno strumento esterno scelto già fa: es. browser = Playwright MCP ufficiale con estensione, wake word = openWakeWord, AI locale = Ollama, automazioni = n8n, rete privata = Tailscale, crash = Sentry.
- Se lo strumento scelto non è installato, Grail guida o automatizza l'installazione e lo dichiara onestamente; vietati surrogati silenziosi fatti in casa.
- In review Muse verifica che il collegamento allo strumento esterno sia vero nel codice, non un'imitazione.
- Eccezioni solo motivate per iscritto in PROGRESS.md: sicurezza, licenza, peso, assenza alternative gratuite.

## Principio UX prodotto finale (Il maintainer 2026-12-17)
- Coda assenza e compiti programmati meccanismo implicito: "Hey Grail, tra un'ora fai questa cosa" deve funzionare dalla chat/voce senza sezioni dedicate da imparare.
- Chat entry point user friendly principale.
- Sezioni sidebar semplificate, niente doppie conferme: un toggle attivato vale subito, mai toggle + "Salva configurazione".
- Impostazioni restano esplicative come ora.
- Da applicare in Task 47 potatura/semplificazione e verificare in collaudo Task 48.

## 2026-12-17 — Dipendenze automatiche exe finale
il maintainer: tutti gli strumenti e dipendenze installati automaticamente nella fase finale, es. openWakeWord, eccezioni solo API key e scelte personali. Muse deve verificarlo nella review generale di ottimizzazione.

## Bug segnalato dal maintainer 2026-12-17 — Occhi attivi ma chat nega lo schermo
- Screenshot 16:13: occhi co-pilota attivi, in chat Grail (Gemini 3.5 Flash-Lite) risponde di non vedere lo schermo e nega accesso continuo per privacy.
- Correzione obbligatoria: con occhi attivi il contesto schermo deve essere iniettato e usato; se manca, risposta onesta senza negare la funzione. Verificare nel collaudo Task 48 e correggere prima della build finale.

## Riuso codice GitHub 1k+ stelle (2026-12-17)
- **REGOLA RIUSO CODICE GITHUB (il maintainer, 2026-12-17, vincolante per ogni progetto e ogni prompt ad agente di coding)**: l'agente di coding è esplicitamente autorizzato e incoraggiato a riusare codice da repository GitHub affermati con 1000+ stelle (es. harness agentici, librerie, componenti), invece di reinventare tutto da zero: risparmia tempo e token e funziona meglio. Valgono licenza compatibile (MIT/Apache/BSD) con attribuzione, adattamento al nostro stack e verifica nella review che il riuso sia reale. Se un tool reinventato da agente di coding funziona male, la correzione è sostituirlo con codice riusato da repo 1k+ stelle. Da esplicitare in ogni prompt, nella review generale di ottimizzazione e nel collaudo finale.

## Proiezione schermo e Tailscale (2026-12-18)
- **Proiezione schermo e Tailscale (il maintainer, 2026-12-18)**: la dashboard PC2 è bella ma la proiezione via backend aggiorna un fotogramma ogni 2-3 secondi, poco pratica. Decisione: NON togliere la proiezione attuale; nella fase di ottimizzazione finale, dove la comunicazione con l'utente è più diretta, dichiarare onestamente che senza Tailscale la proiezione è limitata, lenta e brutta, e guidare installazione/registrazione Tailscale gratuita per la fluidità vera con connessione diretta PC-telefono. Ottimizzare comunque fotogrammi via backend (zone cambiate, compressione, cadenza adattiva) riusando codice da repo GitHub 1000+ stelle.

## Fase controllo remoto vero con RustDesk (2026-12-18)
- **Fase controllo remoto vero con RustDesk (il maintainer, 2026-12-18)**: dopo la fase n8n e prima dell'ottimizzazione, integrare RustDesk (open source AGPL, 136k stelle, gratuito; Pro a pagamento non necessaria) come strumento esterno di controllo desktop vero tipo TeamViewer, fluido da mobile con tastiera del telefono e tasti speciali. Grail lo installa/configura automaticamente nell'exe finale, lo avvia/ferma, mostra ID e stato in dashboard e impostazioni; il controllo avviene dall'app RustDesk sul telefono, non dentro la dashboard. Server proprio opzionale (di serie server pubblici del progetto; server proprio leggero su macchina sempre accesa, es. crediti Google Cloud, se si vuole evitare terzi). La proiezione schermo attuale in dashboard resta. Riuso codice da repo GitHub 1000+ stelle come da regola vincolante.

## Adattamento Tailscale con Grail (2026-12-18)
- **Adattamento Tailscale con Grail (il maintainer, 2026-12-18)**: Il maintainer ha installato Tailscale sul PC (primary-pc) e Muse è già nella stessa rete privata come muse, verificato live. Decisione per exe finale: Tailscale è acceleratore opzionale, NON sostituisce Render/Cloudflare che restano base e fallback senza registrazioni e servono a PC spento (report, stato, coda comandi). Con Tailscale: Grail espone servizio locale raggiungibile solo su rete privata Tailscale, comandi Muse diretti senza Render, proiezione fluida, dashboard invisibile da internet. Senza Tailscale: tutto come oggi, proiezione limitata dichiarata onestamente. Da implementare nella fase controllo remoto RustDesk/ottimizzazione: rilevamento Tailscale reale già presente dal Task 44, guida installazione/registrazione gratuita, scelta automatica strada diretta se disponibile con fallback trasparente, stessa policy/conferme/audit su entrambe le strade. Riuso codice da repo GitHub 1000+ stelle.

## Operaio delegato n8n default, Zapier opzionale (2026-12-18)
- **Operaio delegato: n8n locale default, Zapier opzionale (il maintainer, 2026-12-18)**: la fase n8n diventa operaio delegato a due motori intercambiabili. Default: n8n locale preinstallato e configurato automaticamente con l'exe finale, gratuito senza limiti, dati in casa. Opzionale: Zapier cloud per alleggerire app e consumo, usabile anche da Muse via connettore, con limiti piano gratuito e dati su server terzi dichiarati onestamente. Grail decide e delega, il motore esegue e riporta, stessa policy/conferme/audit. Riuso codice da repo GitHub 1000+ stelle.

## Architettura JARVIS finale (2026-12-18)
- **Architettura JARVIS finale (il maintainer, 2026-12-18)**: Grail è il ponte verso tutto. Cuffie Bluetooth collegate al telefono, voice mode con Muse, Muse raggiunge il PC via Tailscale e comanda Grail: proprietà transitiva cuffie-telefono-Muse-Grail-PC. il maintainer controlla il PC da cellulare con RustDesk, dashboard come finestra e fallback Render/Cloudflare senza Tailscale o a PC spento. Occhiali AI in futuro. JARVIS in cuffia sempre in ascolto non è possibile con cuffie Bluetooth: serve gesto di attivazione, poi conversazione vocale continua; sempre attivo vero con occhiali Meta o dispositivo dedicato. Pezzo mancante: Grail espone servizio locale solo su rete Tailscale per comandi diretti Muse senza Render.

## Strumenti opzionali senza peso RAM (2026-12-18)
- **Strumenti opzionali senza peso RAM (il maintainer, 2026-12-18)**: una strada attiva alla volta, l'altra ferma senza processi a consumare RAM. Playwright MCP gira su Node solo a co-pilota browser attivo e si ferma a disattivazione/chiusura. Tailscale sostituisce la strada standard quando disponibile senza disattivare cifratura e fallback Render, che resta per report/stato a PC spento. Zapier e n8n: motore scelto attivo, altro spento. Verificare in ottimizzazione finale che nessuno strumento inutilizzato pesi su RAM e CPU a riposo, con misure prima/dopo.

## Fase fix collaudo Il maintainer (2026-12-18) — piani dettagliati per agente di coding

Regole per ogni task: controllo preliminare fetch, master allineato, task precedente done, branch da master aggiornato, riuso codice da repo GitHub 1000+ stelle licenza compatibile e attribuzione, meno codice self-made, vietati surrogati silenziosi, build Release 0 warning, tutti i test verdi, aggiornare GUIDA_ALL_USO.md, PROGRESS.md, TASKS.md in review, push e stop per review. In tutta la toolchain riferimento generico **Muse**, mai nomi personali dell'assistente: la build finale è per un utente il cui Muse è generico.

### Task 53 — Chat vera
Interventi: rinominare "Modalità piano" in "Plan mode" ovunque UI e guida; messaggi lunghi e report scorrevoli e non troncati in chat e soprattutto widget, ScrollViewer dedicato e altezza massima bolla con espansione; testo chat selezionabile copia-incolla; meccanismo comandi "/" con menu completamento per skill e funzioni base, obbligatori /report e tutte le altre funzioni principali; cestino elimina chat con hold-to-delete 0,5s; sessioni nominate automaticamente dal contenuto e rinominabili, tab sessioni non solo primo messaggio; pulsante collassa tab sessioni dentro la tab, tipo hamburger; selettore sessione in alto nel widget per switchare o nuova; riepilogo lavoro agentico chiuso con X non ricompare.
File probabili: src/Grail.App/Views/ChatSectionView.xaml/.cs, FloatingWidgetWindow, Sessioni, MarkdownMessageView, ChatService, SafeAutonomyService per comandi slash, test chat.
Codice già pronto da riusare: HoldToConfirmButton esistente per cestino, Markdown renderer esistente da rendere selezionabile e scorrevole.

### Task 54 — Report, notifica Muse e dashboard
Interventi: Muse notifica il maintainer su chat a ogni report ricevuto con indicazione, anche "tutto ok" (regola permanente lato Muse, fuori repo); indagare perché i report sembrano non arrivare alla dashboard web, causa in PROGRESS.md e correzione end-to-end app, backend Render, dashboard Cloudflare; guida RustDesk mobile in dashboard e app, pulsante "Apri RustDesk" e "? guida" con link APK ufficiale GitHub aarch64 e App Store iOS, nota Play Store assente.
File probabili: ReportSectionView, AgentLink, backend Program.cs contratti report, dashboard reports-page.ts e pc2-page.ts, GUIDA_ALL_USO.md.

### Task 55 — Windows, manutenzione e strumenti
Interventi: selezioni troncate in basso corrette ovunque, tema app e manutenzione incluse, altezze e padding controlli; manutenzione con più servizi aggiungibili dall'utente; sezione finestre aperte utile con chiudi finestra e consumo risorse per finestra/processo; scheda RustDesk in Strumenti con toggle attiva controllo desktop e link alla sezione impostazioni esistente; pulsanti Installa grigi incliccabili con spunta verde se installato, grigi con X rossa se installazione corrotta, out of date o versione troppo vecchia, con motivo; cartelle autorizzate opzione "Tutte"; osservatore PC impostazione custom selezionabile tra altre opzioni da aggiungere.
File probabili: WindowsSectionView, MaintenanceService, DependenciesControl, RemoteAccessControl, cartelle autorizzate, Observer settings.

### Task 56 — Backup GitHub, agente di coding e nomi generici
Interventi: tasto indietro aprendo scheda Report da Strumenti/Backup GitHub; verifica/ripristina ultimo report spiegato chiaro, cosa scrive su disco e cosa ripristina, frase segreta di recupero inserita una volta e non richiesta di nuovo dopo salvataggio configurazione, sfondo grigio e hold-to-confirm 1 secondo; troncamento grafico domanda analisi agente di coding corretto come sezione Windows; sostituire ogni riferimento personale all'assistente con Muse generico in app, dashboard, guida, TASKS, DECISIONS, HANDOFF e toolchain.
File probabili: GitHubSyncSectionView, ReportSectionView, AgySectionView, documenti repo.

### Task 57 — Voce, occhi widget e browser co-pilota
Interventi: DSN Sentry spiegato in impostazioni, cos'è, dove prenderlo, come inserirlo, gratuito e opzionale; widget chat come finestra nascosta per occhi co-pilota, "cosa sto guardando" risponde col contesto dell'altra app senza dover cliccare via rapidamente; voce Grail moderna e recente, valutare e riusare modelli gratuiti recenti invece di voce robotica, dichiarazione onesta se serve download; browser co-pilota Playwright senza autorizzazione bloccante d'ora in poi, strumenti sempre riconosciuti se Playwright presente, nessun limite agentico di secondi quando si opera sul browser, compilazione form Chrome funzionante end-to-end.
File probabili: DependenciesControl Sentry, CopilotEyesCoordinator, FloatingWidgetWindow, VoiceReadyCoordinator e TTS, BrowserCopilotService, AgentRunState timeout.

### Task 58 — Email, calendario, briefing e flussi n8n
Interventi: email e calendario implementati davvero, non più segnati come futuro; briefing mattutino e promemoria come strumento in sidebar; flussi n8n preconfigurati pronti da aggiungere senza scriverli, esempi importabili in un clic; collaudo spostato in sezione "Accedi agli strumenti sviluppatore" nella build finale.
File probabili: EmailCalendar settings e provider, sidebar MainWindow, DelegatedWorker esempi n8n, ReleaseChecklistControl.

Dopo la fase fix: collaudo completo nella build exe containerizzata su Docker, configurazione Docker e build guidata da Muse, poi Task 51 build finale.

## 2026-12-18 — AgentLink: ascolto automatico e power remoto
- **Attiva collegamento con Muse** implica ascolto automatico/long polling: niente secondo opt-in dimenticabile e niente stato verde se collegato ma non in ascolto.
- Terminologia maintainer: **ibernazione** = `suspend_pc:suspend` (PC dorme), **standby/sospensione** = `suspend_pc:lock` (blocco schermo); entrambi da remoto senza conferma locale, anche se il backend mette `requires_local_confirmation=true` di default.
- **Ibernazione Windows vera** = `hibernate`: sempre conferma locale, mai eseguita da remoto.

## 2026-12-18 — Decisione: voce nativa Gemini Live, niente fallback (Task 60)
- La voce di Grail diventa solo Gemini Live nativo audio in streaming (input e output sulla stessa sessione, barge-in), obiettivo cuffie JARVIS; prova maintainer: detto "sospendi" in sessione Gemini Voice Live, PC sospeso via strumenti Grail.
- Rimozione completa voce attuale: Piper, SAPI TTS, trascrizione locale e wake word openWakeWord escono dal prodotto. Niente fallback: senza chiave/quota/rete la voce non parte e il motivo viene dichiarato, chat testuale resta.
- Strumenti Grail via function calling Gemini Live con stesse policy e conferme; costi a minuti audio e chiave API dell'utente dichiarati in impostazioni e guida, con contatore e tetto sessione.


## Fase voce nativa (2026-12-18)

### Task 60 — Voce Gemini Live nativa (input e output, rimozione voce attuale)
- [ ] 60. `todo` — Voce Gemini Live nativa (branch `task/60-voce-gemini-live`, da creare da `master` aggiornato quando il maintainer dà il via; un task alla volta).

**Obiettivo in parole normali:** sostituire completamente la voce Grail attuale, input e output, con una conversazione audio nativa in streaming stile voice chat Gemini, pensata per cuffie tipo JARVIS: si parla con Grail in continuo, Grail risponde subito a voce e si interrompe se l'utente parla sopra (barge-in). **Niente fallback**: la vecchia pipeline voce viene rimossa dal prodotto, non tenuta come riserva.

**Prova già fatta dal maintainer (2026-12-18):** in una sessione Gemini Voice Live ha detto "sospendi" e il PC è stato sospeso tramite gli strumenti Grail. Il Task 60 porta quella esperienza dentro Grail in modo stabile: voce Gemini Live + strumenti Grail via function calling, obiettivo cuffie JARVIS.

**Da rimuovere completamente (nessun fallback, nessun surrogato silenzioso):**
- Trascrizione locale input: `WindowsSapiTranscriber` e percorso microfono → testo → `ChatView.SendVoiceCommandAsync`.
- Output TTS attuale: `PiperTextToSpeech` (`src/Grail.Tools/Voice/PiperTextToSpeech.cs`), `WindowsSapiTextToSpeech`, `CompositeTextToSpeech` in `src/Grail.App/MainWindow.xaml.cs`, download/installazione voce Piper e impostazioni collegate.
- Wake word locale openWakeWord come innesco voce e relativo worker/installer, se non serve ad altro: a riposo microfono chiuso, sessione avviata da pulsante, hotkey, widget o cuffie.
- Test, guida, dipendenze e attribuzioni relativi a Piper/trascrizione/wake word rimossi o aggiornati; niente voci morte in UI, impostazioni o checklist.
- Se Gemini Live non è disponibile (niente chiave, quota esaurita, rete giù, modello non accessibile) Grail lo dichiara chiaro e la voce semplicemente non parte: nessun ripiego su Piper, SAPI o trascrizione. La chat testuale resta, la voce è solo Gemini Live.

**Interventi:**
1. **Client Gemini Live nativo audio:** connessione WebSocket persistente (WSS) alla Live API con modello native-audio configurabile in impostazioni (default = modello Live stabile corrente al momento dell'implementazione, verificato sulla documentazione ufficiale Google; nessun nome modello cablato in più punti). Audio in: PCM 16-bit 16 kHz mono in streaming continuo a chunk piccoli (20–40 ms); audio out: PCM 16-bit 24 kHz riprodotto in streaming appena arriva, senza aspettare la fine della frase. Sessione con ripresa automatica: gestione `GoAway`, session resumption handle, compressione contesto per superare i limiti di sessione (audio-only ~15 min senza compressione, connessione ~10 min: riverificare i limiti correnti in implementazione e dichiararli in guida).
2. **Barge-in vero:** VAD automatico lato Gemini configurato (sensibilità inizio/fine parlato, padding, silenzio) + lato client: a evento `interrupted` stop immediato riproduzione e svuotamento coda audio in uscita, così la vecchia risposta non finisce di suonare sopra l'utente. Con cuffie JARVIS l'eco altoparlanti sparisce; con altoparlanti dichiarare onestamente il rischio auto-interruzione e valutare cancellazione eco.
3. **Strumenti Grail via function calling Gemini Live:** catalogo strumenti tipizzati esistente esposto come funzioni Live (stato PC, finestre, file autorizzati, browser, email/calendario sola lettura, sospensione/standby con terminologia maintainer, ecc.), con stesse policy e conferme di oggi: azioni rischiose sempre con conferma, nessuna scorciatoia vocale. "Sospendi" detto in sessione deve sospendere davvero, come nella prova del maintainer. Tool call annullate da barge-in: idempotenza ed esito verificabile, mai doppia esecuzione di azioni con effetti. Mentre uno strumento lavora, Grail lo dichiara a voce in modo naturale invece di restare muto.
4. **Contesto e memoria:** system instruction con identità Grail, lingua italiana, memoria e contesto sessione coerenti con la chat testuale; trascrizioni input/output fornite dal modello salvate nella sessione chat esistente, così voce e chat restano la stessa conversazione. A riposo niente audio inviato a Google: microfono in streaming solo a sessione voce attiva e dichiarata in UI (badge evidente, stop immediato, kill switch esistente).
5. **UI voce:** pulsante/widget avvia-ferma conversazione, stato chiaro (in ascolto / sta parlando / interrotto / riconnessione / non disponibile con motivo), scelta voce Gemini e lingua in impostazioni, indicatore minuti sessione e costo stimato. Riferimento generico **Muse** ovunque, mai nomi personali.
6. **Costi e chiave dichiarati:** serve la chiave API Gemini dell'utente (già prevista in Grail, salvata cifrata sul PC, mai in chat/log/URL). In impostazioni e guida: la voce Live consuma quota/credito a minuti di audio in e out (ordine di grandezza verificato 2026-12-18: circa $0,005/min audio in e $0,018/min audio out a pagamento, free tier con limiti più bassi — riverificare prezzi e limiti correnti in implementazione e scrivere data di verifica), contatore minuti/costo stimato in app e tetto sessione impostabile dall'utente. Nessuna promessa "gratis illimitato".
7. **Privacy:** audio inviato a Google solo durante sessione attiva; niente registrazioni salvate di default; trascrizioni salvate solo nella chat locale; dichiarazione chiara in impostazioni e guida su cosa esce dal PC.

**Riuso obbligatorio (regola repo 1000+ stelle, licenza compatibile, attribuzione in `THIRD_PARTY_NOTICES.md`):**
- SDK ufficiale Google Gen AI: valutare prima `googleapis/dotnet-genai` (C#, coerente con la codebase) e in alternativa `googleapis/python-genai` (Apache-2.0, 4k+ stelle) come riferimento protocollo Live; se l'SDK .NET non copre Live nativo, client WebSocket sottile sul protocollo ufficiale documentato, motivando l'eccezione in `PROGRESS.md` — vietato reinventare VAD, codec o turn-taking già forniti da Gemini.
- Audio Windows cattura/riproduzione streaming a bassa latenza: `naudio/NAudio` (MIT, libreria .NET affermata) invece di P/Invoke artigianali.
- In review Muse verifica che il collegamento Live sia vero (streaming audio bidirezionale) e che Piper/trascrizione/TTS/wake word siano rimossi davvero, non nascosti.

**File probabili:**
- Nuovi: `src/Grail.Core/Voice/GeminiLiveModels.cs`, `src/Grail.Tools/Voice/GeminiLiveClient.cs` (WebSocket, sessione, resumption), `src/Grail.Tools/Voice/GeminiLiveAudioIO.cs` (NAudio cattura 16 kHz / riproduzione 24 kHz, coda barge-in), `src/Grail.Core/Voice/GeminiLiveToolBridge.cs` (function calling → strumenti tipizzati + policy), test `tests/Grail.Tests/Task60GeminiLiveTests.cs`.
- Rimossi: `src/Grail.Tools/Voice/PiperTextToSpeech.cs`, transcriber/TTS Windows, wake word worker/installer e impostazioni collegate.
- Modificati: `src/Grail.Core/Voice/VoiceReadyCoordinator.cs`, `VoiceReadyModels.cs`, `VoiceReadyConfigStore.cs` (o loro sostituzione con coordinatore Live), `src/Grail.App/MainWindow.xaml.cs`, `src/Grail.App/Views/VoiceReadyControl.xaml(.cs)`, widget voce, impostazioni chiave/modello/voce, dipendenze, `GUIDA_ALL_USO.md`, `THIRD_PARTY_NOTICES.md`, `TASKS.md`, `DECISIONS.md`, `PROGRESS.md`.

**Criteri di accettazione:**
- Conversazione continua in italiano senza premere a ogni turno, cuffie JARVIS; prima risposta udibile in tempi da voice chat (obiettivo < 1 s da fine frase su rete normale, misurato e riportato onestamente).
- Barge-in: parlando sopra Grail, la sua voce si ferma subito e risponde alla nuova frase.
- "Sospendi" e almeno un altro strumento Grail eseguiti a voce durante la sessione, con conferma se rischioso.
- Sessione lunga oltre il limite connessione senza cadere (resumption/compressione) o motivo dichiarato.
- Senza chiave/quota/rete: voce non parte e motivo chiaro in UI, nessun fallback Piper/SAPI/trascrizione presente nel codice o in UI.
- A riposo: microfono chiuso, nessun audio verso Google, RAM/CPU voce Live a zero fuori sessione.
- Build Release 0 warning, test verdi, documenti aggiornati, Task 60 in `review`, push e stop per review Muse; merge al maintainer.

## 2026-12-18 — Refactoring tagli netti (Task 61)
- Principio: una funzione, una strada, una policy. Grail è cresciuto a strati; i doppioni con policy/conferme diverse sono la causa di comportamenti incoerenti tra chat, voce, widget, dashboard, AgentLink, Tailscale e automazioni. Tagli netti, niente compatibilità col vecchio se non chiesta, niente fallback silenziosi.
- **Voce:** solo Gemini Voice in entrata e uscita (Task 60). Radere wake word, dipendenze voce attuali e codice dipendente. Unica icona microfono: verde acceso, rosso spento.
- **Proiezione schermo:** solo Tailscale diretto in dashboard e RustDesk per controllo vero da mobile. Rimossa la proiezione cifrata via Render e il toggle strada; se Tailscale non è pronto la dashboard lo dichiara e guida, senza riserva lenta. Render resta per report/comandi/dati dashboard, non per fotogrammi.
- **Occhi co-pilota:** restano, sempre attivi e impliciti con l'app aperta, per semplificare Grail: niente impostazioni, niente toggle di disattivazione, niente pausa privacy in UI. Strumento invocabile da chat o Gemini Voice per vedere lo schermo; da fissare in implementazione: occhi = sola lettura/percezione, operare solo tramite strumenti tipizzati con policy/conferme o browser Playwright. Playwright da provare live e correggere/dichiarare onestamente se non pronto. Privacy dichiarata nel piano/guida/primo avvio: aprire Grail significa occhi attivi, per fermarli si chiude Grail, nessun salvataggio silenzioso di screenshot e flusso dati verso provider AI dichiarato esattamente in implementazione. Pausa/toggle solo se il maintainer li chiede esplicitamente in futuro, con nuova decisione.
- **AI chat:** cascata provider resta com'è nel comportamento.
- **Report:** pipeline unica automatica. Un report cifrato generato una volta: backup GitHub + backend; dashboard e Muse leggono dallo stesso report/backend. Idempotenza e fallimenti parziali dichiarati.
- **Osservatore PC:** resta, sempre attivo e implicito con l'app aperta, per semplificare Grail: niente impostazioni, niente profili/custom, niente toggle di disattivazione, niente pausa in UI. Serve a rilevare da solo cambiamenti/problemi (RAM, avvio, nuove app/servizi, errori) per avvisi proattivi; nel Task 61 va reso unico rilevatore snello che alimenta la pipeline report senza notifiche doppie, tagliando solo doppioni. Privacy dichiarata nel piano/guida/primo avvio: aprire Grail significa osservatore attivo, per fermarlo si chiude Grail. Pausa/toggle solo se il maintainer li chiede esplicitamente in futuro, con nuova decisione.
- **Automazioni:** n8n/Zapier, coda assenza, promemoria e briefing restano per ora.
- Esecuzione: nessuna implementazione finché il maintainer non dà il via; mappa doppioni e tagli approvati prima delle rimozioni grosse; Task 60 resta il task voce, Task 61 coordina i tagli strutturali senza duplicarlo.

## Configurazione Tailscale in scheda Dashboard (2026-12-18)
- Decisione maintainer: configurazione Tailscale spiegata meglio e raccolta in basso nella scheda Dashboard dell'app, tutto insieme: guida passo passo inclusa attivazione MagicDNS e certificati HTTPS nell'admin Tailscale, verifica locale e arrivo a dashboard con un solo pulsante ma errori separati e chiari per controllo, form con indirizzo Tailscale diretto completo di https:// e pulsante Copia da incollare nella dashboard web.
- Motivo: Tailscale crea la rete privata, ma la dashboard HTTPS richiede il ponte HTTPS `tailscale serve` e i certificati HTTPS abilitati; senza guida completa l'utente resta bloccato su fallback o errori generici. Nel Task 61 niente proiezione di riserva: se il diretto non è pronto, Grail dichiara quale passo manca.
- Solo piano in Task 61, nessuna implementazione prima del via del maintainer.


## Implementazione Task 60/61 (2026-12-18, branch fix-refactoring)
- Mappa doppioni prima dei tagli: `docs/REFACTORING_MAP.md`.
- Voce: solo Gemini Live, microfono verde acceso/rosso spento, nessun fallback; rimossi wake word, Piper, SAPI, trascrizione locale e dipendenze collegate.
- Proiezione: solo Tailscale diretto in dashboard e RustDesk da telefono; rimossi fotogrammi via Render, toggle strada e fallback schermo. Render resta per dati/comandi/report. La crittografia dei fotogrammi diretti resta.
- Occhi e osservatore: sempre attivi e impliciti con Grail aperto, niente toggle/profili/custom; per fermarli si chiude Grail, Stop emergenza resta.
- Report: pipeline unica dallo stesso snapshot verso GitHub, backend/dashboard e riepilogo Muse, esiti parziali dichiarati.
- Tailscale: unico blocco in fondo alla scheda Dashboard con guida MagicDNS/certificati HTTPS, verifica unica con errori separati e form copia indirizzo.
- Comandi: chat, voce Gemini Live, widget, dashboard, AgentLink, Tailscale diretto e automazioni usano stesso catalogo strumenti tipizzati e stessa policy/conferme.
- Riferimento generico Muse in prodotto/repo; riuso strumenti esterni maturi gratuiti, niente surrogati silenziosi.
