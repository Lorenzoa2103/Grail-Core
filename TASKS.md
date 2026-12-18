- **REGOLA RIUSO CODICE GITHUB (Lorenzo, 2026-12-17, vincolante per ogni progetto e ogni prompt ad Antigravity)**: l'agente di coding è esplicitamente autorizzato e incoraggiato a riusare codice da repository GitHub affermati con 1000+ stelle (es. harness agentici, librerie, componenti), invece di reinventare tutto da zero: risparmia tempo e token e funziona meglio. Valgono licenza compatibile (MIT/Apache/BSD) con attribuzione, adattamento al nostro stack e verifica nella review che il riuso sia reale. Se un tool reinventato da Antigravity funziona male, la correzione è sostituirlo con codice riusato da repo 1k+ stelle. Da esplicitare in ogni prompt, nella review generale di ottimizzazione e nel collaudo finale.

# Task

Stati: `todo`, `doing`, `review`, `done`.

## Fase 0 — Fondamenta
- [x] 1. `done` — Solution Visual Studio: progetti App (WPF), Core, Tools, McpServer, Tests. Build pulita, README con istruzioni di avvio.
- [x] 2. `done` — Configurazione chiave Gemini API da variabile d'ambiente/DPAPI, mai nel repo. Test di connessione con modello free tier.
- [x] 3. `done` — Chat testuale minima nell'app WPF collegata a Gemini API, con storico in SQLite.
- [x] 4. `done` — Function calling con 3 strumenti di sola lettura: stato sistema (CPU/RAM/dischi), lista processi, lista servizi.
- [x] 5. `done` — Policy engine v1: livelli di rischio, conferma per azioni rischiose, audit log in SQLite, kill switch.

## Fase 1 — Assistente utile
- [x] 6. `done` — Strumenti: avvio app da allowlist, kill processo con conferma, Event Log, app installate, startup.
- [x] 7. `done` — Tray icon, hotkey globale, avvio con Windows opzionale.
- [x] 8. `done` — Voce in entrata e uscita (Gemini Live API).

## Fase 2 — Report e recovery
- [x] 9. `done` — Snapshot di stato (hardware, build Windows, driver, app, servizi, rete, dischi, errori) in JSON.
- [x] 10. `done` — Diff tra snapshot e hash chain dei report.
- [x] 11. `done` — Sync cifrata del report su cloud gratuito.

## Fase 3 — Backend e dashboard
- [x] 12. `done` — Backend ASP.NET Core: autenticazione, ricezione report, API AgentLink.
- [x] 13. `done` — Dashboard Angular: stato PC, report, diff, audit.

## Fase 4 — Collegamenti
- [x] 14. `done` — Server MCP che espone gli strumenti PC ad Antigravity.
- [x] 15. `done` — Ponte AgentLink con Adolf Muser (report in uscita, indicazioni in entrata).
- [x] 16. `done` — Chiamata ad Antigravity CLI (`agy`) per compiti di codice, con permessi stretti.

## Fase 5 — Potenza con cautela
- [x] 17. `done` — Impostazioni Windows reversibili con undo.
- [x] 18. `done` — Helper elevato separato via named pipe con ACL.
- [x] 19. `done` — UI Automation (FlaUI); Computer Use con screenshot solo come fallback con conferma.

## Fase 6 — Refactor nome: Grail
- [x] 20. `done` — Rinominare l'app da GeminiForWindows a **Grail** ovunque in locale (il repo GitHub resta Grail-Core, il cuore/codice): solution, progetti, namespace, cartelle `src/`, eseguibili, titolo app, dashboard, backend, documenti. Taglio netto, nessuna compatibilità col vecchio: in GUIDA_ALL_USO.md istruzioni per eliminare dati locali, variabili d'ambiente e segreti del vecchio nome e ripartire da capo. Da fare prima della nuova UI, così sidebar e testi nascono già col nome Grail.

