# Costruire l'exe di Grail con Docker (Task 51)

Obiettivo: un solo file `Grail.App.exe` che gira su un PC Windows pulito, senza
installare .NET. La build avviene in un container, così è riproducibile: stesso
codice, stesso exe, niente "sul mio PC funzionava".

## 1. Installa Docker Desktop (una volta sola)

1. Scarica Docker Desktop da https://www.docker.com/products/docker-desktop/
2. Installalo con le opzioni di default (WSL 2 incluso). Riavvia se lo chiede.
3. Apri Docker Desktop e aspetta che in basso dica **Engine running**.
4. Verifica in PowerShell: `docker --version`

## 2. Costruisci l'exe

Dalla cartella del repo, in PowerShell:

```powershell
git pull
.\scripts\build-exe.ps1
```

La prima volta scarica l'immagine .NET SDK (qualche minuto). Alla fine trovi:

- `artifacts\Grail.App.exe` — l'exe single-file self-contained (win-x64)
- `artifacts\SHA256.txt` — impronta per verificare il file
- `artifacts\Grail-win-x64.zip` — pacchetto pronto da condividere

## 3. Se la build Linux fallisce su WPF/XAML

WPF nasce per Windows: la build in container Linux usa
`EnableWindowsTargeting` e può incagliarsi sulla compilazione XAML. In quel
caso usa il percorso garantito, container Windows:

1. Tasto destro sull'icona Docker Desktop nella tray → **Switch to Windows containers...**
2. Aspetta il riavvio del motore.
3. Lancia: `.\scripts\build-exe.ps1 -Mode Windows`
4. Per tornare indietro: stesso menu → **Switch to Linux containers...**

Senza Docker, con .NET 10 SDK installato: `.\scripts\build-exe.ps1 -Mode Local`

## 4. Prova su PC pulito (obbligatoria prima del rilascio)

Su un PC Windows 10/11 x64 senza .NET SDK e senza i dati di Grail
(oppure una macchina virtuale Windows pulita):

1. Copia solo `Grail.App.exe`, avvialo. Windows SmartScreen può avvisare
   perché l'exe non è firmato: **Ulteriori informazioni → Esegui comunque**.
2. Deve aprirsi il **primo avvio guidato** (4 passi, tutti saltabili).
3. Inserisci una chiave Gemini gratuita oppure salta e usa Ollama locale.
4. Fai una domanda in chat e una sul PC ("quanta RAM sto usando?").
5. Impostazioni → Dipendenze e avvio: premi **Installa** su uno strumento
   opzionale e verifica spunta verde a fine installazione.
6. Chiudi Grail dalla tray (Esci) e controlla in Gestione attività che non
   restino processi orfani.
7. Segna l'esito in app: Impostazioni → **Accedi agli strumenti
   sviluppatore** → checklist, prove 19 e 20.

## Note oneste

- L'exe non è firmato digitalmente: SmartScreen avviserà finché non ci sarà
  un certificato di firma. È normale per un progetto open source giovane.
- Gli strumenti opzionali (openWakeWord, Playwright MCP, Ollama, n8n,
  RustDesk, Tailscale) non sono dentro l'exe: si installano dai pulsanti
  **Installa** in app, restano spenti a 0 RAM finché non li attivi.
- Le chiavi API restano solo sul PC dell'utente, protette per il suo account
  Windows. Mai nel repo, mai nell'exe.
