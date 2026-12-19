# Grail.Dashboard (Angular)

Dashboard web statica Angular (SPA) per consultare da browser o telefono lo stato del PC, l'elenco dei report cifrati, il diff tra snapshot e l'audit log del backend (`src/Grail.Backend`).

## Principi di sicurezza

- **Nessun segreto nel bundle o nel repo**: la API key (`X-Api-Key`) viene inserita dall'utente a runtime e mai passata in GET o nell'URL (eventuali parametri sensibili nell'URL vengono ignorati e rimossi).
- **URL backend precompilato senza segreti**: all'avvio la dashboard legge `/runtime-config.json` (generato a build time da `GRAIL_DASHBOARD_BACKEND_URL` su Cloudflare Pages) oppure usa `http://localhost:5080` in locale.
- **Storage minimo**: la API key viene inserita una sola volta e ricordata in `sessionStorage` per la sessione del browser (o solo in RAM deselezionando la spunta; mai `localStorage`). Il pulsante *Disconnetti* azzera subito chiave e passphrase.
- **Zero report in chiaro dal backend**: il backend restituisce solo envelope `AES-256-GCM`; la decifratura e la verifica SHA-256 / hash chain avvengono interamente nel browser via Web Crypto API (`crypto.subtle`) con la passphrase di recovery tenuta **solo in memoria**.

## Avvio locale

Prerequisiti: Node.js 22+ e npm 10+ (in assenza di installazione globale, su Windows con Visual Studio 2026 è già presente Node.js sotto `C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Microsoft\VisualStudio\NodeJs`).

```powershell
cd src/Grail.Dashboard
npm ci
npm start
```

Apri `http://localhost:4200`. Il campo Backend URL è precompilato su `http://localhost:5080`; in modalità `Development` il backend autorizza automaticamente `http://localhost:4200` via CORS (in produzione le origini Cloudflare HTTPS `*.workers.dev`/`*.pages.dev` sono autorizzate di default; `GRAIL_BACKEND_CORS_ALLOWED_ORIGINS` serve solo per domini personalizzati).

## Test e Build di produzione

```powershell
cd src/Grail.Dashboard
npm test -- --watch=false
npm run build:pages
```

Output statico pronto per Cloudflare Pages in `dist/grail-dashboard/browser` (include `_redirects`, `_headers` e `runtime-config.json`).

## Deploy su Cloudflare Pages (0 €)

- **Root directory**: `src/Grail.Dashboard`
- **Build command**: `npm run build:pages`
- **Build output directory**: `dist/grail-dashboard/browser`
- **Environment variables (non segrete)**:
  - `NODE_VERSION` = `22` (anche dichiarato in `.node-version`)
  - `GRAIL_DASHBOARD_BACKEND_URL` = `https://<tuo-backend>.onrender.com`
- **Backend CORS (Render Free)**: dashboard Cloudflare (`*.workers.dev`/`*.pages.dev`, incluse anteprime e accesso da telefono) autorizzata di default, senza wildcard generico e senza cookie; `GRAIL_BACKEND_CORS_ALLOWED_ORIGINS` solo per origini HTTPS esatte di domini personalizzati.

## Librerie UI e design riusate (licenze open source)

- **Tailwind CSS v4** (`tailwindlabs/tailwindcss`, MIT) — utility CSS e varianti tema chiaro/scuro.
- **Spartan UI Brain** (`@spartan-ng/brain`, `spartan-ng/spartan`, MIT) — primitive accessibili Angular (switch, separatori).
- **Lucide Icons** via **ng-icons** (`@ng-icons/lucide`, `lucide-icons/lucide`, ISC; `@ng-icons/core`, `ng-icons/ng-icons`, MIT) — icone SVG coerenti e leggere.
- **tw-animate-css** (`Wombosvideo/tw-animate-css`, MIT) — utility di animazione leggere per Tailwind CSS v4 (compagno ufficiale dell'ecosistema shadcn/spartan).
