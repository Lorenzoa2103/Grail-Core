# Mappa doppioni — refactoring tagli netti (Task 60/61)

Data: 2026-12-18. Branch: `fix-refactoring`. Regola: una funzione, una strada, una policy.
Decisioni maintainer: prima mappa, poi tagli, tutto in un branch fix, merge diretto in
`master` a fine lavoro. Riferimento generico **Muse** ovunque.

| Area | Doppioni trovati | Decisione |
|---|---|---|
| Voce | Wake word openWakeWord + SAPI, trascrizione SAPI, TTS Piper/SAPI, coordinatore VoiceReady, sessione Gemini Live parallela | **Rimuovi** vecchia pipeline; resta solo Gemini Live nativo input/output, microfono unica icona verde/rosso, niente fallback |
| Proiezione | Fotogrammi cifrati via Render, Tailscale diretto, toggle strada, RustDesk | **Rimuovi** cifrato Render e toggle; resta Tailscale diretto in dashboard + RustDesk mobile |
| Occhi co-pilota | Toggle/pausa/impostazioni occhi, percorso percezione separato | **Resta** sempre attivo e implicito con app aperta; sola lettura, azioni solo via strumenti tipizzati/Playwright |
| Osservatore PC | Profili/custom/toggle/pausa, rilevazioni duplicate con report/telemetria | **Resta** sempre attivo e implicito; via profili e toggle UI, alimenta pipeline report unica |
| Report | Invio GitHub, invio backend, riepilogo AgentLink separati | **Unifica**: un report cifrato, GitHub + backend, dashboard e Muse dallo stesso artefatto |
| Comandi | Chat, voce, widget, dashboard, AgentLink, Tailscale, automazioni con allowlist/conferme diverse | **Unifica**: stesso catalogo strumenti tipizzati, stessa policy, stesso esito strutturato |
| AI chat | Cascata Gemini/Groq/OpenRouter/custom/Ollama | **Resta** come deciso |
| Automazioni | n8n/Zapier/coda assenza/promemoria/briefing | **Restano** per ora |
| Tailscale config | Guida sparsa tra app, dashboard web, documenti | **Unifica** in fondo alla scheda Dashboard app: guida + certificati HTTPS + verifica unica errori separati + form copia indirizzo |
| Backend/dashboard | Render dati/comandi/report, Cloudflare dashboard, servizio locale Tailscale | Render resta per dati/report/comandi, non per fotogrammi schermo |

## Ordine tagli in questo branch
1. Voce Gemini Live unica (Task 60).
2. Proiezione solo Tailscale + RustDesk mobile; guida Tailscale in scheda Dashboard.
3. Occhi/osservatore impliciti senza toggle UI.
4. Report unico e motore comandi/policy unica (allineamento contratti esistenti).
5. Test, guida, attribuzioni, TASKS/DECISIONS/PROGRESS.
