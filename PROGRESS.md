# Progress — solo stato attuale

> Riordino 2026-12-19: diario completo Task 1–61 in `docs/PROGRESS_old.md`.
> Qui solo lo stato da cui ripartire. Voci nuove in alto, esiti e numeri, niente log lunghi.

## Branch fix/unslop — restyling UI Liquid Glass JARVIS + Fluent Mica (2026-12-21, non mergiato)

- Solo grafica/layout/token, zero modifiche a logica, API, policy, strumenti, AgentLink, Playwright, occhi, voce o flussi.
- **Dashboard (`src/Grail.Dashboard`)**: Liquid Glass JARVIS + Dark Bento Glow, tema scuro di default (`#050a14` con mesh statica ciano/viola sobria, zero animazioni continue a riposo), card vetro liquido (`backdrop-filter: blur(18px)`), accenti HUD ad angolo solo su hero e cornice schermo, capsula voce verde/rossa leggibile (`#047857` / `#dc2626`), griglia Bento asimmetrica (Salute/Osservatore/Promemoria + Occhi/Rete + RustDesk 8 col / Report 4 col), header compatto e nav mobile 5 tab senza clipping né wrap su `STOP EMERGENZA`. Tema chiaro mantenuto.
- **Widget voce (`FloatingWidgetWindow`)**: Liquid Glass JARVIS con riflesso speculare superiore, alone orbe dinamico (ciano riposo / verde voce attiva / rosso kill switch), pulsante e badge microfono verde/rosso ben visibili.
- **App WPF (`src/Grail.App`)**: Windows 11 Fluent Mica pulito (`WindowBackdropType="Mica"`), `GrailCardStyle` arrotondato `10`, `UiStatusPalette` ora adattiva chiaro/scuro (contrasto leggibile su Mica scura), `TopStatusBarControl`, `ChatSectionView`, `GeminiLiveControl` e `DependenciesControl` (`MaxWidth="940"`) ripuliti.
- **Librerie riusate (1000+ stelle, zero nuove dipendenze)**: Angular 22 (MIT), Tailwind CSS 4 (MIT), Lucide Icons via `@ng-icons/lucide` (ISC), Spartan UI Brain (MIT), WPF-UI 4.3.0 (MIT).
- **Verifiche**: `npm run build` ok (warning budget bundle preesistente 539.69 kB vs 500 kB); `dotnet build Grail.App.csproj -c Release --no-restore` ok (0 warning, 0 errori); `dotnet test` (`Task7477HoldSlashSkillTests` + `Task6869AutoSettingsTests`) 12/12 verdi; `record.js --check` 19/19 link, 11/11 campi, 64/64 handler, 6/6 route, 24/24 file preservati; screenshot headless Edge prima/dopo su PC2 desktop scuro/chiaro, mobile 390px, Report e Stato PC.
- **Problemi aperti / non eseguiti**: `ng test` bloccato da errore TS2339 preesistente in `gemini-live.service.spec.ts:15` (`toBeTrue` non presente in Vitest, file non toccato); screenshot runtime reali WPF/widget non catturati (nessuna sessione UI interattiva).
- **Prossima mossa**: prova visiva WPF su desktop Windows e review maintainer su `fix/unslop` prima di eventuale merge.

## Token voce dashboard rifiutato — schema strumenti (2026-12-20)

- Dopo il fix permessi, Google rifiutava la creazione del token e la
  dashboard incolpava la chiave. Causa: catalogo strumenti in formato JSON
  Schema libero dentro `bidiGenerateContentSetup` del POST `auth_tokens`:
  tipi minuscoli e `additionalProperties` su `browser_fill_fields`, campo
  estraneo allo Schema Google (proto) e assente nello strumento dell'app.
- Fix su master autorizzato: tipi proto maiuscoli
  (`OBJECT`/`STRING`/`INTEGER`/`BOOLEAN`) in catalogo backend e dashboard,
  `additionalProperties` rimosso (mappa `values` OBJECT come in app), 36
  strumenti invariati. Errore Google ora visibile in forma sicura: solo
  `error.status/message` strutturati, chiave/token oscurati, niente corpo
  grezzo.
