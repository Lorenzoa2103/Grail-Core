# Plan — architettura vigente

> Riordino 2026-12-19: piano storico in `docs/PLAN_old.md`. Qui solo l'architettura attuale.
> Dettaglio doppioni/strade: `docs/REFACTORING_MAP.md`. Decisioni: `DECISIONS.md`.

## Cos'è Grail

Assistente «umano» sul PC Windows: app desktop C#/WPF in background all'accensione,
chat e voce come porta d'ingresso, strumenti PC tipizzati, occhi solo su richiesta
esplicita, osservatore implicito separato, report unico automatico, ponte AgentLink verso Muse,
dashboard web come finestra remota, RustDesk da telefono.

## Componenti

- **Grail.App** (WPF): chat cascata AI (Gemini/Groq/OpenRouter/custom+Ollama),
  voce solo Gemini Live (microfono verde/rosso), widget/tray, impostazioni guidate,
  scheda Strumenti, scheda Report unica, occhi su richiesta via agent-desktop incluso
  (albero accessibilità, nessuna immagine, nessuna scansione continua), osservatore implicito separato.
- **Grail.Core / Grail.Tools**: motore comandi tipizzati e policy unica per tutti gli
  ingressi (chat, voce, widget, dashboard, AgentLink, Tailscale diretto, automazioni),
  memoria, snapshot/report, backup GitHub cifrato, email IMAP/calendario ICS sola lettura,
  browser Playwright MCP ufficiale, n8n/Zapier operaio delegato.
- **Grail.Backend** (Render Free): dati, comandi e report per dashboard e AgentLink.
  Niente proiezione schermo via backend.
- **Grail.Dashboard** (Angular, Cloudflare): stato, chat/comandi, report, proiezione
  solo Tailscale diretto, guida RustDesk mobile. Chiave ricordata dal browser, mai in URL.
- **Ponte Antigravity** (Task 70): Muse coordina `agy -p --output-format stream-json`
  da remoto (prompt/continuazione/eventi/stop tipizzati), chat Grail senza AGY.
- **Servizio locale Tailscale**: proiezione e comandi diretti via MagicDNS/HTTPS
  (`tailscale serve`), blocco configurazione unico in scheda Dashboard.
- **Exe finale**: single-file self-contained via Docker (`docs/BUILD_DOCKER.md`),
  dipendenze auto-installate, primo avvio guidato, collaudo in strumenti sviluppatore.

## Lavoro rimanente

Fase fix post-refactoring Task 62–71 in `TASKS.md` (65 con conferma obbligatoria;
70 ponte Antigravity implementato in review, fattibilità in `DECISIONS.md`), poi
collaudo Windows completo e release v1.0.1.
