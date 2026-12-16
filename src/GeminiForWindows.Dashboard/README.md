# GeminiForWindows.Dashboard (Angular)

Dashboard web statica Angular (SPA) per consultare da browser o telefono lo stato del PC, l'elenco dei report cifrati, il diff tra snapshot e l'audit log del backend (`src/GeminiForWindows.Backend`).

## Principi di sicurezza

- **Nessun segreto nel bundle o nel repo**: URL backend e API key (`X-Api-Key`) vengono inseriti dall'utente a runtime.
- **Storage minimo**: la API key resta solo in memoria di default, oppure opzionalmente in `sessionStorage` (mai `localStorage`, mai query string).
- **Zero report in chiaro dal backend**: il backend restituisce solo envelope `AES-256-GCM`; la decifratura e la verifica SHA-256 / hash chain avvengono interamente nel browser via Web Crypto API (`crypto.subtle`) con la passphrase di recovery tenuta **solo in memoria**.

## Avvio locale

Prerequisiti: Node.js 22+ e npm 10+ (in assenza di installazione globale, su Windows con Visual Studio 2026 è già presente Node.js sotto `C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Microsoft\VisualStudio\NodeJs`).

```powershell
cd src/GeminiForWindows.Dashboard
npm ci
npm start
```

Apri `http://localhost:4200`. In locale il backend in modalità `Development` autorizza automaticamente `http://localhost:4200` via CORS (in produzione impostare `BACKEND_CORS_ALLOWED_ORIGINS`).

## Test e Build di produzione

```powershell
cd src/GeminiForWindows.Dashboard
npm test -- --watch=false
npm run build -- --configuration production
```

Output statico pronto per deploy in `dist/gemini-for-windows-dashboard/browser`.

## Deploy statico gratuito (0 €)

- **Render Static Site** (consigliato insieme al backend su Render):
  - Root Directory: `src/GeminiForWindows.Dashboard`
  - Build Command: `npm ci && npm run build -- --configuration production`
  - Publish Directory: `dist/gemini-for-windows-dashboard/browser`
  - Rewrite rule SPA: `/*` -> `/index.html` (`Rewrite`)
- **Cloudflare Pages**: stessi comandi di build e directory `dist/gemini-for-windows-dashboard/browser` (fallback SPA automatico).
- **Backend CORS**: aggiungi l'origine HTTPS della dashboard pubblicata nella variabile d'ambiente `BACKEND_CORS_ALLOWED_ORIGINS` del backend (es. `https://<tua-dashboard>.onrender.com`).
