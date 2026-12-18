# Checklist pubblicazione Grail v1.0.0

Stato: preparazione. Licenza MIT approvata dal maintainer il 2026-12-18 e
copiata in `LICENSE` alla radice. Niente è pubblico finché il maintainer
non conferma esplicitamente visibilità del repo e pubblicazione della release.

## Blocchi da decidere prima di rendere pubblico

- [x] **Licenza del progetto**: MIT approvata, `LICENSE` alla radice con
  copyright del maintainer, 2026.
- [x] **Documenti interni ripuliti**: `TASKS.md`, `DECISIONS.md`,
  `PROGRESS.md`, `REVIEW.md`, `AGENTS.md`, `HANDOFF.md`, `PLAN.md`,
  `QUESTIONS.md`, `GUIDA_ALL_USO.md`, `README.md` e `docs/` senza nome
  personale, nome PC, riferimenti personali all'assistente o URL personali
  Render/Cloudflare: sostituiti con Muse generico, maintainer e
  placeholder. Resta solo l'ID interno invisibile `adolf_remote` nel
  codice checklist e nei test, per retrocompatibilità dello stato salvato.
- [ ] **Cronologia Git passata**: ATTENZIONE, ripulire i file correnti non
  ripulisce la storia. Se questo repo viene reso pubblico, chiunque potrà
  vedere commit, diff e versioni precedenti dei documenti, inclusi i
  riferimenti personali rimossi ora. Alternativa pulita consigliata se
  questo non va bene: creare un repo pubblico nuovo con un solo commit
  iniziale dallo stato ripulito, e tenere questo repo privato come archivio.
- [ ] **Prova PC pulito**: Il maintainer ha scelto di preparare prima il
  rilascio; la prova 20 su PC pulito o VM resta consigliata prima di
  annunciare v1.0.0 come stabile.

## Controllo segreti fatto in preparazione

- Nessun segreto vero trovato nei documenti letti e nelle ricerche codice
  per prefissi comuni di token e chiavi: solo placeholder, regex di
  redazione e chiavi finte nei test.
- Nessun URL personale Render o Cloudflare trovato nel codice cercato:
  gli esempi usano `<tuo-backend>` e simili.
- `.gitignore` esclude `.env`, config locali, database e `artifacts/`.
- Prima di pubblicare, il maintainer rilancia comunque la scansione segreti di
  GitHub e controlla Settings → Secrets: questo controllo non sostituisce
  una scansione completa della cronologia Git.

## Artefatti da allegare alla release GitHub

Dalla cartella del repo, dopo merge e build finale:

```powershell
git pull
.\scripts\build-exe.ps1
Get-FileHash .\artifacts\Grail.App.exe -Algorithm SHA256
```

Allega alla release `v1.0.0`:

- `artifacts\Grail-win-x64.zip` — pacchetto consigliato per gli utenti.
- `artifacts\Grail.App.exe` — exe singolo, facoltativo.
- `artifacts\SHA256.txt` — impronta di verifica.
- Note: incolla `docs/release/v1.0.0-note-it.md` e, sotto, la versione
  inglese `docs/release/v1.0.0-notes-en.md`.

Non allegare mai chiavi API, config locali, database, report cifrati
personali o cartelle `%LOCALAPPDATA%\Grail`.

## Pubblicazione, solo dopo conferma esplicita del maintainer

1. Merge della PR di rilascio. Decidi: repo pubblico con cronologia
   visibile, oppure repo pubblico nuovo pulito con un solo commit iniziale.
2. GitHub → Settings → General → Danger Zone → Change visibility → Public.
3. GitHub → Releases → Draft a new release → tag `v1.0.0` su `master`.
4. Titolo `Grail v1.0.0`, note italiane e inglesi, allegati sopra.
5. Publish release, poi scarica lo zip dalla pagina pubblica e verifica
   che l'exe parta e che `SHA256.txt` coincida.
6. Aggiorna descrizione e topics del repo: `windows`, `wpf`, `dotnet`,
   `ai-assistant`, `open-source`, `agentlink`, `playwright`.