- Test aggiornati: schema senza `additionalProperties`/tipi minuscoli,
  dettaglio Google visibile con chiave oscurata, spec dashboard allineata.
  Build/test .NET non eseguiti senza SDK; resta prova live dashboard dopo
  redeploy automatico backend+frontend.

## Permessi voce dashboard — fix su master (2026-12-20)

- Causa: il token effimero Gemini Live conteneva una
  `bidiGenerateContentSetup` parziale senza `fieldMask`; Google usa
  interamente la setup del token e ignora `systemInstruction`/`tools`
  inviati dal browser. La voce dashboard partiva senza strumenti e Gemini
  rispondeva di non avere permessi, mentre la voce in app dichiara tutto il
  ToolRegistry.
- Fix: istruzioni e catalogo strumenti sicuri bloccati nella setup del
  token backend (`GeminiLiveDashboardToolCatalog` in Grail.Core), con gli
  stessi nomi/argomenti del PC: Fotocamera apri/chiudi, occhi, Playwright
  leggi/naviga/clicca/compila/schede/indietro, media, sistema, file
  autorizzati, email/calendario, web. Dashboard TypeScript allineata.
  Esecuzione invariata via canale comandi dashboard → PC, stessa
  PolicyEngine: allowlist, blocchi sensibili, sola lettura e kill switch
  restano; niente conferme locali, ibernazione Windows vera mai da remoto.
- Attesa esito comandi vocali portata a 25s (massimo canale); stato
  pending/dispatched dichiarato come ancora in corso, mai come riuscito.
- Test aggiornati: token con istruzioni/strumenti e senza strumenti Google
  aggiuntivi, spec dashboard con Fotocamera/occhi/Playwright. Build/test
  .NET e Angular da verificare nei limiti dell'ambiente; resta prova live
  dashboard dopo redeploy automatico backend+frontend. Merge su master
  autorizzato direttamente dal maintainer il 2026-12-20.

## Branch fix/gemini-live-playwright — prova 3 RoboForm (2026-12-20, non mergiato)

- Causa campi non testuali invisibili: lo snapshot Playwright interno passava
  dal limite generico MCP di 4.000 caratteri; nella pagina RoboForm i campi
  dopo «User ID» venivano tagliati prima del parser. Ora snapshot interno
  fino a 250.000 caratteri ed errori Playwright fino a 100.000, sempre
  parsati/redatti prima del modello; limite generico MCP invariato.
- Parser/matcher: gruppo radio/checkbox, opzioni combobox/listbox anche senza
  ref, switch/menu item, min/max slider; `Sex=Male`, combobox per opzione
  (anche Italia→Italy), checkbox sì/no, slider numerico validati prima di
  scrivere. Riepilogo pagina elenca campi sicuri con ruolo, gruppo e opzioni.
- «Credit Card Type» resta bloccato come campo legato alla carta anche senza
  numero, ma ora l'errore lo dichiara come blocco privacy esplicito. Restano
  bloccati password, carte, IBAN, OTP, documenti e segreti; niente scritture
  ambigue, niente ripiego Windows per HTML, nessun invio automatico.
- Plan mode: richiesta browser diretta e specifica con Playwright/
  `browser_fill_fields` non distruttiva esegue subito; piano esplicito,
  plan mode manuale e azioni distruttive restano protetti.
- Test mirati aggiunti per snapshot lungo, radio/combobox/checkbox/slider,
  tipo carta bloccato, opzione sconosciuta e plan mode. Build/test .NET non
  eseguiti in ambiente Linux senza SDK; resta rebuild e prova live Windows.
  Nessun merge senza approvazione maintainer.

## Task 72/73 (implementati in locale, review, 2026-12-19)

- **Task 72 causa dimostrata nel codice**: `src/Grail.Dashboard/public/_headers`
  serviva `Permissions-Policy: camera=(), microphone=(), geolocation=()`.
  `microphone=()` vieta il microfono all'origine stessa: Chrome rifiuta
  `getUserMedia` senza popup, su telefono e PC, anche col permesso sito già
  su «Consenti». Fix `microphone=(self)`; richiesta solo al clic e subito
  dentro il gesto; stati distinti (mai chiesto, popup in attesa, consentito,
  negato nel popup, bloccato impostazioni, assente/occupato, contesto non
  sicuro) con lettura Permissions API; «Consenti» già dato senza falso
  negato (se il browser rifiuta lo stesso, errore vero dichiarato); guida
  sblocco impostazioni sito telefono+PC in dashboard e guida.