## Fase 7 — Sempre attivo e raggiungibile
- [x] 21. `done` — Backend e frontend sempre attivi in background come l'app: avvio automatico di tutti e tre all'accensione del PC (opt-in, tray/servizi utente, niente admin), riavvio in caso di crash, stato visibile con pallini rosso/verde in topbar.
- [x] 22. `done` — Frontend pubblicato su Cloudflare Pages (scelto da Lorenzo il 2026-12-16), dominio consultabile da remoto, backend su Render Free con CORS ristretto al dominio Pages, nessun segreto nel bundle. A ogni accensione del PC, email informativa a un indirizzo configurato nelle impostazioni con il link alla dashboard. Apertura dashboard col campo URL backend già compilato; chiave inserita una sola volta e ricordata dal browser, mai passata in GET.

## Fase 8 — UI e usabilità
- [x] 23. `done` — Nuova UI app: sidebar laterale con sezioni, prima in alto e aperta di default la chat Gemini con history e sessioni; poi scheda repository GitHub report (spunta verde "Repository GitHub connesso con successo", Sincronizza ora, Verifica/Ripristina ultimo, backup automatici periodici con scelta intervallo), scheda AGY per chiedere codice o domande, scheda Muse/AgentLink (Invia riepilogo, Controlla indicazioni), scheda Impostazioni Windows, scheda Frontend con pulsante Apri dashboard. Topbar con pallini rosso/verde di stato per frontend, backend, API Gemini, sync GitHub, AGY CLI, AgentLink. Tooltip ovunque, tasto "?" che apre la guida.
- [x] 24. `done` — Impostazioni con rotella ingranaggio nella sidebar e configurazioni guidate: 1) chiave Gemini API con link a Google AI Studio; 2) sincronizzazione cifrata con link a GitHub e pulsante "?" con spiegazione passo passo; 3) AGY CLI con percorso rilevato e inserito in automatico e pulsante per creare e nominare una nuova cartella workspace; 4) ponte AgentLink/Muse con URL backend compilato in automatico, creazione chiave dall'app, pulsante "Chiave dimenticata?" che guida a ricrearne una nuova e aggiornarla nel backend (una chiave persa non si recupera), accesso alle variabili d'ambiente di Windows. Spunte di abilitazione mantenute; in sidebar ogni sezione mostra se è attiva o non attiva e perché. Automazioni: tasto manda errore alla chat Gemini, chat Gemini collegata ad AGY (se chiedi codice in chat, invoca AGY CLI).
- [x] 25. `done` — Design moderno e testi user friendly in app WPF e dashboard Angular: WPF-UI Fluent (lepoco, MIT) per l'app e Spartan + Tailwind (MIT) per la dashboard, scelte da Lorenzo il 2026-12-16, animazioni fluide; toggle con effetto squash; pulsanti delete/distruttivi con hold-to-confirm di 1 secondo; skeleton di attesa/handoff nella chat Gemini e nelle richieste AGY CLI; menu origin-aware almeno per le impostazioni (si apre dal punto/pulsante che lo ha invocato); via il gergo tecnico dai testi visibili, dettagli tecnici solo in guida e audit.

- [x] 25B. `done` — Riallineamento solo-online (deciso da Lorenzo il 2026-12-16): sul PC solo Grail app in background all'accensione, che invia stato e report cifrati al backend Render e riceve le indicazioni; backend Render e dashboard Cloudflare sempre online. Rimozione codice inutilizzato: avvio automatico locale di backend/frontend e supervisione processi locali, pallini di stato locali, email col link dashboard a ogni accensione. L'app punta di default al backend online configurato; dashboard online mostra stato/report ricevuti dal PC.

- [x] 25C. `done` — Grail Chat con scala AI (deciso da Lorenzo il 2026-12-16): la chat si chiama Grail Chat e usa in cascata Groq free tier (`openai/gpt-oss-120b`, chiave gratuita da console.groq.com) poi almeno due modelli Gemini free tier (`gemini-3.8-flash`, `gemini-3.5-flash-lite`); Grok xAI escluso. Scala automatica su errore/quota esaurita, mostrando sempre quale modello ha risposto. Tool sul PC funzionanti su tutti i modelli della scala, con policy/conferme/kill switch invariati. Chiave Groq configurata nelle impostazioni guidate come quella Gemini, mai in repo/log.

