using System.Text.Json.Serialization;

namespace Grail.Core.Diagnostics;

/// <summary>
/// Esito di una singola voce della checklist di collaudo pre build finale.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ChecklistItemStatus
{
    Pending = 0,
    Pass = 1,
    Fail = 2
}

/// <summary>
/// Definizione statica e guidata di una voce del collaudo pre build finale.
/// </summary>
public sealed record ChecklistItemDefinition(
    string Id,
    int Order,
    string Category,
    bool IsRemote,
    string Title,
    string HowToTest,
    string ExpectedResult,
    string? TargetRoute = null,
    string? TargetLabel = null);

/// <summary>
/// Stato salvato dall'utente per una voce del collaudo.
/// </summary>
public sealed record ChecklistItemResult(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("status")] ChecklistItemStatus Status = ChecklistItemStatus.Pending,
    [property: JsonPropertyName("notes")] string Notes = "",
    [property: JsonPropertyName("updated_utc")] DateTimeOffset? UpdatedUtc = null);

/// <summary>
/// Uso RAM aggregato per un gruppo di processi correlati (es. node, python, ollama).
/// </summary>
public sealed record RamProcessGroupSnapshot(
    [property: JsonPropertyName("process_name")] string ProcessName,
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("working_set_bytes")] long WorkingSetBytes);

/// <summary>
/// Fotografia puntuale del consumo RAM di Grail e degli strumenti esterni correlati.
/// </summary>
public sealed record RamMeasurementSnapshot(
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("captured_utc")] DateTimeOffset CapturedUtc,
    [property: JsonPropertyName("grail_working_set_bytes")] long GrailWorkingSetBytes,
    [property: JsonPropertyName("grail_private_bytes")] long GrailPrivateBytes,
    [property: JsonPropertyName("related_processes")] IReadOnlyList<RamProcessGroupSnapshot> RelatedProcesses)
{
    [JsonIgnore]
    public long RelatedTotalWorkingSetBytes => RelatedProcesses.Sum(static p => p.WorkingSetBytes);

    [JsonIgnore]
    public int RelatedTotalCount => RelatedProcesses.Sum(static p => p.Count);
}

/// <summary>
/// Stato completo persistito del collaudo pre build finale.
/// </summary>
public sealed record ReleaseChecklistState(
    [property: JsonPropertyName("schema_version")] int SchemaVersion = 1,
    [property: JsonPropertyName("updated_utc")] DateTimeOffset? UpdatedUtc = null,
    [property: JsonPropertyName("items")] Dictionary<string, ChecklistItemResult>? Items = null,
    [property: JsonPropertyName("ram_before")] RamMeasurementSnapshot? RamBefore = null,
    [property: JsonPropertyName("ram_after")] RamMeasurementSnapshot? RamAfter = null)
{
    public static readonly ReleaseChecklistState Empty = new(
        SchemaVersion: 1,
        UpdatedUtc: null,
        Items: new Dictionary<string, ChecklistItemResult>(StringComparer.OrdinalIgnoreCase),
        RamBefore: null,
        RamAfter: null);
}

/// <summary>
/// Contatori sintetici dell'avanzamento del collaudo.
/// </summary>
public sealed record ReleaseChecklistSummary(
    int Total,
    int Passed,
    int Failed,
    int Pending)
{
    public int Completed => Passed + Failed;
    public double CompletionPercent => Total == 0 ? 0.0 : (double)Completed * 100.0 / Total;
}