- **Task 73 causa dimostrata nel codice**: collegamento estensione pigro in
  modalità `--extension`, ma `ConnectAsync` dichiarava connesso dopo solo
  handshake/tools-list: falso connesso e guasto rimandato al primo comando,
  con stato residuo «connesso» a ogni comando successivo. Fix: prova live
  `browser_tabs` prima di dire connesso; fallita = causa distinta col punto
  esatto di rottura (estensione assente/non rispondente, Chrome
  chiuso/profilo sbagliato, nessuna scheda concessa, token mancante/rifiutato,
  timeout estensione, MCP non avviato), processo MCP residuo chiuso;
  ricollegamento automatico al comando successivo (leggi pagina, schede,
  navigazione, click, compilazione, download, comandi grezzi
  `mcp__playwright__*` se co-pilota configurato) con token salvato riusato;
  Disconnetti manuale rispettato; preset MCP generico non toccato.
- File: dashboard `_headers`, `gemini-live.service.ts` (+spec), `pc2-page.ts`;
  Core `BrowserCopilotService.cs`, `BrowserCopilotModels.cs`,
  `PlaywrightExtensionToken.cs` (diagnostica); test
  `Task73PlaywrightProbeTests.cs`; guida, TASKS, PROGRESS. Nessun file
  eliminato, nessun segreto, riferimento generico Muse.
- Verifiche eseguite: `npm ci`, build Angular produzione ok (`_headers`
  corretto nel dist; solo warning budget bundle preesistente), spec
  `gemini-live` 10/10, suite dashboard 38/42 con 4 fail preesistenti in
  `backend-api.service.spec.ts` (fallisce anche da solo, file non toccati).
  Build/test .NET NON eseguiti: SDK 10 non installabile in questo ambiente
  (quota disco, `No space left` nonostante spazio libero dichiarato);
  controlli statici C# (bilancio graffe/parentesi, riferimenti, diff-check).
- Resta live: redeploy dashboard + popup consenso telefono/PC (primo clic,
  Consenti già dato, negato, bloccato); Chrome reale Playwright (profilo
  giusto/altro profilo, Chrome chiuso poi riaperto, leggi pagina e comandi
  preconfigurati con token già inserito, scheda non concessa), build/test
  .NET su Windows. Muse revisiona e segna `done`.

## Task 74 + 77 implementati localmente, in review (2026-12-19)

- **Task 74**: causa nel codice = Task 71 aveva sostituito il pulsante con un
  `ui:Button` a clic e rimosso controllo+stile hold. Ripristinati da cronologia
  Git locale (`55e73f3^` controllo, `c1308f1^` stile) `HoldToConfirmButton` con
  animazione avanzamento, solo su «Verifica ultimo report» (1s, rilascio prima
  annulla, completato esegue una volta, guard anti-doppio, esito dichiarato anche
  backup non configurato). Nessuna conferma generica reintrodotta.
- **Task 77**: causa menu = colori generici/traslucidi senza stile selezione
  dedicato. Brush slash opachi ad alto contrasto chiaro/scuro + item style
  hover/selezionato in chat e widget, testo a capo. Causa skill = slash diventava
  messaggio generico, istruzioni solo via `load_skill` opzionale e catalogo omesso
  in emergency quota: ora slug esplicito nelle opzioni, Grail carica le istruzioni
  complete nel system prompt del turno (anche emergency, anche piano
  approvato/modificato), fail-closed dichiarato se skill non attiva/modificata.
- File: App (controllo hold, tema/App brush, GitHubSync, ChatSection,
  FloatingWidget), Core (AgentModels, ChatService, SkillService), test
  `Task7477HoldSlashSkillTests`, guida, TASKS/PROGRESS. Nessun file eliminato.