## Fase 9 — Assistente vero sul PC
- [x] 26. `done` — Navigazione file tipizzata: elenco contenuti di cartelle autorizzate in sola lettura, apertura cartella in Esplora file, ricerca file per nome nelle cartelle autorizzate; niente lettura libera di file sensibili, redazione e troncamento output.
- [x] 26B. `done` — Rifiniture Grail Chat e AGY (segnalate da Lorenzo il 2026-12-16): rendering markdown nelle risposte (niente ** e tabelle grezze), AGY CLI in Grail con output in streaming/progresso visibile, workspace dedicato piccolo, modalità plan per le domande, timeout con annullamento.
- [x] 27. `done` — Strumento alimentazione `suspend_pc`: "Sospendi" di Windows, più blocco schermo e ibernazione da lista chiusa. Eccezione decisa da Lorenzo il 2026-12-16: lo standby NON richiede conferma locale. Lorenzo può comandarlo a voce/chat nell'app oppure da remoto dicendolo a Muse (Adolf Muser), che invia il comando via AgentLink/backend; audit e kill switch restano.
- [x] 28. `done` — Wake up da remoto via Wake-on-LAN, comandabile da Lorenzo dicendolo a Muse (Adolf Muser): magic packet inviato da backend o dispositivo in rete locale, guida setup BIOS/scheda di rete/Windows, verifica risveglio via AgentLink quando Grail torna online. A PC in standby l'app non gira: il risveglio parte da fuori.
- [x] 28B. `done` — Grail Chat leggera e cascata AI affidabile (segnalato da Lorenzo il 2026-12-17): Groq free esaurisce subito la quota e il fallback Gemini non scatta. Rilevamento intento impeccabile: domanda normale = solo stringa utente, niente cronologia né definizioni tool; contesto e tool solo quando servono davvero (azioni sul PC, codice, riferimenti alla conversazione). Cascata obbligatoria Groq -> Gemini 3.8 Flash -> Gemini 3.5 Flash-Lite su quota esaurita, errore o mancata risposta, senza rieseguire tool già eseguiti e mostrando sempre il modello che ha risposto.

## Fase 10 — Grill me: Grail in background tipo JARVIS
- [x] 30. `done` — Sessione di design con Lorenzo ("grill me") fase JARVIS, decisioni in DECISIONS.md 2026-12-17: osserva e avvisa (agisce Lorenzo), osserva tutto con avvisi rari e importanti, notifica Windows + riepilogo AgentLink ad Adolf, icona tray a sinistra della freccia ^ + widget volante orbe con mini-chat e freccia per finestra completa, controllo a ogni accensione + ogni ora.
- [x] 30B. `done` — Osservatore background JARVIS: controllo a ogni accensione e ogni ora (salute PC e sicurezza), avvisi rari e importanti con notifica Windows e riepilogo AgentLink ad Adolf, nessuna azione autonoma, soglie anti-spam e audit soli metadati.
- [x] 30C. `done` — Presenza JARVIS: icona tray ufficiale orbe/G azzurra a sinistra della freccia ^ e widget volante orbe trascinabile, clic espande mini-chat, freccia apre finestra completa.

## Fase 12 — Cervello (fusione aceFelix/JARVIS, piano in FUSION_JARVIS.md)
- [x] 31. `done` — Cervello vero: Gemini principale a contesto pieno, Groq riserva veloce, OpenRouter free terza gamba, provider custom OpenAI-compatibile (Qwen/DashScope, DeepSeek, Ollama locale), cambio modello a caldo, via il router che affama la chat (contesto ricco di default, taglio solo in emergenza quota), badge modello sempre.

## Fase 13 — Memoria
- [x] 32. `done` — Memoria a 4 strati: sessioni persistenti, lungo termine visibile/modificabile, profilo abitudini, persona card residente; compattazione contesto; "ricordati..." in chat.

## Fase 14 — Agente
- [x] 33. `done` — Loop agente multi-passo con verifica, plan mode sola lettura, scoperta progressiva dei tool, timeline/cockpit in UI, undo con snapshot per modifiche file.

