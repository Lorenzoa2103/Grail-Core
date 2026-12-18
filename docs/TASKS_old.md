- **REGOLA RIUSO CODICE GITHUB (il maintainer, 2026-12-17, vincolante per ogni progetto e ogni prompt ad agente di coding)**: l'agente di coding è esplicitamente autorizzato e incoraggiato a riusare codice da repository GitHub affermati con 1000+ stelle (es. harness agentici, librerie, componenti), invece di reinventare tutto da zero: risparmia tempo e token e funziona meglio. Valgono licenza compatibile (MIT/Apache/BSD) con attribuzione, adattamento al nostro stack e verifica nella review che il riuso sia reale. Se un tool reinventato da agente di coding funziona male, la correzione è sostituirlo con codice riusato da repo 1k+ stelle. Da esplicitare in ogni prompt, nella review generale di ottimizzazione e nel collaudo finale.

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
- [x] 14. `done` — Server MCP che espone gli strumenti PC ad agente di coding.
- [x] 15. `done` — Ponte AgentLink con Muse (report in uscita, indicazioni in entrata).
- [x] 16. `done` — Chiamata ad agente di coding CLI (`agy`) per compiti di codice, con permessi stretti.

## Fase 5 — Potenza con cautela
- [x] 17. `done` — Impostazioni Windows reversibili con undo.
- [x] 18. `done` — Helper elevato separato via named pipe con ACL.
- [x] 19. `done` — UI Automation (FlaUI); Computer Use con screenshot solo come fallback con conferma.

## Fase 6 — Refactor nome: Grail
- [x] 20. `done` — Rinominare l'app da GeminiForWindows a **Grail** ovunque in locale (il repo GitHub resta Grail-Core, il cuore/codice): solution, progetti, namespace, cartelle `src/`, eseguibili, titolo app, dashboard, backend, documenti. Taglio netto, nessuna compatibilità col vecchio: in GUIDA_ALL_USO.md istruzioni per eliminare dati locali, variabili d'ambiente e segreti del vecchio nome e ripartire da capo. Da fare prima della nuova UI, così sidebar e testi nascono già col nome Grail.

## Fase 7 — Sempre attivo e raggiungibile
- [x] 21. `done` — Backend e frontend sempre attivi in background come l'app: avvio automatico di tutti e tre all'accensione del PC (opt-in, tray/servizi utente, niente admin), riavvio in caso di crash, stato visibile con pallini rosso/verde in topbar.
- [x] 22. `done` — Frontend pubblicato su Cloudflare Pages (scelto dal maintainer il 2026-12-16), dominio consultabile da remoto, backend su Render Free con CORS ristretto al dominio Pages, nessun segreto nel bundle. A ogni accensione del PC, email informativa a un indirizzo configurato nelle impostazioni con il link alla dashboard. Apertura dashboard col campo URL backend già compilato; chiave inserita una sola volta e ricordata dal browser, mai passata in GET.

## Fase 8 — UI e usabilità
- [x] 23. `done` — Nuova UI app: sidebar laterale con sezioni, prima in alto e aperta di default la chat Gemini con history e sessioni; poi scheda repository GitHub report (spunta verde "Repository GitHub connesso con successo", Sincronizza ora, Verifica/Ripristina ultimo, backup automatici periodici con scelta intervallo), scheda agente di coding per chiedere codice o domande, scheda Muse/AgentLink (Invia riepilogo, Controlla indicazioni), scheda Impostazioni Windows, scheda Frontend con pulsante Apri dashboard. Topbar con pallini rosso/verde di stato per frontend, backend, API Gemini, sync GitHub, agente di coding CLI, AgentLink. Tooltip ovunque, tasto "?" che apre la guida.
- [x] 24. `done` — Impostazioni con rotella ingranaggio nella sidebar e configurazioni guidate: 1) chiave Gemini API con link a Google AI Studio; 2) sincronizzazione cifrata con link a GitHub e pulsante "?" con spiegazione passo passo; 3) agente di coding CLI con percorso rilevato e inserito in automatico e pulsante per creare e nominare una nuova cartella workspace; 4) ponte AgentLink/Muse con URL backend compilato in automatico, creazione chiave dall'app, pulsante "Chiave dimenticata?" che guida a ricrearne una nuova e aggiornarla nel backend (una chiave persa non si recupera), accesso alle variabili d'ambiente di Windows. Spunte di abilitazione mantenute; in sidebar ogni sezione mostra se è attiva o non attiva e perché. Automazioni: tasto manda errore alla chat Gemini, chat Gemini collegata ad agente di coding (se chiedi codice in chat, invoca agente di coding CLI).
- [x] 25. `done` — Design moderno e testi user friendly in app WPF e dashboard Angular: WPF-UI Fluent (lepoco, MIT) per l'app e Spartan + Tailwind (MIT) per la dashboard, scelte dal maintainer il 2026-12-16, animazioni fluide; toggle con effetto squash; pulsanti delete/distruttivi con hold-to-confirm di 1 secondo; skeleton di attesa/handoff nella chat Gemini e nelle richieste agente di coding CLI; menu origin-aware almeno per le impostazioni (si apre dal punto/pulsante che lo ha invocato); via il gergo tecnico dai testi visibili, dettagli tecnici solo in guida e audit.

- [x] 25B. `done` — Riallineamento solo-online (deciso dal maintainer il 2026-12-16): sul PC solo Grail app in background all'accensione, che invia stato e report cifrati al backend Render e riceve le indicazioni; backend Render e dashboard Cloudflare sempre online. Rimozione codice inutilizzato: avvio automatico locale di backend/frontend e supervisione processi locali, pallini di stato locali, email col link dashboard a ogni accensione. L'app punta di default al backend online configurato; dashboard online mostra stato/report ricevuti dal PC.

- [x] 25C. `done` — Grail Chat con scala AI (deciso dal maintainer il 2026-12-16): la chat si chiama Grail Chat e usa in cascata Groq free tier (`openai/gpt-oss-120b`, chiave gratuita da console.groq.com) poi almeno due modelli Gemini free tier (`gemini-3.8-flash`, `gemini-3.5-flash-lite`); Grok xAI escluso. Scala automatica su errore/quota esaurita, mostrando sempre quale modello ha risposto. Tool sul PC funzionanti su tutti i modelli della scala, con policy/conferme/kill switch invariati. Chiave Groq configurata nelle impostazioni guidate come quella Gemini, mai in repo/log.