/// <summary>
/// Catalogo completo delle 20 prove guidate pre build finale (Task 50 + Task 51 build exe Docker e PC pulito).
/// </summary>
public static class ReleaseChecklistCatalog
{
    public static IReadOnlyList<ChecklistItemDefinition> All { get; } =
    [
        new(
            Id: "first_run",
            Order: 1,
            Category: "Avvio",
            IsRemote: false,
            Title: "Primo avvio guidato",
            HowToTest: "Apri il primo avvio guidato dal pulsante qui sotto (oppure avvia Grail su un profilo senza chiavi AI). Scorri tutti e 4 i passi, verifica che ogni passo si possa saltare e prova a riaprirlo da Impostazioni → Dipendenze e avvio. Verifica anche che con una chiave già configurata non si riapra da solo.",
            ExpectedResult: "Tutti e 4 i passi sono chiari, in italiano semplice e saltabili. Nessun blocco né crash.",
            TargetRoute: "onboarding",
            TargetLabel: "Apri primo avvio"),
        new(
            Id: "chat_cascade",
            Order: 2,
            Category: "Chat e AI",
            IsRemote: false,
            Title: "Chat e cascata AI",
            HowToTest: "Scrivi una domanda normale in Grail Chat, poi una richiesta sul PC (es. stato RAM). Cambia provider al volo da Impostazioni → 1. Modelli AI (Auto, Gemini, Groq, OpenRouter o Ollama locale). Controlla il badge del modello sotto ogni risposta e il contatore token stimato.",
            ExpectedResult: "Le risposte arrivano bene formattate, mostrano il modello che ha risposto, la cascata interviene in caso di errore/quota e il contatore token si aggiorna.",
            TargetRoute: "main:chat",
            TargetLabel: "Apri Grail Chat"),
        new(
            Id: "memory",
            Order: 3,
            Category: "Chat e AI",
            IsRemote: false,
            Title: "Memoria",
            HowToTest: "Scrivi in chat \"Ricordati che preferisco risposte brevi\". Controlla che compaia in Impostazioni → 9. Memoria, prova a modificarla o eliminarla e riavvia Grail per verificare che resti salvata. Prova anche a scrivere una finta chiave API per verificare che non venga salvata in chiaro.",
            ExpectedResult: "Il ricordo viene salvato, resta dopo il riavvio, è modificabile/eliminabile e i segreti non finiscono in memoria.",
            TargetRoute: "memory",
            TargetLabel: "Apri Memoria"),
        new(
            Id: "voice_gemini_live",
            Order: 4,
            Category: "Co-pilota",
            IsRemote: false,
            Title: "Voce Gemini Live e microfono",
            HowToTest: "Controlla l'unica icona microfono in Grail Chat, mini-chat e top bar: rossa a riposo. Cliccala per avviare Gemini Live, verifica che diventi verde, parla in cuffie, interrompi Grail parlando sopra e prova un comando come sospendi. Clicca di nuovo per fermare e premi Stop emergenza in una seconda prova.",
            ExpectedResult: "Solo Gemini Live in entrata e uscita, microfono verde acceso e rosso spento, nessun fallback locale, Stop emergenza ferma subito la sessione.",
            TargetRoute: "voice",
            TargetLabel: "Apri Voce"),
        new(
            Id: "eyes_privacy",
            Order: 5,
            Category: "Co-pilota",
            IsRemote: false,
            Title: "Occhi solo su richiesta",
            HowToTest: "Con Grail aperto verifica che gli occhi siano pronti senza badge di scansione continua. Apri un'altra finestra e chiedi in chat o a Gemini Live cosa vedi: solo allora deve leggere. Poi apri un campo password, chiedi di nuovo e verifica che il contenuto sensibile non venga descritto né salvato; torna su una finestra normale e ripeti la domanda.",
            ExpectedResult: "Occhi via agent-desktop solo su richiesta, nessuna scansione continua né tetto CPU, sola lettura albero accessibilità, contenuti sensibili protetti e riverificati a ogni richiesta, nessuna immagine.",
            TargetRoute: "eyes",
            TargetLabel: "Apri Occhi"),
        new(
            Id: "browser_playwright",
            Order: 6,
            Category: "Co-pilota",
            IsRemote: false,
            Title: "Browser co-pilota Playwright",
            HowToTest: "In Impostazioni → 16. Browser co-pilota verifica che Playwright MCP e l'estensione del browser risultino pronti (oppure installali). Chiedi di compilare un semplice modulo di prova: verifica che compili subito i campi sicuri senza conferma, che invia/paga/elimina partano solo se richiesti e che non tocchi password o CAPTCHA.",
            ExpectedResult: "Usa il tuo browser reale tramite Playwright MCP ufficiale, compila subito senza conferma e blocca password/CAPTCHA.",
            TargetRoute: "browser",
            TargetLabel: "Apri Browser co-pilota"),
        new(
            Id: "os_apps_files_media",
            Order: 7,
            Category: "Co-pilota",
            IsRemote: false,
            Title: "App, file e media",
            HowToTest: "Autorizza una cartella di prova in Impostazioni → Cartelle autorizzate. Prova comandi naturali: \"passa alla prossima canzone\", \"alza/abbassa il volume\", \"crea o modifica un file di testo nella cartella di prova\" (verifica scrittura immediata e prova \"annulla l'ultima azione\"), e \"apri/affianca una finestra\".",
            ExpectedResult: "I comandi media, finestre e file funzionano subito senza conferma; le modifiche si possono annullare; Fotocamera si apre e basta.",
            TargetRoute: "files",
            TargetLabel: "Apri Cartelle"),
        new(
            Id: "observer_perception",
            Order: 8,
            Category: "Background",
            IsRemote: false,
            Title: "Osservatore e percezione",
            HowToTest: "Apri Impostazioni → 7. Osservatore PC e premi \"Controlla ora\". Poi in 12. Percezione e avvisi attiva un segnale, imposta un promemoria breve (es. tra 2 minuti) e verifica ore silenziose e budget notifiche.",
            ExpectedResult: "Il controllo termina senza errori e senza chiedere privilegi di amministratore. Il promemoria arriva senza doppioni e senza chiamare l'AI.",
            TargetRoute: "observer",
            TargetLabel: "Apri Osservatore"),
        new(
            Id: "autonomy_away",
            Order: 9,
            Category: "Background",
            IsRemote: false,
            Title: "Autonomia e coda assenza implicita",
            HowToTest: "Scrivi o di' in chat \"Hey Grail, tra un'ora controlla lo stato del PC\" (o \"quando non ci sono controlla lo stato del PC\"). Verifica in Impostazioni → 13. Autonomia sicura che il compito compaia nella coda assenza. Prova anche una richiesta vietata in assenza (es. \"elimina\" o \"invia mail\") e verifica che i permessi a tempo non superino le 24 ore.",
            ExpectedResult: "La coda assenza funziona direttamente da chat/voce. Invii, pagamenti ed eliminazioni restano sempre bloccati.",
            TargetRoute: "autonomy",
            TargetLabel: "Apri Autonomia"),
        new(
            Id: "worker_n8n_zapier",
            Order: 10,
            Category: "Automazioni",
            IsRemote: false,
            Title: "Operaio delegato n8n e Zapier",
            HowToTest: "Apri Impostazioni → 17. Operaio delegato. Controlla stato/avvio di n8n locale (se installato) e un flusso di prova. Poi passa al motore Zapier (verifica l'avviso trasparente sui limiti del piano gratuito) e controlla che n8n locale venga fermato subito.",
            ExpectedResult: "I toggle hanno effetto immediato, gira un solo motore alla volta, i limiti Zapier sono chiari e i blocchi di sicurezza restano invariati.",
            TargetRoute: "worker",
            TargetLabel: "Apri Operaio"),
        new(
            Id: "dashboard_pc2",
            Order: 11,
            Category: "Remoto",
            IsRemote: true,
            Title: "Dashboard PC2 e proiezione",
            HowToTest: "Apri la Dashboard Web da telefono o da un altro browser (anche con rete dati). Inserisci la chiave, attiva la proiezione schermo opt-in dal PC, verifica che si veda lo schermo e che su un campo password compaia lo scudo Pausa privacy. Prova una domanda in Grail Chat, il pulsante STOP EMERGENZA e infine Disconnetti ora.",
            ExpectedResult: "Accesso fluido, schermo cifrato oscurato sui campi password, chat funzionante, STOP EMERGENZA blocca subito il PC (sbloccabile solo sul PC) e Disconnetti ferma la proiezione.",
            TargetRoute: "main:frontend",
            TargetLabel: "Apri Dashboard Web"),
        new(
            Id: "rustdesk",
            Order: 12,
            Category: "Remoto",
            IsRemote: true,
            Title: "RustDesk",
            HowToTest: "In Impostazioni → 18. Controllo remoto attiva RustDesk. Verifica che l'ID compaia sia nell'app che nella Dashboard Web, collegati dall'app RustDesk del telefono (controlla che la password permanente non appaia mai in dashboard). Spegni l'interruttore o premi Stop emergenza.",
            ExpectedResult: "Il controllo desktop dal telefono è fluido con tastiera mobile. La password resta protetta sul PC. Allo spegnimento il processo utente RustDesk si chiude.",
            TargetRoute: "remote",
            TargetLabel: "Apri Controllo remoto"),
        new(
            Id: "tailscale_fallback",
            Order: 13,
            Category: "Remoto",
            IsRemote: true,
            Title: "Tailscale strada diretta e fallback Render",
            HowToTest: "Nella scheda Dashboard usa il blocco Tailscale in fondo: guida MagicDNS e certificati HTTPS, verifica unica con errori separati e copia indirizzo. Verifica proiezione diretta da dashboard; poi spegni Tailscale e verifica che lo schermo dichiari di non partire (niente riserva Render) e che dati/comandi restino disponibili.",
            ExpectedResult: "Su Tailscale il server ascolta solo su rete privata (100.64.0.0/10) con chiave in header. Quando Tailscale cade, il fallback Render funziona senza errori né riavvii.",
            TargetRoute: "remote",
            TargetLabel: "Apri Controllo remoto"),
        // Internal id preserved for saved checklist-state compatibility; visible text is generic Muse.
        new(
            Id: "adolf_remote",
            Order: 14,
            Category: "Remoto",
            IsRemote: true,
            Title: "Comandi Muse da remoto",
            HowToTest: "Chiedi a Muse di eseguire: 1) stato del PC; 2) apri Spotify e riproduci / pausa musica; 3) ibernazione (PC che dorme). Verifica che partano da soli, senza Applica né conferma locale.",
            ExpectedResult: "Tutti i comandi partono subito senza conferma. Esito breve, dettaglio in dashboard e nessuna chiave nei log.",
            TargetRoute: "main:agentlink",
            TargetLabel: "Apri Muse / AgentLink"),
        new(
            Id: "power_suspend_lock",
            Order: 15,
            Category: "Remoto",
            IsRemote: true,
            Title: "Ibernazione e standby",
            HowToTest: "Verifica la terminologia di Lorenzo: prova \"standby\" (blocco schermo / lock) e \"ibernazione\" (PC che dorme / suspend) sia da chat che da remoto tramite Muse, senza conferma locale. Verifica invece che l'\"ibernazione Windows vera\" (hibernate) chieda sempre conferma. Al risveglio controlla la notifica \"PC tornato online\".",
            ExpectedResult: "Standby (lock) e ibernazione (suspend) funzionano subito anche da remoto; hibernate chiede conferma e non parte da remoto; al risveglio arriva lo stato online.",
            TargetRoute: "wol",
            TargetLabel: "Apri Risveglio remoto"),
        new(
            Id: "install_dependencies",
            Order: 16,
            Category: "Dipendenze",
            IsRemote: false,
            Title: "Pulsante Installa dipendenze",
            HowToTest: "Apri Impostazioni → Dipendenze e avvio e premi \"Ricontrolla tutto\". Verifica lo stato onesto di Playwright MCP, Ollama (\"Scarica e aggiungi\"), n8n, RustDesk, Tailscale e Sentry. Prova almeno un pulsante di installazione per uno strumento non ancora presente e verifica che Sentry spento resti inattivo.",
            ExpectedResult: "Ogni strumento mostra uno stato vero (mai finto), i pulsanti avviano l'installazione reale o aprono la pagina ufficiale senza shell libere e Sentry è anonimo e spento di default.",
            TargetRoute: "deps",
            TargetLabel: "Apri Dipendenze"),
        new(
            Id: "clean_shutdown",
            Order: 17,
            Category: "Risorse",
            IsRemote: false,
            Title: "Chiusura senza processi orfani",
            HowToTest: "Con qualche strumento attivo (es. browser co-pilota, n8n o Tailscale diretto), chiudi completamente Grail dal menu dell'icona nella barra di sistema (Esci). Apri Gestione attività di Windows e controlla dopo ~5 secondi.",
            ExpectedResult: "Grail si chiude rapidamente senza bloccarsi. Non restano processi Grail.App né processi figli node/python/rustdesk avviati da Grail.",
            TargetRoute: "deps",
            TargetLabel: "Apri Dipendenze"),
        new(
            Id: "ram_before_after",
            Order: 18,
            Category: "Risorse",
            IsRemote: false,
            Title: "Misure RAM prima e dopo",
            HowToTest: "Con gli strumenti opzionali spenti, premi \"Misura RAM (Prima)\" nel riquadro in alto di questa scheda. Poi attiva e prova gli strumenti (browser, n8n, RustDesk, Tailscale diretto), spegnili tutti, attendi qualche secondo e premi \"Misura RAM (Dopo)\".",
            ExpectedResult: "La RAM dopo lo spegnimento degli strumenti torna vicina al valore iniziale e gli strumenti spenti risultano a 0 processi attivi avviati da Grail.",
            TargetRoute: "ram",
            TargetLabel: "Vai al riquadro RAM"),
        new(
            Id: "docker_exe_build",
            Order: 19,
            Category: "Build finale",
            IsRemote: false,
            Title: "Build exe containerizzata Docker",
            HowToTest: "Dalla cartella del repo lancia .\\scripts\\build-exe.ps1 (container Linux). Se fallisce su WPF/XAML, passa Docker Desktop a Windows containers e lancia .\\scripts\\build-exe.ps1 -Mode Windows. Guida passo passo in docs/BUILD_DOCKER.md.",
            ExpectedResult: "La build finisce senza errori e produce artifacts/Grail.App.exe single-file self-contained con SHA256.txt e Grail-win-x64.zip.",
            TargetRoute: "deps",
            TargetLabel: "Apri Dipendenze"),
        new(
            Id: "clean_pc_exe",
            Order: 20,
            Category: "Build finale",
            IsRemote: false,
            Title: "Prova exe su PC pulito",
            HowToTest: "Copia solo Grail.App.exe su un PC Windows pulito senza .NET SDK e senza dati Grail. Avvialo, completa o salta il primo avvio guidato, fai una domanda in chat e una sul PC, installa uno strumento opzionale dai pulsanti Installa, poi chiudi dalla tray e controlla i processi orfani.",
            ExpectedResult: "L'exe parte senza installare .NET, il primo avvio guidato è chiaro e saltabile, chat e strumenti rispondono, nessun processo orfano alla chiusura.",
            TargetRoute: "onboarding",
            TargetLabel: "Apri primo avvio")
    ];

    public static ChecklistItemDefinition? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return All.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
    }
}
