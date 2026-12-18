# Checklist pubblicazione Grail v1.0.0

Stato: preparazione. Niente è pubblico finché Lorenzo non conferma
esplicitamente licenza, visibilità del repo e pubblicazione della release.

## Blocchi da decidere prima di rendere pubblico

- [ ] **Licenza del progetto**: oggi non esiste `LICENSE` su master, quindi
  il codice non è ancora legalmente open source. In questa PR è proposta
  una bozza MIT in `docs/release/LICENSE-MIT-bozza.txt`: Lorenzo deve
  approvarla o scegliere un'altra licenza, poi copiarla in `LICENSE`
  alla radice prima della pubblicazione.
- [ ] **Documenti interni**: `TASKS.md`, `DECISIONS.md`, `PROGRESS.md`,
  `REVIEW.md`, `AGENTS.md`, `HANDOFF.md`, `PLAN.md` e `QUESTIONS.md`
  raccontano il lavoro con riferimenti personali frequenti. Decidere se
  pubblicarli così, ripulirli o spostarli fuori dal repo pubblico.
  La cronologia Git resta comunque visibile rendendo pubblico questo repo.
- [ ] **Riferimenti personali residui**: nome del PC in `TASKS.md` e
  `DECISIONS.md`, esempio `pc-lorenzo` in `GUIDA_ALL_USO.md`, ID interno
  invisibile `adolf_remote` nel codice checklist e nei test. Nessuno è un
  segreto, ma vanno accettati o rimossi consapevolmente.
- [ ] **Prova PC pulito**: Lorenzo ha scelto di preparare prima il
  rilascio; la prova 20 su PC pulito o VM resta consigliata prima di
  annunciare v1.0.0 come stabile.

## Controllo segreti fatto in preparazione

- Nessun segreto vero trovato nei documenti letti e nelle ricerche codice
  per prefissi comuni di token e chiavi: solo placeholder, regex di
  redazione e chiavi finte nei test.
- Nessun URL personale Render o Cloudflare trovato nel codice cercato:
  gli esempi usano `<tuo-backend>` e simili.
- `.gitignore` esclude `.env`, config locali, database e `artifacts/`.
- Prima di pubblicare, Lorenzo rilancia comunque la scansione segreti di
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

## Pubblicazione, solo dopo conferma esplicita di Lorenzo

1. Merge della PR di rilascio e copia della licenza approvata in `LICENSE`.
2. GitHub → Settings → General → Danger Zone → Change visibility → Public.
3. GitHub → Releases → Draft a new release → tag `v1.0.0` su `master`.
4. Titolo `Grail v1.0.0`, note italiane e inglesi, allegati sopra.
5. Publish release, poi scarica lo zip dalla pagina pubblica e verifica
   che l'exe parta e che `SHA256.txt` coincida.
6. Aggiorna descrizione e topics del repo: `windows`, `wpf`, `dotnet`,
   `ai-assistant`, `open-source`, `agentlink`, `playwright`.
