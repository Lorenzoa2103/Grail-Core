# Third-party notices

Grail riusa librerie e strumenti affermati. Le licenze restano dei
rispettivi autori; questo file è l'attribuzione richiesta e la mappa
onesta di cosa è dentro l'exe, cosa è solo dashboard e cosa è esterno.

## Librerie incluse nell'app .NET

| Componente | Uso | Licenza |
| --- | --- | --- |
| WPF-UI (`lepoco/wpfui`) | UI Fluent WPF | MIT |
| Sentry .NET (`getsentry/sentry-dotnet`) | crash report opzionale | MIT |
| Markdig (`xoofx/markdig`) | rendering Markdown | BSD-2-Clause |
| Microsoft.Data.Sqlite e pacchetti `System.*` Microsoft | SQLite e API Windows | MIT |
| MailKit (`jstedfast/MailKit`) | email IMAP sola lettura | MIT |
| Ical.Net (`ical-org/ical.net`) | calendario ICS sola lettura | MIT |
| agent-desktop (`vercel-labs/agent-desktop`, ~29k stelle) | occhi: lettura albero di accessibilità Windows (UI Automation) via binario nativo incluso in `agent-desktop/` accanto all'exe, chiamato in locale; nessun account/Node/setup utente. Binario upstream non firmato (SmartScreen/Smart App Control possono bloccarlo) | Apache-2.0 |

## Dashboard web

| Componente | Uso | Licenza |
| --- | --- | --- |
| Angular | framework SPA | MIT |
| RxJS | stream reattivi | Apache-2.0 |
| Tailwind CSS | utility CSS | MIT |
| Spartan UI Brain | primitive Angular accessibili | MIT |
| Lucide Icons via ng-icons | icone | ISC / MIT |
| PostCSS, tw-animate-css, tslib | build e animazioni | MIT / MIT / 0BSD |

## Strumenti esterni opzionali, non inclusi nell'exe

Si installano solo su scelta dell'utente dai pulsanti Installa o dai
siti ufficiali, restano processi separati e non vengono ridistribuiti
da Grail:

| Strumento | Licenza o natura |
| --- | --- |
| RustDesk | AGPL-3.0, app ufficiale separata |
| Tailscale | client BSD-3-Clause, servizio dell'utente |
| Ollama | MIT |
| Playwright e Playwright MCP | Apache-2.0 |
| n8n | fair-code, Sustainable Use License: non è open source OSI |
| Zapier | servizio proprietario opzionale |
| Sentry | servizio opzionale con DSN dell'utente |
| Google Gemini Live API | servizio voce opzionale con chiave dell'utente; protocollo WebSocket e token effimeri secondo documentazione ufficiale Google, nessuna libreria Google inclusa in app/dashboard |

## Idee e architettura

- aceFelix/jarvis (Apache-2.0): idee e architettura reimplementate in C#,
  nessun codice Python copiato.
- Muse è il riferimento generico per l'assistente collegato via
  AgentLink; nessun marchio o codice di terzi è incluso per quel ponte.

Prima di ogni release verificare che nuove dipendenze siano aggiunte qui
con licenza compatibile e attribuzione.