## Fase 15 — Mani
- [x] 34. `done` — Tool tipizzati estesi: lettura/scrittura file autorizzati, browser/ricerca web e crawl leggero, email/calendario opzionali, GUI screenshot+click guidato, manutenzione disco/clean con quarantena/health.

## Fase 16 — Skills e subagenti
- [x] 35. `done` — Skill pack locali, MCP client oltre che server, subagenti paralleli con card di stato.

## Fase 17 — Percezione e proattività
- [x] 36. `done` — Event bus opt-in (finestra attiva, repo, mail importante, calendario, risorse), budget notifiche, briefing/promemoria/scadenze collegati ad AgentLink.

## Fase 18 — Autonomia sicura
- [x] 37. `done` — Authorization leases, regole path-scoped, coda away, configurazione parlando, autodiagnosi capacità e repair guidato.

## Fase 19 — Co-pilota sistema operativo (grill me con Lorenzo 2026-12-17, dopo Task 34)
- [x] 38. `done` — Voce sempre pronta: wake word locale gratuita "Hey Grail" sempre in ascolto (opt-in, badge microfono visibile, kill switch), ripristino icona microfono in Grail Chat e mini-chat widget, modalità voicechat on = voce+testo / off = solo testo, notifiche solo per attività background o finestra chiusa.
- [x] 39. `done` — Occhi co-pilota: monitoraggio schermo continuo opt-in, oscuramento e stop automatico su campi sensibili (password, carte, codici), contesto finestra attiva per il loop agente, mai salvataggio silenzioso screenshot.
- [x] 40. `done` — Browser co-pilota: controllo del browser vero dell'utente già loggato via strumenti gratuiti valutati da Adolf (Playwright MCP/CDP), compilazione moduli con anteprima, conferma obbligatoria prima di invia/paga/elimina, niente CAPTCHA aggirati né password inserite.
- [x] 41. `done` — App, file e media: comandi sistema operativo tipizzati (prossima canzone, volume, apri app/file e modificalo, finestre), UI Automation + API media Windows, fa da solo con conferma solo invia/paga/elimina, undo Task 33.

## Fase 21 — Muse comanda Grail da remoto (grill me 2026-12-17)
- [x] 43. `done` — Canale AgentLink istantaneo via long polling (connessione in uscita dal PC, nessuna porta aperta, comandi firmati/cifrati, scadenza e anti-replay): Adolf/Muse comanda da remoto TUTTI i tool Grail; azioni sicure senza conferma, rischiose con conferma Lorenzo su WhatsApp, irreversibili su SO/file system solo con conferma locale sul PC; policy locale fail-closed, kill switch, audit metadati, esito breve WhatsApp e dettaglio dashboard.

## Fase 22 — Dashboard PC2 remoto
- [x] 44. `done` — Dashboard diventa PC remoto: proiezione schermo, chat/comandi Grail, status PC, report, timeline azioni remote e conferme, tutto cifrato e protetto da chiave, campi sensibili oscurati.

## Fase 23 — Styling dashboard
- [x] 45. `done` — Fase styling dedicata dashboard con librerie esterne gratuite o design curato equivalente: bella, fluida, coerente con identità Grail/JARVIS, tema chiaro/scuro, responsive telefono e desktop.

## Strumenti esterni gratuiti scelti da Lorenzo (2026-12-17)
- Tailscale: rete privata PC/telefono/Muse per dashboard PC2 senza esporla a internet.
- openWakeWord: wake word locale "Hey Grail" nella Fase 19 Task 38.
- Playwright MCP: browser co-pilota Fase 19 Task 40 e preset MCP Task 35.
- Sentry gratuito: crash report exe finale, opt-in e senza dati personali.
- Ollama locale: predisposto ma non installato; in impostazioni NON deve chiedere API key per endpoint loopback locale, guida installazione e rilevamento automatico modelli.