- Verifiche: solo statiche in ambiente Linux (parsing XAML, grep riferimenti/
  handler/risorse, triplo controllo eliminazioni). **Build/test .NET NON eseguiti**
  (installazione SDK fallita per quota disco nonostante spazio libero dichiarato;
  WPF comunque da verificare su Windows). Resta: build/test Windows, prova live
  hold (rilascio/completamento/esito) e menu slash chiaro/scuro + skill slash
  normale/emergency. Muse revisiona e segna `done`.
## Task 75/76 — occhi agent-desktop (2026-12-19, mergiato su master 2026-12-20)

- Task 75: diagnosi codice AgentLink, causa del salto riportato non dimostrata
  (nessun log/orario/evento nel clone) → nessuna modifica codice per 75.
  Plausibili non provati: long poll 20 s vs timeout client 30 s con cold
  start Render, rete/standby PC, loop fermo dopo 401/disabled senza watchdog,
  comando lungo in serie nel loop, 429, TTL comandi 120 s. Evidenza mancante
  elencata in TASKS.md Task 75.
- Task 76: occhi solo agent-desktop Vercel Labs (Apache-2.0, ~29k stelle)
  binario nativo incluso `agent-desktop/agent-desktop.exe` (fetch script
  v1.4.1 + SHA256, build-exe zip, attribuzione THIRD_PARTY_NOTICES), snapshot/
  get/list-windows invisibili, drill-down, assestamento Electron fino a ~25 s,
  limite testo 2048 caratteri dichiarato con numeri, campi secure esclusi,
  pausa privacy invariata. Rimossi screenshot occhi senza fallback:
  `ScreenVisionService`, `CaptureScreenTool`, `WindowsCopilotScreenProbe`,
  `ui_capture_screenshot_fallback`, `AnalyzeImageAsync`, fallback vision.
  Proiezione dashboard Tailscale/RustDesk separata e mantenuta
  (`CaptureProjectionFrame`); colonna DB storica `sent_screenshot_to_vision`
  resta solo compatibilità schema, sempre 0.
- Fix occhi su richiesta 2026-12-20 (decisione maintainer dopo prova live):
  scansione continua rimossa perché sopra il tetto CPU 3% gli occhi non erano
  mai attivi; niente tetto CPU alzato. Ora stato `Ready`, lettura solo da
  domanda chat/voce, strumento `get_screen_context` o pulsante singolo esplicito;
  nessun contesto schermo iniettato senza richiesta e nessuna lettura per
  correggere una negazione del modello fuori da una domanda sullo schermo.
  Pausa privacy riverificata dal vivo a ogni richiesta/azione browser, così non
  resta bloccata tornando su finestra normale. Osservatore PC separato invariato.
  Test aggiornati: zero probe a inizializzazione/settings/blocco agente, una
  lettura per richiesta, recupero dopo pausa privacy. Build/test .NET da
  verificare su Windows dal maintainer (ambiente Linux senza SDK/WPF).
- Fix prova live 2026-12-20: (1) occhi "agent-desktop non presente nel
  pacchetto" in run da Visual Studio: il fetch era un passo manuale e la
  cache stava in `artifacts/runtime`, che `build-exe.ps1` svuota. Ora cache
  in `.grail-cache/agent-desktop` (gitignored), la build Windows scarica
  agent-desktop da sola se manca (SHA256 verificato, warning onesto se la
  rete manca, opt-out `-p:GrailSkipAgentDesktopFetch=true`) e lo copia
  accanto all'exe in output dev e publish; anche `build-exe.ps1` lo scarica
  da solo se assente. (2) "apri blocco note e scrivi un hello world in
  rust" dirottato in Modifica file ("non trovato nelle cartelle
  autorizzate"): il detector OS ora non intercetta app note + scrivi,
  resta all'agente (`os_open_app` + `ui_set_control_text`); aprire l'app
  da sola resta deterministico, file veri invariati. Test regressione
  `OsCopilotDetectorAppWriteTests`. Build/test .NET NON eseguiti qui
  (SDK assente in ambiente Linux): maintainer pull branch e rebuild,
  prima build scarica agent-desktop, poi test occhi VS Code e Blocco note.
