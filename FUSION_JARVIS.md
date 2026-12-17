# Fusione aceFelix/JARVIS in Grail — analisi e fasi

Data: 2026-12-17. Fonte: github.com/aceFelix/jarvis (Apache-2.0, Python, 538 commit, 78 release, docs soprattutto in cinese, sviluppo Windows-first, avviso 2026-12-15: rallentamento release per consolidamento).

## Come è fatto il suo JARVIS

### Cervelli
- 17 fornitori supportati: DashScope/Qwen (default, qwen3.7-plus multimodale, lista 10 modelli Qwen più recenti scaricata a runtime), DeepSeek, Zhipu, Moonshot, Xiaomi MiMo, MiniMax, Tencent, StepFun, Volcengine, Baidu, Huawei, OpenAI, Google AI, Anthropic, xAI, SiliconFlow, servizi custom compatibili.
- Cambio modello a caldo da /models, /think per ragionamento profondo, /mode per permessi.
- Voce realtime richiede chiave DashScope.
- Nessuna cascata automatica gratuita tipo Grail: un modello scelto, pagato o con chiave propria.

### Mani e strumenti (76 tool integrati)
- File, comandi/shell, browser Playwright con crawling, mouse/tastiera/screenshot/finestre con localizzazione visiva, camera, email.
- Loop ReAct: pianifica ed esegue in autonomia più passi; plan mode sola lettura prima di agire.
- Subagenti/teammate in parallelo, MCP, plugin marketplace, skill pack, CLI-Anything.
- Timeline live di ogni tool, cockpit task e web, image cockpit per screenshot.
- Proattivo: briefing, promemoria, scadenze, monitoraggio; percezione contesto con 7 sorgenti evento e budget notifiche.
- Manutenzione: /disk, /clean con quarantena ripristinabile, /health 7 aree, antivirus via SecurityCenter2.
- Autodiagnosi: /health caps prova 13 capacità, /repair reinstalla il mancante con cancelli.
- Sicurezza: permessi 5 livelli, sandbox 4 livelli, audit, keyring, regole path-scoped, authorization leases, coda away, undo con snapshot file, finestra 30s prima invio email.
- Configurazione parlando: 262 voci interrogabili, 72 modificabili dall'assistente con regole.
- Sessione unica multi-superficie: desktop Electron, telefono QR, WeChat.
- Tray residente con particelle arc-reactor, voce turn-by-turn e full-duplex con barge-in.

### Memoria (4 strati)
1. Sessione persistente salvata a ogni turno.
2. Memoria lungo termine visibile/modificabile, "remember ...".
3. Memoria profilo che impara abitudini.
4. Persona card residente P6 sempre in contesto.
Più compattazione contesto.

## Dove combacia con Grail / dove Grail è meglio
Combacia: local-first, tray, voce, osservatore/proattivo, permessi e conferme, audit, kill switch concettuale, MCP, impostazioni guidate, widget/presenza, manutenzione PC in parte.
Grail meglio:
- Backend online Render + dashboard Cloudflare cifrata, report cifrati GitHub con hash chain: il suo è solo locale.
- AgentLink con Muse/WhatsApp e comandi remoti suspend/lock, Wake-on-LAN onesto: lui ha telefono/WeChat ma niente ponte Muse né power remoto così pulito.
- Cascata AI gratuita Groq→Gemini con badge modello: lui presuppone chiave a pagamento.
- Policy fail-closed tipizzata senza shell libera, helper elevato separato UAC, DPAPI: lui ha shell e sandbox, superficie più ampia e rischiosa.
- App nativa WPF leggera, niente Python/Electron da installare; UI italiana semplice.
- Osservatore con anti-spam e riepilogo WhatsApp già disegnato su misura.
Suo meglio: cervello/memoria/loop agente, 76 tool, occhi GUI/browser/camera, skills/plugin/subagenti, proattività e percezione, undo, autodiagnosi, config parlando, manutenzione disco.

## Fasi di fusione proposte (prima dell'exe finale Task 29)
- Fase 12 Cervello (Task 31): Gemini principale contesto pieno, Groq riserva, OpenRouter free terza gamba, provider custom OpenAI-compatibile (include Qwen/DashScope/DeepSeek/Ollama locale), cambio modello a caldo, via router che affama.
- Fase 13 Memoria (Task 32): 4 strati adattati Grail: sessioni, lungo termine editabile, profilo abitudini, persona card residente; compattazione; "ricordati..." in chat.
- Fase 14 Agente (Task 33): loop ReAct multi-passo con verifica, plan mode, tool discovery progressiva, timeline/cockpit in UI, undo snapshot per modifiche file.
- Fase 15 Mani (Task 34): espansione tool tipizzati: lettura/scrittura file autorizzati, browser/web search+crawl leggero, email/calendario opzionali, GUI screenshot+click guidato, manutenzione disco/clean quarantena/health.
- Fase 16 Skills e subagenti (Task 35): skill pack locali, MCP client oltre che server, subagenti paralleli con card stato.
- Fase 17 Percezione e proattività (Task 36): event bus 7 sorgenti opt-in, budget notifiche, briefing/promemoria/scadenze locali collegati ad AgentLink.
- Fase 18 Autonomia sicura (Task 37): authorization leases, regole path-scoped, coda away, config parlando, autodiagnosi capacità e repair guidato.
- Fase 11 finale (Task 29): exe/installer e primo avvio guidato con tutto quanto.

Nota licenza: Apache-2.0 consente riuso con attribuzione; consigliato reimplementare in C# prendendo idee/architettura, non copiare codice Python.