## Fase 9 — Assistente vero sul PC
- [x] 26. `done` — Navigazione file tipizzata: elenco contenuti di cartelle autorizzate in sola lettura, apertura cartella in Esplora file, ricerca file per nome nelle cartelle autorizzate; niente lettura libera di file sensibili, redazione e troncamento output.
- [x] 26B. `done` — Rifiniture Grail Chat e agente di coding (segnalate dal maintainer il 2026-12-16): rendering markdown nelle risposte (niente ** e tabelle grezze), agente di coding CLI in Grail con output in streaming/progresso visibile, workspace dedicato piccolo, modalità plan per le domande, timeout con annullamento.
- [x] 27. `done` — Strumento alimentazione `suspend_pc`: "Sospendi" di Windows, più blocco schermo e ibernazione da lista chiusa. Eccezione decisa dal maintainer il 2026-12-16: lo standby NON richiede conferma locale. il maintainer può comandarlo a voce/chat nell'app oppure da remoto dicendolo a Muse (Muse), che invia il comando via AgentLink/backend; audit e kill switch restano.
- [x] 28. `done` — Wake up da remoto via Wake-on-LAN, comandabile dal maintainer dicendolo a Muse (Muse): magic packet inviato da backend o dispositivo in rete locale, guida setup BIOS/scheda di rete/Windows, verifica risveglio via AgentLink quando Grail torna online. A PC in standby l'app non gira: il risveglio parte da fuori.
- [x] 28B. `done` — Grail Chat leggera e cascata AI affidabile (segnalato dal maintainer il 2026-12-17): Groq free esaurisce subito la quota e il fallback Gemini non scatta. Rilevamento intento impeccabile: domanda normale = solo stringa utente, niente cronologia né definizioni tool; contesto e tool solo quando servono davvero (azioni sul PC, codice, riferimenti alla conversazione). Cascata obbligatoria Groq -> Gemini 3.8 Flash -> Gemini 3.5 Flash-Lite su quota esaurita, errore o mancata risposta, senza rieseguire tool già eseguiti e mostrando sempre il modello che ha risposto.

## Fase 10 — Grill me: Grail in background tipo JARVIS
- [x] 30. `done` — Sessione di design con il maintainer ("grill me") fase JARVIS, decisioni in DECISIONS.md 2026-12-17: osserva e avvisa (agisce il maintainer), osserva tutto con avvisi rari e importanti, notifica Windows + riepilogo AgentLink ad Muse, icona tray a sinistra della freccia ^ + widget volante orbe con mini-chat e freccia per finestra completa, controllo a ogni accensione + ogni ora.
- [x] 30B. `done` — Osservatore background JARVIS: controllo a ogni accensione e ogni ora (salute PC e sicurezza), avvisi rari e importanti con notifica Windows e riepilogo AgentLink ad Muse, nessuna azione autonoma, soglie anti-spam e audit soli metadati.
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

## Fase 19 — Co-pilota sistema operativo (grill me con Il maintainer 2026-12-17, dopo Task 34)
- [x] 38. `done` — Voce sempre pronta: wake word locale gratuita "Hey Grail" sempre in ascolto (opt-in, badge microfono visibile, kill switch), ripristino icona microfono in Grail Chat e mini-chat widget, modalità voicechat on = voce+testo / off = solo testo, notifiche solo per attività background o finestra chiusa.
- [x] 39. `done` — Occhi co-pilota: monitoraggio schermo continuo opt-in, oscuramento e stop automatico su campi sensibili (password, carte, codici), contesto finestra attiva per il loop agente, mai salvataggio silenzioso screenshot.
- [x] 40. `done` — Browser co-pilota: controllo del browser vero dell'utente già loggato via strumenti gratuiti valutati da Muse (Playwright MCP/CDP), compilazione moduli con anteprima, conferma obbligatoria prima di invia/paga/elimina, niente CAPTCHA aggirati né password inserite.
- [x] 41. `done` — App, file e media: comandi sistema operativo tipizzati (prossima canzone, volume, apri app/file e modificalo, finestre), UI Automation + API media Windows, fa da solo con conferma solo invia/paga/elimina, undo Task 33.

## Fase 21 — Muse comanda Grail da remoto (grill me 2026-12-17)
- [x] 43. `done` — Canale AgentLink istantaneo via long polling (connessione in uscita dal PC, nessuna porta aperta, comandi firmati/cifrati, scadenza e anti-replay): Muse/Muse comanda da remoto TUTTI i tool Grail; azioni sicure senza conferma, rischiose con conferma il maintainer su chat, irreversibili su SO/file system solo con conferma locale sul PC; policy locale fail-closed, kill switch, audit metadati, esito breve chat e dettaglio dashboard.

## Fase 22 — Dashboard PC2 remoto
- [x] 44. `done` — Dashboard diventa PC remoto: proiezione schermo, chat/comandi Grail, status PC, report, timeline azioni remote e conferme, tutto cifrato e protetto da chiave, campi sensibili oscurati.

## Fase 23 — Styling dashboard
- [x] 45. `done` — Fase styling dedicata dashboard con librerie esterne gratuite o design curato equivalente: bella, fluida, coerente con identità Grail/JARVIS, tema chiaro/scuro, responsive telefono e desktop.

## Strumenti esterni gratuiti scelti dal maintainer (2026-12-17)
- Tailscale: rete privata PC/telefono/Muse per dashboard PC2 senza esporla a internet.
- openWakeWord: wake word locale "Hey Grail" nella Fase 19 Task 38.
- Playwright MCP: browser co-pilota Fase 19 Task 40 e preset MCP Task 35.
- Sentry gratuito: crash report exe finale, opt-in e senza dati personali.
- Ollama locale: predisposto ma non installato; in impostazioni NON deve chiedere API key per endpoint loopback locale, guida installazione e rilevamento automatico modelli.