- Fix build 2026-12-20: unico errore vero CS1729 in
  `CopilotEyesCoordinator` (return pausa privacy rimasto a 8 argomenti dopo
  rimozione campi vision dal record, ora 5); gli altri errori screenshot
  (tipi AgentDesktop mancanti, interfaccia CaptureScreenshot, argomenti
  MainWindow scalati) erano cascata da Core non compilato/DLL vecchie.
  Triplo controllo ripetuto: nessun riferimento vivo ai file/tipi rimossi in
  codice, csproj/solution/scripts/config, test/docs (solo assert negativi e
  note storiche). Build/test .NET NON eseguiti:
  installazione SDK bloccata da quota ambiente, Linux/WPF. agent-desktop
  Windows non eseguito live. Prossima mossa: maintainer builda su Windows dal
  branch, prova VS Code («cosa sto guardando? riassumimi cosa fa questo
  file»), Blocco note/Impostazioni, limite onesto e password; merge solo dopo
  sua approvazione esplicita.

## Fase fix Task 62–71 mergiata su master (2026-12-19)

- PR mergiate in sequenza autorizzata: #71 Task 66/67, #72 Task 62–64,
  #73 Task 68/69, #74 Task 65, #75 Task 71, #76 Task 70. Master finale
  `bb02bee` prima di questo aggiornamento documenti. Task 62–71 `done` in
  TASKS.md con verdetto (review statica; build/test .NET e prove live NON
  eseguiti in ambiente Linux).
- Conflitti risolti in merge: PROGRESS/guida uniti tenendo tutte le voci;
  aggancio token 67–68 corretto (scheda Browser semplificata salva il token
  cifrato una volta sola via `SaveExtensionToken`, prima era solo-sessione e
  il primo collegamento da Strumenti sarebbe fallito); Chiudi Fotocamera (64)
  tenuto senza conferma (71) rimuovendo policy/conferma dal tool e dal
  servizio; ponte Antigravity (70) vince sul vecchio AGY in chat (servizio e
  tool vecchi cancellati) e i prompt ponte eseguono subito senza conferma
  locale (71, via tier/descrittore con conferma); menu impostazioni Task 69
  mantenuto contro la rinomina etichetta ponte; disconnessione browser
  manuale (68) rispettata contro niente-conferme (71).
- Resta: `GEMINI_API_KEY` una volta sola sul backend Render, redeploy
  backend+dashboard, collaudo Windows completo (build/test .NET, prove live
  Gemini Live/telefono, Tailscale, Playwright primo+secondo collegamento,
  Fotocamera, ponte agy, niente-conferme, riavvio/persistenza), poi v1.0.1.

## Task 66/67 (mergiati, PR #71) (branch task/66-67-email-playwright)

- Task 66: guide passo passo in Impostazioni → Email e calendario (Gmail password app
  con verifica in due passaggi + pulsanti Google; Google Calendar indirizzo segreto iCal
  vs pubblico + pulsante impostazioni), errori email/calendario separati in parole normali
  (`EmailCalendarDiagnostics`, mai generico `AuthenticationException`), stato segreti
  salvati senza mostrarli, sostituzione/rimozione singola, Prova email/calendario con
  esiti separati. Riuso MailKit/Ical.NET esistenti (MIT, 1k+).
- Task 67: meccanismo ufficiale verificato (microsoft/playwright-mcp): token per profilo
  mostrato dall'estensione, variabile `PLAYWRIGHT_MCP_EXTENSION_TOKEN` nell'ambiente del
  processo figlio con `--extension`. Collega al browser lo chiede una volta sola, salvato
  DPAPI, riusato a ogni avvio, sostituisci/rimuovi, errori separati (estensione assente,
  token mancante/rifiutato, Chrome chiuso/profilo sbagliato, MCP non avviato); token mai
  in URL/argomenti/config/log/report/dashboard, incluso in redazione segreti.
  Aggancio Task 68: scheda browser semplificata in Strumenti riusa servizio/snapshot
  esistenti, nessun secondo flusso token.