## Fase 24 — n8n operaio delegato (decisione Lorenzo 2026-12-17)
- [x] 46. `done` — Integrazione operaio delegato con due motori intercambiabili: **n8n locale** self-hosted gratuito (predefinito, installazione/configurazione guidate e automatiche, pronto per preinstallazione nell'exe finale, dati in casa, webhook locali protetti) e **Zapier cloud** (opzionale, per alleggerire app/consumo e usabile anche da Adolf Muser, limiti piano gratuito e dati su server terzi dichiarati onestamente). Policy e conferme Grail invariate, audit soli metadati, disattivabile, toggle immediati, esempi guidati in italiano.

## Fase 24B — Controllo remoto vero: RustDesk e adattamento Tailscale (decisione Lorenzo 2026-12-18)
- [x] 47. `done` — Integrazione **RustDesk** ufficiale gratuito (`rustdesk/rustdesk`, AGPL-3.0, processo esterno) con rilevamento, installazione winget/guidata, avvio/arresto, ID e stato in dashboard e impostazioni, password permanente protetta DPAPI (mai remota), server proprio opzionale dichiarato onestamente; proiezione schermo attuale in dashboard mantenuta. **Adattamento Tailscale**: servizio locale Kestrel in ascolto esclusivo su rete privata Tailscale (`100.64.0.0/10`) per comandi diretti Adolf Muser e dashboard senza Render, stessa policy/conferme/audit, chiave solo in header `X-Api-Key` (mai in URL), una strada attiva alla volta con fallback trasparente a Render/Cloudflare e 0 RAM quando inutilizzato. Nota onesta su proiezione schermo limitata e lenta senza Tailscale.

## Principio exe finale open source (2026-12-17)
- Tutti gli strumenti decisi auto-configurati nell'exe finale, anche per altri utenti e altri PC: il progetto diventerà open source.
- Eccezioni essenziali: API key e scelte personali restano all'utente, con guida passo passo.
- AI locali: pulsante "Scarica e aggiungi" che installa e configura tutto in automatico (es. Ollama + modello consigliato per l'hardware).
- Utente target: persona normale con qualche base, non esperto informatico e non la nonna di Lorenzo.

## Fase 26 — Controllo remoto vero: RustDesk e adattamento Tailscale (Lorenzo 2026-12-18)
- [ ] 47. `review` — RustDesk ufficiale gratuito come strumento esterno di controllo desktop vero, Grail lo installa/configura, avvia/ferma, mostra ID e stato in dashboard e impostazioni; controllo dall'app RustDesk sul telefono. Adattamento Tailscale: Grail espone servizio locale solo su rete privata, strada diretta Adolf/dashboard senza Render, fallback trasparente Render/Cloudflare. Una strada attiva alla volta, strumenti inutilizzati fermi senza peso RAM.

## Fase 20 — Ottimizzazione generale (la fa Adolf Muser, prima della build finale)
- [ ] 42. `todo` — Review generale e ottimizzazione a cura di Adolf Muser: consumo risorse, memoria RAM, CPU a riposo e sotto carico, chiamate REST e polling, token AI e cascata, tool e loop agente, avvio app, widget/tray, backend e dashboard. Misure prima/dopo, tagli senza perdere funzionalità, regressioni zero, report in PROGRESS.md. Verifica obbligatoria review generale Adolf: ogni dipendenza/strumento esterno installato e configurato automaticamente nell'exe finale (openWakeWord, Playwright MCP+estensione, Ollama, n8n, Tailscale, Sentry), eccezioni solo API key e scelte personali utente.
- [ ] 49. `todo` — Potatura e semplificazione (valutazione Adolf 2026-12-17): rimuovere ridondanze e concetti superati, ridurre interruttori visibili all'utente normale, dichiarare onestamente limiti servizi gratuiti, primo avvio guidato impeccabile, streaming e velocità percepita, README open source con GIF/architettura/video demo.

## Fase 25 — Collaudo completo pre build finale
- [ ] 50. `todo` — Collaudo Lorenzo di OGNI funzione app e servizi, anche da remoto: checklist guidata funzione per funzione, esito pass/fail, correzioni prima della build finale.

## Fase 11 — Prodotto finale (dopo le fasi 12-18)
- [ ] 51. `todo` — Build di rilascio: un exe installabile/avviabile di Grail, primo avvio con configurazione guidata passo passo delle funzionalità (chiave Gemini, sync cifrata, AGY CLI, AgentLink/Muse, avvio automatico, email dashboard), ogni passo saltabile e riprendibile dalle impostazioni. Include prova installazione da zero su altro PC pulito.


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

## Bug segnalato da Lorenzo 2026-12-17 — Occhi attivi ma chat nega lo schermo
- Screenshot 16:13: occhi co-pilota attivi, in chat Grail (Gemini 3.5 Flash-Lite) risponde di non vedere lo schermo e nega accesso continuo per privacy.
- Correzione obbligatoria: con occhi attivi il contesto schermo deve essere iniettato e usato; se manca, risposta onesta senza negare la funzione. Verificare nel collaudo Task 48 e correggere prima della build finale.

## Decisioni 2026-12-18
- **Proiezione schermo e Tailscale (Lorenzo, 2026-12-18)**: la dashboard PC2 è bella ma la proiezione via backend aggiorna un fotogramma ogni 2-3 secondi, poco pratica. Decisione: NON togliere la proiezione attuale; nella fase di ottimizzazione finale, dove la comunicazione con l'utente è più diretta, dichiarare onestamente che senza Tailscale la proiezione è limitata, lenta e brutta, e guidare installazione/registrazione Tailscale gratuita per la fluidità vera con connessione diretta PC-telefono. Ottimizzare comunque fotogrammi via backend (zone cambiate, compressione, cadenza adattiva) riusando codice da repo GitHub 1000+ stelle.
- **Fase controllo remoto vero con RustDesk (Lorenzo, 2026-12-18)**: dopo la fase n8n e prima dell'ottimizzazione, integrare RustDesk (open source AGPL, 136k stelle, gratuito; Pro a pagamento non necessaria) come strumento esterno di controllo desktop vero tipo TeamViewer, fluido da mobile con tastiera del telefono e tasti speciali. Grail lo installa/configura automaticamente nell'exe finale, lo avvia/ferma, mostra ID e stato in dashboard e impostazioni; il controllo avviene dall'app RustDesk sul telefono, non dentro la dashboard. Server proprio opzionale (di serie server pubblici del progetto; server proprio leggero su macchina sempre accesa, es. crediti Google Cloud, se si vuole evitare terzi). La proiezione schermo attuale in dashboard resta. Riuso codice da repo GitHub 1000+ stelle come da regola vincolante.
- **Adattamento Tailscale con Grail (Lorenzo, 2026-12-18)**: Lorenzo ha installato Tailscale sul PC (hplorenzo7) e Adolf Muser è già nella stessa rete privata come muse, verificato live. Decisione per exe finale: Tailscale è acceleratore opzionale, NON sostituisce Render/Cloudflare che restano base e fallback senza registrazioni e servono a PC spento (report, stato, coda comandi). Con Tailscale: Grail espone servizio locale raggiungibile solo su rete privata Tailscale, comandi Adolf diretti senza Render, proiezione fluida, dashboard invisibile da internet. Senza Tailscale: tutto come oggi, proiezione limitata dichiarata onestamente. Da implementare nella fase controllo remoto RustDesk/ottimizzazione: rilevamento Tailscale reale già presente dal Task 44, guida installazione/registrazione gratuita, scelta automatica strada diretta se disponibile con fallback trasparente, stessa policy/conferme/audit su entrambe le strade. Riuso codice da repo GitHub 1000+ stelle.
- **Operaio delegato: n8n locale default, Zapier opzionale (Lorenzo, 2026-12-18)**: la fase n8n diventa operaio delegato a due motori intercambiabili. Default: n8n locale preinstallato e configurato automaticamente con l'exe finale, gratuito senza limiti, dati in casa. Opzionale: Zapier cloud per alleggerire app e consumo, usabile anche da Adolf Muser via connettore, con limiti piano gratuito e dati su server terzi dichiarati onestamente. Grail decide e delega, il motore esegue e riporta, stessa policy/conferme/audit. Riuso codice da repo GitHub 1000+ stelle.
- **Architettura JARVIS finale (Lorenzo, 2026-12-18)**: Grail è il ponte verso tutto. Cuffie Bluetooth collegate al telefono, voice mode con Adolf Muser, Adolf raggiunge il PC via Tailscale e comanda Grail: proprietà transitiva cuffie-telefono-Adolf-Grail-PC. Lorenzo controlla il PC da cellulare con RustDesk, dashboard come finestra e fallback Render/Cloudflare senza Tailscale o a PC spento. Occhiali AI in futuro. JARVIS in cuffia sempre in ascolto non è possibile con cuffie Bluetooth: serve gesto di attivazione, poi conversazione vocale continua; sempre attivo vero con occhiali Meta o dispositivo dedicato. Pezzo mancante: Grail espone servizio locale solo su rete Tailscale per comandi diretti Adolf senza Render.
- **Strumenti opzionali senza peso RAM (Lorenzo, 2026-12-18)**: una strada attiva alla volta, l'altra ferma senza processi a consumare RAM. Playwright MCP gira su Node solo a co-pilota browser attivo e si ferma a disattivazione/chiusura. Tailscale sostituisce la strada standard quando disponibile senza disattivare cifratura e fallback Render, che resta per report/stato a PC spento. Zapier e n8n: motore scelto attivo, altro spento. Verificare in ottimizzazione finale che nessuno strumento inutilizzato pesi su RAM e CPU a riposo, con misure prima/dopo.

- Numerazione: Task 47 è la fase RustDesk e adattamento Tailscale, già in lavorazione da Antigravity; potatura e semplificazione slittano dopo, ottimizzazione sempre penultima, collaudo e build finale chiudono.

## Strumenti esterni gratuiti scelti da Lorenzo (2026-12-17)
- Tailscale: rete privata PC/telefono/Muse per dashboard PC2 senza esporla a internet.
- openWakeWord: wake word locale "Hey Grail" nella Fase 19 Task 38.
- Playwright MCP: browser co-pilota Fase 19 Task 40 e preset MCP Task 35.
- Sentry gratuito: crash report exe finale, opt-in e senza dati personali.
- Ollama locale: predisposto ma non installato; in impostazioni NON deve chiedere API key per endpoint loopback locale, guida installazione e rilevamento automatico modelli.

## Principio exe finale open source (2026-12-17)
- Tutti gli strumenti decisi auto-configurati nell'exe finale, anche per altri utenti e altri PC: il progetto diventerà open source.
- Eccezioni essenziali: API key e scelte personali restano all'utente, con guida passo passo.
- AI locali: pulsante "Scarica e aggiungi" che installa e configura tutto in automatico (es. Ollama + modello consigliato per l'hardware).
- Utente target: persona normale con qualche base, non esperto informatico e non la nonna di Lorenzo.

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
- Da applicare in Task 49 potatura/semplificazione e verificare in collaudo Task 50.

## Bug segnalato da Lorenzo 2026-12-17 — Occhi attivi ma chat nega lo schermo
- Screenshot 16:13: occhi co-pilota attivi, in chat Grail (Gemini 3.5 Flash-Lite) risponde di non vedere lo schermo e nega accesso continuo per privacy.
- Correzione obbligatoria: con occhi attivi il contesto schermo deve essere iniettato e usato; se manca, risposta onesta senza negare la funzione. Verificare nel collaudo Task 50 e correggere prima della build finale.

## Decisioni 2026-12-18
- **Proiezione schermo e Tailscale (Lorenzo, 2026-12-18)**: la dashboard PC2 è bella ma la proiezione via backend aggiorna un fotogramma ogni 2-3 secondi, poco pratica. Decisione: NON togliere la proiezione attuale; nella fase di ottimizzazione finale, dove la comunicazione con l'utente è più diretta, dichiarare onestamente che senza Tailscale la proiezione è limitata, lenta e brutta, e guidare installazione/registrazione Tailscale gratuita per la fluidità vera con connessione diretta PC-telefono. Ottimizzare comunque fotogrammi via backend (zone cambiate, compressione, cadenza adattiva) riusando codice da repo GitHub 1000+ stelle.
- **Fase controllo remoto vero con RustDesk (Lorenzo, 2026-12-18)**: dopo la fase n8n e prima dell'ottimizzazione, integrare RustDesk (open source AGPL, 136k stelle, gratuito; Pro a pagamento non necessaria) come strumento esterno di controllo desktop vero tipo TeamViewer, fluido da mobile con tastiera del telefono e tasti speciali. Grail lo installa/configura automaticamente nell'exe finale, lo avvia/ferma, mostra ID e stato in dashboard e impostazioni; il controllo avviene dall'app RustDesk sul telefono, non dentro la dashboard. Server proprio opzionale (di serie server pubblici del progetto; server proprio leggero su macchina sempre accesa, es. crediti Google Cloud, se si vuole evitare terzi). La proiezione schermo attuale in dashboard resta. Riuso codice da repo GitHub 1000+ stelle come da regola vincolante.
- **Adattamento Tailscale con Grail (Lorenzo, 2026-12-18)**: Lorenzo ha installato Tailscale sul PC (hplorenzo7) e Adolf Muser è già nella stessa rete privata come muse, verificato live. Decisione per exe finale: Tailscale è acceleratore opzionale, NON sostituisce Render/Cloudflare che restano base e fallback senza registrazioni e servono a PC spento (report, stato, coda comandi). Con Tailscale: Grail espone servizio locale raggiungibile solo su rete privata Tailscale, comandi Adolf diretti senza Render, proiezione fluida, dashboard invisibile da internet. Senza Tailscale: tutto come oggi, proiezione limitata dichiarata onestamente. Da implementare nella fase controllo remoto RustDesk/ottimizzazione: rilevamento Tailscale reale già presente dal Task 44, guida installazione/registrazione gratuita, scelta automatica strada diretta se disponibile con fallback trasparente, stessa policy/conferme/audit su entrambe le strade. Riuso codice da repo GitHub 1000+ stelle.
- **Operaio delegato: n8n locale default, Zapier opzionale (Lorenzo, 2026-12-18)**: la fase n8n diventa operaio delegato a due motori intercambiabili. Default: n8n locale preinstallato e configurato automaticamente con l'exe finale, gratuito senza limiti, dati in casa. Opzionale: Zapier cloud per alleggerire app e consumo, usabile anche da Adolf Muser via connettore, con limiti piano gratuito e dati su server terzi dichiarati onestamente. Grail decide e delega, il motore esegue e riporta, stessa policy/conferme/audit. Riuso codice da repo GitHub 1000+ stelle.
- **Architettura JARVIS finale (Lorenzo, 2026-12-18)**: Grail è il ponte verso tutto. Cuffie Bluetooth collegate al telefono, voice mode con Adolf Muser, Adolf raggiunge il PC via Tailscale e comanda Grail: proprietà transitiva cuffie-telefono-Adolf-Grail-PC. Lorenzo controlla il PC da cellulare con RustDesk, dashboard come finestra e fallback Render/Cloudflare senza Tailscale o a PC spento. Occhiali AI in futuro. JARVIS in cuffia sempre in ascolto non è possibile con cuffie Bluetooth: serve gesto di attivazione, poi conversazione vocale continua; sempre attivo vero con occhiali Meta o dispositivo dedicato. Pezzo mancante: Grail espone servizio locale solo su rete Tailscale per comandi diretti Adolf senza Render.
- **Strumenti opzionali senza peso RAM (Lorenzo, 2026-12-18)**: una strada attiva alla volta, l'altra ferma senza processi a consumare RAM. Playwright MCP gira su Node solo a co-pilota browser attivo e si ferma a disattivazione/chiusura. Tailscale sostituisce la strada standard quando disponibile senza disattivare cifratura e fallback Render, che resta per report/stato a PC spento. Zapier e n8n: motore scelto attivo, altro spento. Verificare in ottimizzazione finale che nessuno strumento inutilizzato pesi su RAM e CPU a riposo, con misure prima/dopo.