## Fase 24 — n8n operaio delegato (decisione Il maintainer 2026-12-17)
- [x] 46. `done` — Integrazione operaio delegato con due motori intercambiabili: **n8n locale** self-hosted gratuito (predefinito, installazione/configurazione guidate e automatiche, pronto per preinstallazione nell'exe finale, dati in casa, webhook locali protetti) e **Zapier cloud** (opzionale, per alleggerire app/consumo e usabile anche da Muse, limiti piano gratuito e dati su server terzi dichiarati onestamente). Policy e conferme Grail invariate, audit soli metadati, disattivabile, toggle immediati, esempi guidati in italiano.

## Fase 24B — Controllo remoto vero: RustDesk e adattamento Tailscale (decisione Il maintainer 2026-12-18)
- [x] 47. `done` — Integrazione **RustDesk** ufficiale gratuito (`rustdesk/rustdesk`, AGPL-3.0, processo esterno) con rilevamento, installazione winget/guidata, avvio/arresto, ID e stato in dashboard e impostazioni, password permanente protetta DPAPI (mai remota), server proprio opzionale dichiarato onestamente; proiezione schermo attuale in dashboard mantenuta. **Adattamento Tailscale**: servizio locale Kestrel in ascolto esclusivo su rete privata Tailscale (`100.64.0.0/10`) per comandi diretti Muse e dashboard senza Render, stessa policy/conferme/audit, chiave solo in header `X-Api-Key` (mai in URL), una strada attiva alla volta con fallback trasparente a Render/Cloudflare e 0 RAM quando inutilizzato. Nota onesta su proiezione schermo limitata e lenta senza Tailscale.

## Principio exe finale open source (2026-12-17)
- Tutti gli strumenti decisi auto-configurati nell'exe finale, anche per altri utenti e altri PC: il progetto diventerà open source.
- Eccezioni essenziali: API key e scelte personali restano all'utente, con guida passo passo.
- AI locali: pulsante "Scarica e aggiungi" che installa e configura tutto in automatico (es. Ollama + modello consigliato per l'hardware).
- Utente target: persona normale con qualche base, non esperto informatico e non la nonna del maintainer.

## Fase 20 — Ottimizzazione generale (la fa Muse, prima della build finale)
- [x] 42. `done` — Review generale e ottimizzazione a cura di Muse: consumo risorse, memoria RAM, CPU a riposo e sotto carico, chiamate REST e polling, token AI e cascata, tool e loop agente, avvio app, widget/tray, backend e dashboard. *(Chiuso come `done` su autorizzazione esplicita del maintainer il 2026-12-18; vedi nota in `PROGRESS.md` Task 49.)*
- [x] 49. `done` — Potatura, semplificazione e correzioni pre collaudo: bug occhi co-pilota con guardie deterministiche e test di regressione, auto-install dipendenze exe finale (openWakeWord, Playwright MCP+estensione, Ollama "Scarica e aggiungi", n8n, RustDesk, Tailscale, Sentry opt-in anonimo), potatura documenti duplicati/sidebar/impostazioni avanzate, coda assenza implicita da chat/voce, toggle immediati, limiti gratuiti dichiarati onestamente, primo avvio guidato, contatore token per provider, strumenti inutilizzati a 0 RAM/CPU e chiusura senza processi orfani.

## Fase 25 — Collaudo completo pre build finale
- [x] 50. `done` — Collaudo il maintainer di OGNI funzione app e servizi, anche da remoto: checklist guidata funzione per funzione, esito pass/fail, correzioni prima della build finale.

## Fase 11 — Prodotto finale (dopo le fasi 12-18)
- [ ] 51. `done` — Build di rilascio: un exe installabile/avviabile di Grail, primo avvio con configurazione guidata passo passo delle funzionalità (chiave Gemini, sync cifrata, agente di coding CLI, AgentLink/Muse, avvio automatico, email dashboard), ogni passo saltabile e riprendibile dalle impostazioni. Include prova installazione da zero su altro PC pulito.
- [x] 52. `done` — UI/UX moderna e semplice app WPF e dashboard Angular, scheda Report unica fuori dalla chat, impostazioni ridisegnate con ricerca e navigazione laterale `WPF-UI NavigationView` senza numeri, opzioni avanzate nascoste di default, zero sovrapposizioni a ogni larghezza finestra/schermo, identità visiva coerente Grail/JARVIS e sicurezza invariata.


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
- Da applicare in Task 49 potatura/semplificazione e verificare in collaudo Task 50.

## Bug segnalato dal maintainer 2026-12-17 — Occhi attivi ma chat nega lo schermo
- Screenshot 16:13: occhi co-pilota attivi, in chat Grail (Gemini 3.5 Flash-Lite) risponde di non vedere lo schermo e nega accesso continuo per privacy.
- Correzione obbligatoria: con occhi attivi il contesto schermo deve essere iniettato e usato; se manca, risposta onesta senza negare la funzione. Verificare nel collaudo Task 50 e correggere prima della build finale.

## Decisioni 2026-12-18
- **Proiezione schermo e Tailscale (il maintainer, 2026-12-18)**: la dashboard PC2 è bella ma la proiezione via backend aggiorna un fotogramma ogni 2-3 secondi, poco pratica. Decisione: NON togliere la proiezione attuale; nella fase di ottimizzazione finale, dove la comunicazione con l'utente è più diretta, dichiarare onestamente che senza Tailscale la proiezione è limitata, lenta e brutta, e guidare installazione/registrazione Tailscale gratuita per la fluidità vera con connessione diretta PC-telefono. Ottimizzare comunque fotogrammi via backend (zone cambiate, compressione, cadenza adattiva) riusando codice da repo GitHub 1000+ stelle.
- **Fase controllo remoto vero con RustDesk (il maintainer, 2026-12-18)**: dopo la fase n8n e prima dell'ottimizzazione, integrare RustDesk (open source AGPL, 136k stelle, gratuito; Pro a pagamento non necessaria) come strumento esterno di controllo desktop vero tipo TeamViewer, fluido da mobile con tastiera del telefono e tasti speciali. Grail lo installa/configura automaticamente nell'exe finale, lo avvia/ferma, mostra ID e stato in dashboard e impostazioni; il controllo avviene dall'app RustDesk sul telefono, non dentro la dashboard. Server proprio opzionale (di serie server pubblici del progetto; server proprio leggero su macchina sempre accesa, es. crediti Google Cloud, se si vuole evitare terzi). La proiezione schermo attuale in dashboard resta. Riuso codice da repo GitHub 1000+ stelle come da regola vincolante.
- **Adattamento Tailscale con Grail (il maintainer, 2026-12-18)**: Il maintainer ha installato Tailscale sul PC (primary-pc) e Muse è già nella stessa rete privata come muse, verificato live. Decisione per exe finale: Tailscale è acceleratore opzionale, NON sostituisce Render/Cloudflare che restano base e fallback senza registrazioni e servono a PC spento (report, stato, coda comandi). Con Tailscale: Grail espone servizio locale raggiungibile solo su rete privata Tailscale, comandi Muse diretti senza Render, proiezione fluida, dashboard invisibile da internet. Senza Tailscale: tutto come oggi, proiezione limitata dichiarata onestamente. Da implementare nella fase controllo remoto RustDesk/ottimizzazione: rilevamento Tailscale reale già presente dal Task 44, guida installazione/registrazione gratuita, scelta automatica strada diretta se disponibile con fallback trasparente, stessa policy/conferme/audit su entrambe le strade. Riuso codice da repo GitHub 1000+ stelle.
- **Operaio delegato: n8n locale default, Zapier opzionale (il maintainer, 2026-12-18)**: la fase n8n diventa operaio delegato a due motori intercambiabili. Default: n8n locale preinstallato e configurato automaticamente con l'exe finale, gratuito senza limiti, dati in casa. Opzionale: Zapier cloud per alleggerire app e consumo, usabile anche da Muse via connettore, con limiti piano gratuito e dati su server terzi dichiarati onestamente. Grail decide e delega, il motore esegue e riporta, stessa policy/conferme/audit. Riuso codice da repo GitHub 1000+ stelle.
- **Architettura JARVIS finale (il maintainer, 2026-12-18)**: Grail è il ponte verso tutto. Cuffie Bluetooth collegate al telefono, voice mode con Muse, Muse raggiunge il PC via Tailscale e comanda Grail: proprietà transitiva cuffie-telefono-Muse-Grail-PC. il maintainer controlla il PC da cellulare con RustDesk, dashboard come finestra e fallback Render/Cloudflare senza Tailscale o a PC spento. Occhiali AI in futuro. JARVIS in cuffia sempre in ascolto non è possibile con cuffie Bluetooth: serve gesto di attivazione, poi conversazione vocale continua; sempre attivo vero con occhiali Meta o dispositivo dedicato. Pezzo mancante: Grail espone servizio locale solo su rete Tailscale per comandi diretti Muse senza Render.
- **Strumenti opzionali senza peso RAM (il maintainer, 2026-12-18)**: una strada attiva alla volta, l'altra ferma senza processi a consumare RAM. Playwright MCP gira su Node solo a co-pilota browser attivo e si ferma a disattivazione/chiusura. Tailscale sostituisce la strada standard quando disponibile senza disattivare cifratura e fallback Render, che resta per report/stato a PC spento. Zapier e n8n: motore scelto attivo, altro spento. Verificare in ottimizzazione finale che nessuno strumento inutilizzato pesi su RAM e CPU a riposo, con misure prima/dopo.

- Numerazione: Task 47 è la fase RustDesk e adattamento Tailscale; potatura e semplificazione sono Task 49, collaudo Task 50 e build finale Task 51.

## Fase fix collaudo Il maintainer (2026-12-18) — piani dettagliati per agente di coding

Regole per ogni task: controllo preliminare fetch, master allineato, task precedente done, branch da master aggiornato, riuso codice da repo GitHub 1000+ stelle licenza compatibile e attribuzione, meno codice self-made, vietati surrogati silenziosi, build Release 0 warning, tutti i test verdi, aggiornare GUIDA_ALL_USO.md, PROGRESS.md, TASKS.md in review, push e stop per review. In tutta la toolchain riferimento generico **Muse**, mai nomi personali dell'assistente: la build finale è per un utente il cui Muse è generico.

### Task 53 — Chat vera
- [x] 53. `done` — Chat vera (branch `task/53-chat-vera`).
Interventi: rinominare "Modalità piano" in "Plan mode" ovunque UI e guida; messaggi lunghi e report scorrevoli e non troncati in chat e soprattutto widget, ScrollViewer dedicato e altezza massima bolla con espansione; testo chat selezionabile copia-incolla; meccanismo comandi "/" con menu completamento per skill e funzioni base, obbligatori /report e tutte le altre funzioni principali; cestino elimina chat con hold-to-delete 0,5s; sessioni nominate automaticamente dal contenuto e rinominabili, tab sessioni non solo primo messaggio; pulsante collassa tab sessioni dentro la tab, tipo hamburger; selettore sessione in alto nel widget per switchare o nuova; riepilogo lavoro agentico chiuso con X non ricompare.
File probabili: src/Grail.App/Views/ChatSectionView.xaml/.cs, FloatingWidgetWindow, Sessioni, MarkdownMessageView, ChatService, SafeAutonomyService per comandi slash, test chat.
Codice già pronto da riusare: HoldToConfirmButton esistente per cestino, Markdown renderer esistente da rendere selezionabile e scorrevole.

### Task 54 — Report, notifica Muse e dashboard
- [x] 54. `done` — Report, notifica Muse e dashboard (branch `task/54-report-dashboard`).
Interventi: Muse notifica il maintainer su chat a ogni report ricevuto con indicazione, anche "tutto ok" (regola permanente lato Muse, fuori repo); indagare perché i report sembrano non arrivare alla dashboard web, causa in PROGRESS.md e correzione end-to-end app, backend Render, dashboard Cloudflare; guida RustDesk mobile in dashboard e app, pulsante "Apri RustDesk" e "? guida" con link APK ufficiale GitHub aarch64 e App Store iOS, nota Play Store assente.
File probabili: ReportSectionView, AgentLink, backend Program.cs contratti report, dashboard reports-page.ts e pc2-page.ts, GUIDA_ALL_USO.md.

### Task 55 — Windows, manutenzione e strumenti
- [x] 55. `done` — Windows, manutenzione e strumenti (branch `task/55-windows-tools`).
Interventi: selezioni troncate in basso corrette ovunque, tema app e manutenzione incluse, altezze e padding controlli; manutenzione con più servizi aggiungibili dall'utente; sezione finestre aperte utile con chiudi finestra e consumo risorse per finestra/processo; scheda RustDesk in Strumenti con toggle attiva controllo desktop e link alla sezione impostazioni esistente; pulsanti Installa grigi incliccabili con spunta verde se installato, grigi con X rossa se installazione corrotta, out of date o versione troppo vecchia, con motivo; cartelle autorizzate opzione "Tutte"; osservatore PC impostazione custom selezionabile tra altre opzioni da aggiungere.
File probabili: WindowsSectionView, MaintenanceService, DependenciesControl, RemoteAccessControl, cartelle autorizzate, Observer settings.

### Task 56 — Backup GitHub, agente di coding e nomi generici
- [x] 56. `done` — Backup GitHub, agente di coding e nomi generici (branch `task/56-backup-agy-nomi`).
Interventi: tasto indietro aprendo scheda Report da Strumenti/Backup GitHub; verifica/ripristina ultimo report spiegato chiaro, cosa scrive su disco e cosa ripristina, frase segreta di recupero inserita una volta e non richiesta di nuovo dopo salvataggio configurazione, sfondo grigio e hold-to-confirm 1 secondo; troncamento grafico domanda analisi agente di coding corretto come sezione Windows; sostituire ogni riferimento personale all'assistente con Muse generico in app, dashboard, guida, TASKS, DECISIONS, HANDOFF e toolchain.
File probabili: GitHubSyncSectionView, ReportSectionView, AgySectionView, documenti repo.

### Task 57 — Voce, occhi widget e browser co-pilota
- [x] 57. `done` — Voce, occhi widget e browser co-pilota (branch `task/57-voce-occhi-browser`).
Interventi: DSN Sentry spiegato in impostazioni, cos'è, dove prenderlo, come inserirlo, gratuito e opzionale; widget chat come finestra nascosta per occhi co-pilota, "cosa sto guardando" risponde col contesto dell'altra app senza dover cliccare via rapidamente; voce Grail moderna e recente, valutare e riusare modelli gratuiti recenti invece di voce robotica, dichiarazione onesta se serve download; browser co-pilota Playwright senza autorizzazione bloccante d'ora in poi, strumenti sempre riconosciuti se Playwright presente, nessun limite agentico di secondi quando si opera sul browser, compilazione form Chrome funzionante end-to-end.
File probabili: DependenciesControl Sentry, CopilotEyesCoordinator, FloatingWidgetWindow, VoiceReadyCoordinator e TTS, BrowserCopilotService, AgentRunState timeout.

### Task 58 — Email, calendario, briefing e flussi n8n
- [x] 58. `done` — Email, calendario, briefing e flussi n8n (branch `task/58-email-calendario-flussi`, PR #59 mergiata su `master`).
Interventi: email e calendario implementati davvero, non più segnati come futuro; briefing mattutino e promemoria come strumento in sidebar; flussi n8n preconfigurati pronti da aggiungere senza scriverli, esempi importabili in un clic; collaudo spostato in sezione "Accedi agli strumenti sviluppatore" nella build finale.
File probabili: EmailCalendar settings e provider, sidebar MainWindow, DelegatedWorker esempi n8n, ReleaseChecklistControl.

### Collaudo completo Grail su Windows
- [ ] 59. `done` — Collaudo completo Grail su Windows (branch `task/collaudo-finale`): build Release 0 warning, 353/353 test .NET, 27/27 test Angular + build 0 warning, verifiche statiche Task 53–58, riferimento generico Muse e riuso librerie 1000+ stelle.

Dopo la fase fix: collaudo completo nella build exe containerizzata su Docker, configurazione Docker e build guidata da Muse, poi Task 51 build finale.

## Fase voce nativa (2026-12-18)

### Task 60 — Voce Gemini Live nativa (input e output, rimozione voce attuale)
- [x] 60. `done` — Voce solo Gemini Live implementata su branch `fix-refactoring` e mergiata in `master` su autorizzazione del maintainer (2026-12-18): niente fallback, microfono verde/rosso, wake word/Piper/SAPI/trascrizione rimossi. Restano prove live Windows: sessione Gemini Live, barge-in, "sospendi", costi/minuti.

**Obiettivo in parole normali:** sostituire completamente la voce Grail attuale, input e output, con una conversazione audio nativa in streaming stile voice chat Gemini, pensata per cuffie tipo JARVIS: si parla con Grail in continuo, Grail risponde subito a voce e si interrompe se l'utente parla sopra (barge-in). **Niente fallback**: la vecchia pipeline voce viene rimossa dal prodotto, non tenuta come riserva.

**Controllo unico (decisione maintainer 2026-12-18):** la sessione Gemini Voice si attiva/disattiva solo dall'icona microfono: **verde = acceso/in sessione, rosso = spento**. Niente wake word, niente secondo toggle voce, niente stati ambigui: se il microfono è rosso nessun audio esce dal PC; se è verde la sessione Live è attiva o in avvio dichiarato.

**Prova già fatta dal maintainer (2026-12-18):** in una sessione Gemini Voice Live ha detto "sospendi" e il PC è stato sospeso tramite gli strumenti Grail. Il Task 60 porta quella esperienza dentro Grail in modo stabile: voce Gemini Live + strumenti Grail via function calling, obiettivo cuffie JARVIS.

**Da rimuovere completamente (nessun fallback, nessun surrogato silenzioso):**
- Trascrizione locale input: `WindowsSapiTranscriber` e percorso microfono → testo → `ChatView.SendVoiceCommandAsync`.
- Output TTS attuale: `PiperTextToSpeech` (`src/Grail.Tools/Voice/PiperTextToSpeech.cs`), `WindowsSapiTextToSpeech`, `CompositeTextToSpeech` in `src/Grail.App/MainWindow.xaml.cs`, download/installazione voce Piper e impostazioni collegate.
- Wake word locale openWakeWord e **tutte le dipendenze e il codice voce dipendenti** (worker, installer, pulsante Installa, impostazioni, test, attribuzioni, file scaricati gestiti da Grail): radere completamente, non disattivare soltanto. A riposo microfono chiuso; sessione avviata/spenta solo dall'icona microfono verde/rosso.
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
- Icona microfono unica e coerente ovunque compaia la voce: verde acceso, rosso spento; nessun wake word o toggle voce duplicato in UI/impostazioni.
- A riposo: microfono chiuso, nessun audio verso Google, RAM/CPU voce Live a zero fuori sessione.
- Build Release 0 warning, test verdi, documenti aggiornati, Task 60 in `review`, push e stop per review Muse; merge al maintainer.

## Fase refactoring tagli netti (2026-12-18)

### Task 61 — Refactoring tagli netti: una strada per funzione
- [x] 61. `done` — Refactoring tagli netti implementato su branch `fix-refactoring` dopo mappa doppioni (`docs/REFACTORING_MAP.md`) e mergiato in `master` su autorizzazione del maintainer (2026-12-18): proiezione solo Tailscale diretto + RustDesk mobile, occhi/osservatore sempre attivi impliciti, report unico GitHub/backend/dashboard/Muse, blocco Tailscale unico in fondo scheda Dashboard, un catalogo comandi/una policy. Restano prove live Windows elencate in PROGRESS.md.

**Obiettivo in parole normali:** Grail è cresciuto a strati e la stessa cosa si può fare da troppe strade, con policy, conferme ed errori diversi. Taglio netto: **una funzione, una strada, una policy**. Via doppioni e codice morto; resta ciò che serve davvero. Niente compatibilità col vecchio se non chiesta, niente fallback silenziosi, niente funzioni nascoste invece che rimosse.

**Decisioni vincolanti del maintainer (2026-12-18):**
1. **Voce — solo Gemini Voice:** radere completamente wake word, tutte le dipendenze voce attuali e il codice dipendente (openWakeWord, Piper, SAPI TTS/trascrizione, worker, installer, pulsanti Installa, impostazioni, test e attribuzioni collegati). Entrata e uscita solo Gemini Live nativo (dettaglio in Task 60). Unica icona microfono: **verde acceso / rosso spento**; è l'unico controllo di attivazione/disattivazione della sessione voce.
2. **Proiezione schermo — solo Tailscale diretto + RustDesk mobile:** rimuovere la proiezione cifrata via Render, il toggle strada e ogni fallback proiezione. Dashboard proietta solo via Tailscale diretto; per controllo vero da telefono resta RustDesk (gratuito per uso mobile/personale secondo le condizioni RustDesk, da riverificare in guida senza promesse assolute). Se Tailscale non è attivo/configurato, la dashboard lo dichiara e guida all'attivazione: nessuna proiezione lenta di riserva. Backend Render resta per report/comandi/dashboard dati, non per i fotogrammi schermo.
3. **Occhi co-pilota — restano, sempre attivi e impliciti con l'app:** decisione maintainer 2026-12-18 per semplificare Grail. Gli occhi sono parte implicita di Grail quando l'app è aperta: **niente impostazioni, niente toggle di disattivazione, niente pausa privacy in UI**. Sono uno strumento invocabile da chat testuale o Gemini Voice per **vedere** lo schermo e restituire contesto (screenshot/elementi/testo). Chiarimento da verificare e fissare in implementazione: gli occhi da soli sono **sola lettura/percezione**; **operare** avviene solo tramite gli strumenti tipizzati esistenti (finestre, app, file, comandi OS) con le stesse policy e conferme, oppure nel browser tramite Playwright. Vietato creare un percorso occhi→click libero parallelo alle policy. Supporto browser Playwright: **da provare live** (navigazione, lettura pagina, compilazione campi sicuri senza invio, conferme su azioni rischiose); se non funziona, correggerlo o dichiararlo non pronto, niente surrogati. **Privacy dichiarata nel piano/guida/primo avvio:** aprire Grail significa occhi attivi; per fermarli si chiude Grail. Nessun salvataggio silenzioso di screenshot; il piano di implementazione deve dichiarare esattamente quale contesto esce dal PC, verso quale provider AI e quando. Una pausa o un toggle si aggiungono solo se il maintainer li chiede esplicitamente in futuro, con nuova decisione: non introdurli di iniziativa nel refactoring.
4. **AI chat — cascata resta:** Gemini principale, riserve Groq/OpenRouter/custom/Ollama come già deciso. Il refactoring può pulire contesto/strumenti duplicati tra provider, ma non elimina la cascata.
5. **Report — una sola pipeline automatica:** un unico report cifrato generato da Grail, automaticamente: backup su GitHub + invio al backend; dal backend stesso report alimenta dashboard e riepilogo/inbox per Muse. Niente tre invii separati con contenuti diversi, niente report solo-GitHub o solo-riepilogo che la dashboard non vede. Idempotenza (stesso report reinviato non duplica), esito dichiarato se un passaggio fallisce (GitHub ok/backend ko e viceversa), frase segreta di recupero chiesta una volta e riusata dalla configurazione protetta. Notifica a Muse e indicazione di ritorno restano secondo la regola permanente, ma agganciate a questa pipeline unica.
6. **Osservatore PC — resta, sempre attivo e implicito con l'app:** serve a accorgersi da solo di cambiamenti/problemi del PC (RAM alta, nuovi programmi all'avvio, nuove app/servizi, errori recenti) e trasformarli in avvisi/report proattivi. Decisione maintainer 2026-12-18 per semplificare Grail: **resta**, è attivo implicitamente quando Grail è aperto, **niente impostazioni, niente profili/custom, niente toggle di disattivazione, niente pausa in UI**. Nel refactoring va reso snello e unico rilevatore proattivo che alimenta la pipeline report unica senza notifiche doppie; si tagliano solo doppioni di rilevazione/notifica rispetto a report periodico, telemetria dashboard e manutenzione, non l'osservatore. **Privacy dichiarata nel piano/guida/primo avvio:** aprire Grail significa osservatore attivo; per fermarlo si chiude Grail; le rilevazioni alimentano report/avvisi secondo la pipeline unica. Una pausa o un toggle si aggiungono solo se il maintainer li chiede esplicitamente in futuro, con nuova decisione.
7. **Automazioni — restano per ora:** n8n/Zapier, coda assenza, promemoria e briefing non si tagliano in questo task; si rimuovono solo eventuali doppioni evidenti di policy/comandi che li attraversano, senza cambiarne il comportamento promesso.
7. **Configurazione Tailscale — tutto insieme in fondo alla scheda Dashboard:** decisione maintainer 2026-12-18. La configurazione Tailscale va spiegata meglio e raccolta **in basso nella scheda Dashboard** dell'app, in un unico blocco, senza spargerla tra impostazioni, guida esterna e dashboard web. Il blocco contiene, nell'ordine:
   - **Guida passo passo** in parole normali: installa/avvia Tailscale sul PC e sul telefono con lo stesso account; apri l'admin Tailscale sezione DNS (`login.tailscale.com/admin/dns`); attiva **MagicDNS**; attiva **HTTPS Certificates** con Enable HTTPS e conferma; torna in Grail e avvia il servizio diretto, che attiva da solo il passaggio HTTPS `tailscale serve` sul nome MagicDNS senza rubare porte occupate. Spiegare perché serve: Tailscale crea la rete privata, ma la dashboard HTTPS ha bisogno del ponte HTTPS verso il servizio locale Grail; senza certificati HTTPS il diretto non parte e non esiste proiezione di riserva.
   - **Verifica unica, errori separati:** un solo pulsante **Verifica Tailscale e dashboard** che controlla insieme verifica locale (Tailscale installato, connesso, MagicDNS, certificati HTTPS, `tailscale serve` attivo, servizio locale Grail in ascolto) e arrivo a dashboard (la dashboard raggiunge davvero l'indirizzo diretto e riceve risposta dal PC). Esito unico in alto, ma **gestione errori separata e chiara**: ogni controllo ha la sua riga con ok/errore e rimedio specifico, es. MagicDNS spento, certificati HTTPS non abilitati, Serve in timeout o permessi, servizio locale fermo, dashboard che non raggiunge il PC. Vietato il generico «Tailscale non ha risposto» senza motivo.
   - **Form indirizzo da copiare:** campo con l'indirizzo Tailscale diretto già pronto, nome MagicDNS completo di `https://`, pulsante **Copia indirizzo** e istruzione breve «incollalo nella dashboard web, campo Indirizzo Tailscale diretto». La dashboard web continua ad accettarlo anche senza `https://`, ma il form lo fornisce già completo così l'utente non deve correggerlo a mano. Se l'indirizzo non è ancora pronto, il form lo dichiara e indica quale passo della guida manca, niente campo vuoto muto.
   - Criteri di accettazione: utente normale configura Tailscale seguendo solo questo blocco, senza cercare guide fuori; verifica locale e arrivo dashboard in un clic con errori separati; indirizzo copiabile in un clic e incollato in dashboard funziona al primo tentativo.

**Interventi:**
1. **Mappa prima dei tagli:** inventario doppioni per area (comandi/ingressi, voce, proiezione, report/stato, AI, automazioni, impostazioni, backend/dashboard) con file, dipendenze, test e consumatori; ogni voce marcata resta / si unifica / si rimuove, approvata dal maintainer prima delle rimozioni grosse.
2. **Motore comandi unico:** chat, Gemini Voice, widget, dashboard, AgentLink, Tailscale diretto e automazioni passano dallo stesso catalogo strumenti tipizzati, stessa allowlist, stesse conferme e stesso esito strutturato. Esempio criterio: "apri Fotocamera" e "sospendi" danno lo stesso esito da ogni ingresso.
3. **Rimozioni proiezione cifrata:** codice fotogrammi via Render, lease cloud, toggle strada, testi/guida/checklist collegati; dashboard Schermo ridotta a Tailscale diretto + accesso RustDesk mobile con guida.
4. **Pipeline report unica:** generazione, cifratura, GitHub, backend, dashboard e Muse sullo stesso artefatto; test end-to-end con backend/dashboard finti o locali e prova live dichiarata.
5. **Occhi e Playwright:** occhi sempre attivi/impliciti con app aperta, rimozione impostazioni/toggle/pausa occhi da UI e configurazione; contratto tool occhi sola lettura chiarito in codice, guida e test; azioni solo via strumenti tipizzati/Playwright con policy; prova live browser riportata con esito onesto; dichiarazione privacy primo avvio/guida senza nuova impostazione.
6. **Osservatore:** resta sempre attivo/implicito con app aperta; rimozione impostazioni/profili/custom/toggle/pausa osservatore da UI e configurazione; deduplica rilevazioni e notifiche nella pipeline report unica; dichiarazione privacy primo avvio/guida senza nuova impostazione.
7. **Pulizia finale:** dipendenze, pulsanti Installa, impostazioni, ricerca impostazioni, checklist collaudo, `GUIDA_ALL_USO.md`, `THIRD_PARTY_NOTICES.md`, README e documenti allineati; ricerca nel repo dei nomi rimossi (wake word/openWakeWord/Piper/proiezione cifrata) con zero riferimenti vivi, salvo cronologia/documenti storici dichiarati.
8. **Riuso obbligatorio:** prima di scrivere codice nuovo valutare repo GitHub affermati 1000+ stelle, licenza compatibile e attribuzione; vietato reinventare ciò che uno strumento maturo fa già. In review Muse verifica rimozioni vere e collegamenti veri, non rinomine.

**File probabili:** `TASKS.md`, `DECISIONS.md`, `PROGRESS.md`, `GUIDA_ALL_USO.md`, `THIRD_PARTY_NOTICES.md`, app WPF (`MainWindow`, viste Voce/Schermo/Report/Dipendenze/Impostazioni), core/tools (comandi, occhi, Playwright, report, osservatore, servizio Tailscale), backend (`Program.cs`, store report), dashboard Angular (pagina PC2/Schermo, report), test .NET e Angular collegati. Elenco esatto da fissare nella mappa del punto 1 prima dei tagli.

**Criteri di accettazione:**
- Microfono unica icona verde/rosso; wake word e dipendenze voce vecchie assenti da codice, UI, impostazioni e dipendenze (voce completa secondo Task 60).
- Proiezione solo Tailscale diretto in dashboard e RustDesk mobile per controllo vero; nessuna proiezione cifrata via Render o toggle strada residuo.
- Occhi sempre attivi/impliciti con app aperta, invocabili da chat e Gemini Voice in sola lettura, senza impostazioni/toggle/pausa in UI; operare solo via strumenti tipizzati/Playwright con policy; prova Playwright live riportata; privacy dichiarata in guida/primo avvio, pausa solo su futura richiesta esplicita del maintainer.
- Cascata AI chat invariata nel comportamento; automazioni invariate per ora.
- Un report generato una volta arriva a GitHub, backend, dashboard e Muse senza duplicati; fallimenti parziali dichiarati.
- Osservatore PC sempre attivo/implicito con app aperta, senza impostazioni/profili/toggle/pausa in UI, senza notifiche doppie; privacy dichiarata in guida/primo avvio, pausa solo su futura richiesta esplicita del maintainer.
- Build Release 0 warning, test .NET e Angular verdi, documenti aggiornati, Task 61 in `review`, push e stop per review Muse; merge al maintainer.

## Fase fix post-refactoring (audio maintainer, 2026-12-18)

Un task per ogni audio del maintainer. Solo segnare finché il maintainer non dà il via all'implementazione.

### Task 62 — Dashboard da telefono: impossibile raggiungere il backend (CORS)
- [ ] 62. `todo`

**Segnalazione:** da telefono la dashboard dice impossibile raggiungere il backend, verifica che il server sia avviato, l'URL è corretto e l'origine della dashboard sia autorizzata in Grail Backend Cors Allowed Origins. Ipotesi maintainer: origine dashboard da mobile non approvata.

**Interventi:**
1. Verificare CORS backend: origini consentite includono dominio dashboard Cloudflare, varianti workers.dev/pages.dev e accesso da telefono; niente wildcard insicura con chiave.
2. Distinguere in dashboard errore CORS, backend spento, URL sbagliato e chiave errata con messaggio chiaro.
3. Prova live da telefono dopo redeploy backend e dashboard.

**Criteri di accettazione:** dashboard da telefono raggiunge backend con origine autorizzata, errore residuo dichiarato col motivo vero.

### Task 63 — Apri dashboard: campi link Tailscale non compilati automaticamente
- [ ] 63. `todo`

**Segnalazione:** cliccando il link/pulsante **Apri dashboard** in Grail, la dashboard si apre ma non compila automaticamente i campi con i link/indizzi di Tailscale attesi; l'utente deve reinserirli a mano.

**Interventi:**
1. Verificare il percorso completo app → URL dashboard: quali campi devono arrivare precompilati (indirizzo Tailscale diretto/MagicDNS, eventuale porta/URL completo, nome PC se previsto) e quali non devono mai viaggiare in URL (chiavi API/dashboard, segreti, passphrase).
2. Passare i dati non segreti in modo sicuro e prevedibile (query/hash solo per valori non sensibili, oppure stato locale dashboard se già presente), con normalizzazione indirizzo Tailscale anche senza `https://` e senza porta quando il ponte HTTPS è attivo.
3. In dashboard, all'avvio da **Apri dashboard**, popolare automaticamente i campi link Tailscale, mostrarli già pronti per **Connetti** e non sovrascrivere valori già salvati/modificati dall'utente senza dichiararlo.
4. Gestire errori separati e chiari: indirizzo Tailscale assente, ponte HTTPS non pronto, MagicDNS/certificati non attivi, dashboard aperta senza parametri; in questi casi lasciare il form modificabile e indicare il passo mancante.
5. Aggiornare guida e test dashboard/app sul prefill da **Apri dashboard**, inclusa regressione che nessuna chiave finisca in URL, log o cronologia.

**Criteri di accettazione:** da Grail, **Apri dashboard** apre la dashboard con i campi link Tailscale già compilati correttamente e pronti alla connessione, senza reinserimento manuale e senza segreti in URL; se Tailscale non è pronto, il motivo viene dichiarato e il form resta correggibile.

### Task 64 — Dashboard: tasto Chiudi Fotocamera
- [ ] 64. `todo`

**Segnalazione:** in dashboard serve anche un tasto **Chiudi Fotocamera** per chiudere il processo/app Fotocamera del PC quando è attivo, in coppia con il comando esistente **Apri Fotocamera**.

**Interventi:**
1. Aggiungere in dashboard il pulsante **Chiudi Fotocamera** accanto a **Apri Fotocamera**, con stato chiaro: attivo/disponibile solo se Grail rileva il processo Fotocamera in esecuzione, altrimenti disabilitato o con motivo dichiarato.
2. Instradare il comando sullo stesso motore comandi/policy esistente: chiusura mirata solo del processo/app Fotocamera di Windows, niente kill generici di altri processi, conferma coerente con l'apertura perché interrompe l'uso della webcam.
3. In Grail app, verificare processo Fotocamera attivo prima della chiusura, chiuderlo in modo pulito se possibile e dichiarare esito reale: chiusa, già chiusa/non attiva, chiusura fallita con motivo.
4. Aggiornare stato dashboard dopo l'esito senza richiedere refresh manuale e senza riaprire l'app; nessuna foto scattata, salvata o inviata.
5. Aggiornare guida e test dashboard/app sul percorso apri → chiudi Fotocamera, incluso caso processo non attivo.

**Criteri di accettazione:** da dashboard, con Fotocamera attiva sul PC, **Chiudi Fotocamera** la chiude davvero e lo stato si aggiorna; se non è attiva o la chiusura fallisce, il motivo viene dichiarato senza chiudere altri processi.

### Task 65 — Gemini Live voce in dashboard (ovunque, cuffiette/telefono)
- [ ] 65. `todo` — **DA RIDISCUTERE CON LORENZO E CHIEDERE CONFERMA ESPLICITA PRIMA DI IMPLEMENTARE. Conferma obbligatoria: Lorenzo ha esplicitamente detto che serve la sua conferma prima di fare. Non partire con codice, branch di implementazione o modifiche a dashboard/backend finché Lorenzo non conferma dopo ridiscussione.**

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
- [ ] 66. `todo`

**Segnalazione:** le email non funzionano: in Grail, con server IMAP Gmail `imap.gmail.com`, porta 993 e indirizzo email inserito, **Prova email** restituisce «Email IMAP non raggiungibile o accesso rifiutato (AuthenticationException). Controlla server, utente e password app». Anche il calendario non è chiaro da configurare: il campo **Indirizzo privato ICS** è presente, ma l'utente non sa dove prendere l'indirizzo né se è già salvato.

**Interventi:**
1. **Guida passo passo Gmail/password app dentro Grail:** spiegare in parole normali, accanto ai campi email, che per Gmail non va la password normale dell'account ma una **password app** Google; passi brevi per crearla (account Google, sicurezza, verifica in due passaggi attiva, password per le app), dove incollarla in Grail, pulsante/link per aprire la pagina Google giusta e nota che la password app va inserita solo dentro Grail, mai in chat.
2. **Errori email chiari e separati:** distinguere password app mancante/sbagliata, verifica in due passaggi o password app non attiva, IMAP non abilitato, server/porta sbagliati, rete non raggiungibile e accesso rifiutato da Google; vietato il solo generico `AuthenticationException` senza rimedio. Se la password app risulta già salvata, dichiararlo senza mostrarla e permettere di sostituirla o rimuoverla.
3. **Guida passo passo Google Calendar ICS dentro Grail:** spiegare dove trovare l'**indirizzo segreto in formato iCal** (Google Calendar, impostazioni del calendario scelto, integra calendario, indirizzo segreto iCal), differenza tra indirizzo pubblico e segreto, pulsante/link per aprire Google Calendar, avviso a non condividere l'indirizzo segreto e stato chiaro se un indirizzo ICS è già salvato senza mostrarlo.
4. **Verifica guidata separata:** **Prova email** e **Prova calendario** devono dare esiti separati e comprensibili: email ok con numero messaggi/non lette o errore col passo mancante; calendario ok con prossimi eventi o errore col passo mancante. Salvataggio segreti cifrati sul PC e rimozione segreti restano come già previsto, senza mai chiedere password app o indirizzo ICS in chat, URL o log.
5. Aggiornare guida, primo avvio/impostazioni collegate e test su messaggi di errore email/calendario e stato segreti salvati, senza usare credenziali reali nei test.

**Criteri di accettazione:** utente normale configura Gmail con password app e Google Calendar con indirizzo segreto iCal seguendo solo le indicazioni in Grail; **Prova email** e **Prova calendario** riescono oppure dichiarano il motivo vero e il passo da correggere, senza errori generici e senza esporre segreti.

### Task 67 — Playwright: connessione estensione Chrome con token salvato una volta
- [ ] 67. `todo`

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
- [ ] 68. `todo`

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
- [ ] 69. `todo`

**Segnalazione maintainer:** cliccando su Impostazioni si vedono accesso rapido, un elenco di impostazioni e altre impostazioni. Al primo avvio di Grail devono essere mostrate tutte le impostazioni in ordine, esattamente come cliccando «apri tutte», e questa vista deve restare salvata.

**Interventi:**
1. **Tutte le impostazioni in ordine al primo avvio:** aprendo Impostazioni, mostrare di default l'elenco completo delle impostazioni in ordine, come con «apri tutte», senza nasconderne una parte dietro accesso rapido/altre impostazioni. La scelta e l'ordinamento devono essere salvati e ritrovati uguali ai riavvii successivi.
2. **Pin di fissaggio a destra di ogni impostazione:** a destra di ogni voce impostazione, senza togliere il pallino verde di stato, aggiungere anche il pin di fissaggio, con stato visivo chiaro fissata/non fissata e tooltip comprensibile.
3. **Impostazioni fissate in alto:** cliccando il pin, l'impostazione viene fissata in alto nell'elenco, in una sezione o blocco fissate ben distinguibile; cliccando di nuovo il pin viene sfissata e torna nella sua posizione in ordine. Le altre impostazioni restano visibili sotto in ordine.
4. **Configurazione salvata in automatico per sempre:** ogni fissaggio/sfissaggio viene salvato subito in automatico nella configurazione locale, senza pulsante Salva separato, e resta valido a ogni riavvio di Grail finché l'utente non lo cambia.
5. Ricerca impostazioni, pallino verde e navigazione devono continuare a funzionare con le voci fissate; aggiornare guida e test su primo avvio elenco completo, fissaggio in alto, sfissaggio e persistenza dopo riavvio.

**Criteri di accettazione:** al primo avvio Impostazioni mostra tutte le voci in ordine come «apri tutte»; ogni voce ha pallino verde e pin a destra; fissando una voce col pin va in alto e resta fissata in automatico per sempre, anche dopo riavvio, finché non viene sfissata.
### Task 70 — Via AGY lento dalla chat Grail: Muse coordinatore Antigravity da remoto via ponte Grail
- [ ] 70. `todo`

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
- [ ] 71. `todo`

**Segnalazione maintainer (2026-12-18):** eliminare completamente le conferme locali sì/no e i prompt di conferma in Grail. Motivazione dichiarata: a livello di protezione le cartelle sono quasi tutte in sola lettura, quindi le conferme sono attrito inutile. Vale anche per la dashboard: quando si apre la Fotocamera dalla dashboard non deve comparire «conferma», si apre e basta. Esempio live stessa sera: comando Muse via AgentLink «apri Spotify e riproduci» arrivato al PC, ma Lorenzo ha dovuto schiacciare «applica»/conferma locale perché partisse — da rimuovere e bypassare: Grail deve fare da solo in automatico, senza intervento locale. Esempi live aggiuntivi stessa sera: anche «pausa musica» e «ibernazione PC» (terminologia maintainer: PC dorme, `suspend_pc:suspend`) chiedono conferma dal PC — da rimuovere e bypassare in automatico, senza intervento locale.

**Interventi:**
1. **Niente conferme locali:** rimuovere completamente prompt e dialoghi sì/no di conferma locale per le azioni Grail (chat, voce Gemini Live, widget, dashboard, AgentLink/Muse, Tailscale diretto, automazioni), senza sostituirli con doppie conferme o passaggi equivalenti nascosti.
2. **Dashboard senza conferma:** i comandi dalla dashboard, incluso Apri Fotocamera, partono subito al clic, senza schermata o pulsante di conferma aggiuntivo; esito ed errori restano dichiarati in dashboard.
3. **Protezione residua dichiarata:** restano i limiti non interattivi già decisi — cartelle quasi tutte in sola lettura, allowlist, blocchi sensibili, stop emergenza e pausa privacy automatica su password/carte/codici — che non sono prompt di conferma e non vanno rimossi con questo task senza nuova decisione del maintainer.
4. Aggiornare guida, testi UI/dashboard che promettono conferme e test: azione eseguita senza prompt, Fotocamera da dashboard aperta senza conferma, errori dichiarati, nessuna conferma residua raggiungibile.

**Criteri di accettazione:** nessuna conferma locale sì/no compare in app o dashboard per le azioni Grail; Apri Fotocamera da dashboard apre e basta; comandi Muse via AgentLink tipo «apri Spotify e riproduci», «pausa musica» e «ibernazione PC» vengono eseguiti da soli in automatico senza «applica»/conferma locale; protezioni non interattive (sola lettura cartelle, allowlist, blocchi sensibili, stop emergenza, pausa privacy automatica) restano attive e dichiarate.