- File: Integrations (diagnostica/servizio/provider), GuidedSettings XAML+code,
  BrowserCopilot (token store/diagnostica/servizio/modelli/controllo), Mcp (ambiente
  runtime trasporto), MainWindow, GUIDA_ALL_USO, test `Task6667EmailPlaywrightTests`.
  Conflitti possibili: GuidedSettings/BrowserCopilotControl/MainWindow con filoni
  62-64/68/69; McpClientService/Stdio transport condivisi.
- Verifiche statiche (niente build/script repo da istruzioni): XAML parse XML ok,
  handler XAML presenti, riferimenti simboli ok, nessun segreto reale in test.
  Resta prova live: Gmail+Calendar reali; Chrome reale primo collegamento con token,
  riavvio Grail e secondo collegamento senza reinserirlo, navigazione/lettura.
## Task 62–64 dashboard (mergiati, PR #72)

- **Task 62 CORS/telefono**: backend autorizza di default origini HTTPS
  Cloudflare `*.workers.dev`/`*.pages.dev` (incluse anteprime, stessa regola
  del servizio diretto Tailscale), niente wildcard generico/cookie, chiave
  sempre obbligatoria; domini personalizzati via
  `GRAIL_BACKEND_CORS_ALLOWED_ORIGINS` esatta. Dashboard distingue con sonda
  `no-cors` su `/health`: CORS bloccato vs backend irraggiungibile (URL
  sbagliato/spento/rete) vs chiave errata 401.
- **Task 63 Apri dashboard**: prefill nel frammento URL solo dati non segreti
  (backend, indirizzo Tailscale diretto o nome MagicDNS se ponte HTTPS non
  pronto, nome PC) via `DashboardLaunchUrlBuilder`; dashboard compila i
  campi, dichiara valori già salvati mantenuti e passo mancante, ripulisce
  l'URL; nessuna chiave in URL/log/cronologia.
- **Task 64 Chiudi Fotocamera**: nuovo tool `os_close_camera` stessa
  policy/conferma di Apri Fotocamera (nessuna conferma nuova), chiusura
  pulita mirata solo finestra/processo Fotocamera Windows con verifica
  esito (chiusa/già chiusa/fallita), stato `camera_running` in telemetria,
  pulsante dashboard con badge attivo/non attivo e refresh automatico.
- File: backend CORS/contratti, Core (builder launch, OsCopilot, telemetria),
  Tools (tool + backend Windows), App (Apri dashboard, telemetria),
  Dashboard (session prefill, diagnosi errori, PC2), test C#/Angular,
  guida/README. Dettaglio nella PR.
- Verifiche statiche (Linux): grep coerenza tool/endpoint/campi telemetria,
  bilancio graffe file toccati, nessun segreto/nome personale nel diff.
  **Build/test .NET e Angular NON eseguiti** (niente dotnet in questo
  ambiente; nessun build/script del repo lanciato). Resta prova live:
  redeploy backend+dashboard, accesso da telefono, Apri dashboard con
  Tailscale pronto/non pronto, apri→chiudi Fotocamera su Windows.
## Task 65 — Gemini Live in dashboard (mergiato, PR #74)

- Confermato dal maintainer e implementato su branch `task/65-gemini-live-dashboard`
  da `master` `e64a404`, PR verso `master` non mergiata.
- Backend: `POST /api/pc2/gemini-live/token` (solo ruolo client/dashboard) conia un
  token effimero Google usa-e-getta (1 uso, ~1 min per iniziare, vincolato a modello
  Live + AUDIO + trascrizioni, scadenza = tetto sessione) usando `GEMINI_API_KEY`
  dall'ambiente server, configurata una volta sola; chiave vera mai in browser/URL/log/audit.
  Senza chiave/quota/rete: errore dichiarato col passo, chat testuale resta.
  Tetto sessione default 15 min (`GRAIL_GEMINI_LIVE_MAX_SESSION_MINUTES`, max 30).
- Dashboard: microfono unico verde acceso/rosso spento in Grail Chat (PC2), permesso
  microfono una volta, audio streaming browser/telefono cuffiette (PCM 16 kHz in,
  24 kHz out, barge-in), trascrizioni solo a schermo in memoria, contatore minuti +
  tetto con spegnimento automatico, stop immediato col rosso e con Stop emergenza,
  nessuna registrazione salvata. WebSocket nativo motivato (stessi frame dell'app
  desktop, nessuna nuova dipendenza/lockfile) invece di SDK `@google/genai`.
- Strumenti voce (sottoinsieme tipizzato del catalogo: stato, processi, salute PC,
  media, `suspend_pc` suspend/lock, apri app, finestre, email/calendario/briefing,
  ricerca web, apri URL) instradati su `sendPc2Command` esistente: stesso canale
  dashboard → PC e stessa policy, esito rimandato a Gemini. Niente duplicazione
  Render/Tailscale: token solo da backend Render, comandi sulla strada esistente.
- File: `src/Grail.Backend/GeminiLive/GeminiLiveTokenService.cs` (nuovo),
  `src/Grail.Backend/Program.cs`, `src/Grail.Backend/Models/BackendContracts.cs`,
  `src/Grail.Dashboard/src/app/services/gemini-live.service.ts` (+ spec, nuovi),
  `backend-api.service.ts` (+ spec), `models/backend.models.ts`, `pages/pc2-page.ts`,
  `tests/Grail.Tests/Task65GeminiLiveDashboardTests.cs` (nuovo), `GUIDA_ALL_USO.md`,
  `THIRD_PARTY_NOTICES.md`, `TASKS.md`, `PROGRESS.md`.
- Verifiche: solo statiche (import/endpoint/coerenza nomi strumenti-argomenti col
  catalogo, nessun segreto reale in test/log/URL dashboard). Build/test non eseguiti
  in questo ambiente per istruzione del maintainer.
- Resta: impostare `GEMINI_API_KEY` sul backend una volta sola + redeploy, poi prova
  live da telefono con cuffiette (conversazione, comando vocale sul PC, rosso stop,
  tetto sessione) prima di segnare `done`.
## Task 71 — Niente conferme locali (mergiato, PR #75)

- Fatto su branch `task/71-niente-conferme`: rimossi prompt sì/no, hold-to-confirm
  (app+dashboard), conferma inline dashboard, tier WhatsApp/locale comandi remoti,
  pulsante Applica AgentLink (indicazioni auto-applicate), anteprima+conferma
  browser/file/config conversazionale, attesa conferma coda assenza, dialogo MCP.
  Chat/voce/widget/dashboard (Fotocamera inclusa)/AgentLink/Tailscale/automazioni
  eseguono subito. Unica eccezione: vera ibernazione Windows `hibernate` con
  conferma locale e mai da remoto (`suspend`=PC dorme e `lock`=blocco schermo
  senza conferma, anche da remoto).
- Restano protezioni non interattive: cartelle sola lettura, allowlist, blocchi
  sensibili/CAPTCHA, stop emergenza, pausa privacy password/carte/codici.
- Verifiche statiche grep (niente build/test eseguiti in questo ambiente):
  `MessageBoxButton.YesNo` solo hibernate; campi protocollo conferma rimossi
  (colonne DB backend legacy scritte 0/NULL); test aggiornati a esecuzione
  immediata. Firma comandi remoti bumpata a `v2`.
- Aperti: prova live Windows (chat/voce, dashboard Fotocamera, AgentLink
  Spotify/pausa/ibernazione auto, Tailscale, hibernate locale/remoto negato);
  cancellazione 3 file morti via connettore (hold WPF/dashboard, Win32 handler).
## Task 70 — Ponte Antigravity (mergiato, PR #76)

- Fattibilità 2026-12-19 (dettaglio in `DECISIONS.md`): strada scelta `agy -p`
  ufficiale headless `--output-format stream-json` (NDJSON init/step_update/result,
  `conversation_id`, `--continue`/`--conversation`, credenziali cached dopo login
  una volta, `--mode plan|accept-edits`, `--print-timeout`). Remote Control = UI
  umana non API (scartato), CDP community fragile (scartato), `agy-remote` MIT
  sotto 1000 stelle = modello non dipendenza. Nessun candidato 1k+ per il ponte:
  ponte sottile su CLI ufficiale + guard/runner/audit/policy esistenti; Tailscale
  41k stelle BSD già canale diretto.
- Fatto: AGY rimosso da chat (tool `run_antigravity_cli`, router codice, delega
  `/agy`, banner progresso; niente fallback), ponte Core
  (`AntigravityBridgeService` + parser stream-json: sessione singola in background,
  eventi a blocchi seq, continuazione, stop kill albero, timeout, errori onesti
  assente/non autenticata/quota/non risponde), comandi remoti tipizzati Muse
  `antigravity_prompt/continue/status/events/stop` in `RemoteCommandExecutor`
  (AgentLink + Tailscale diretto, stessa policy/audit), scheda app trasformata in
  stato ponte (installato/autenticato/ultima sessione + stop + configurazione),
  test con doppio finto agy (`Task70AntigravityBridgeTests`).
- Verifiche: solo statiche in ambiente Linux (grep riferimenti, XAML parse);
  build/test .NET non eseguiti qui. Resta prova live PC con agy autenticata:
  tempi avvio, prompt vero, continuazione, stop, formato eventi reale.
- Conflitti possibili con filoni paralleli: policy/conferme (Task 71: prompt ponte
  è `DestructiveOrAdmin` e segue `PolicyEngine`, eredita la rimozione conferme),
  impostazioni guidate/scheda (Task 69: solo testi ponte toccati), dashboard
  (nessuna modifica: comandi passano dal canale esistente).

## Stato al 2026-12-19 (notte)

- `master` a `04f9122`: Task 1–61 `done`, refactoring tagli netti mergiato (PR #69),
  review statica completa post-refactoring con fix su master (`bf2741a`, `b610260`, `311b5d9`).
- Release v1.0.0 pubblicata (zip/exe/SHA256). v1.0.1 dopo fase fix + collaudo Windows.
- Fase fix post-refactoring Task 62–71: via dato dal maintainer, eccetto 65 (conferma
  obbligatoria) e 70 (verifica fattibilità obbligatoria).
- Verifiche già fatte (ambiente Linux): Angular 29/29, build Angular ok (warning bundle),
  XAML parse ok. Build/test .NET su Windows ancora da fare nel collaudo.
- Prove live 2026-12-18 sera: AgentLink ok; Playwright `browser_navigate` fallito subito
  senza dettaglio (estensione/scheda da riverificare, Task 67); ogni comando Muse→Grail
  richiede conferma locale (Spotify/pausa/ibernazione) → Task 71 deve toglierle tutte.

## Task 68/69 (mergiati, PR #73)

- Branch `task/68-69-automatico-impostazioni` da `master` `e64a404`, PR verso
  `master` non mergiata. Task 65/70 non toccati.
- Task 68: scheda Browser semplificata in Strumenti (Collega al browser,
  Disconnetti manuale salvato, campo/stato token agganciati al servizio
  esistente; salvataggio protetto permanente del token resta Task 67, qui
  token solo di sessione via variabile ufficiale Playwright MCP, mai
  mostrato/loggato/URL), ricollegamento browser automatico se già
  configurato, proiezione dashboard attiva di default salvo spegnimento
  manuale salvato, Muse in ascolto all'avvio, RustDesk attivo di default
  se installato e non spento a mano, cartelle Tutte di default al
  primissimo avvio con scelta salvata, backup attivo di default se
  configurato con spegnimento manuale salvato. Mai configurate spente e
  guidate, errori dichiarati senza bloccare l'app.
- Task 69: Impostazioni tutte in ordine come «apri tutte» (via menu accesso
  rapido/altre impostazioni, tema in testa alla pagina), vista salvata, pin
  a destra di ogni voce accanto al pallino di stato, fissate in alto,
  sfissa torna in ordine, salvataggio automatico per sempre, ricerca ok.
- Test nuovi `Task6869AutoSettingsTests`; verifiche statiche XAML parse,
  handler e nomi. Nessuna build eseguita in ambiente Linux: resta prova
  live Windows (build/test .NET, riavvio/persistenza, browser/RustDesk/
  proiezione/backup veri) nel collaudo.

## Prossima mossa

Impostare `GEMINI_API_KEY` una volta sola sul backend Render, redeploy
backend+dashboard, collaudo Windows completo post-fix, poi release v1.0.1
con approvazione del maintainer.
