using System.Text.Json;

namespace Grail.Core.Voice;

/// <summary>
/// Strumenti sicuri dichiarati a Gemini Live in dashboard.
///
/// Radice del bug "dalla dashboard non posso fare nulla": il token effimero
/// contiene gia' una bidiGenerateContentSetup parziale (modello, AUDIO,
/// trascrizioni) senza fieldMask. In quel caso Google usa interamente la
/// setup del token e ignora systemInstruction/tools inviati dal browser:
/// la sessione parte, ma il modello non vede nessuno strumento e risponde
/// di non avere permessi. Per questo istruzioni e strumenti devono stare
/// nella setup vincolata dal backend, non solo nel client dashboard.
///
/// Il catalogo rispecchia gli strumenti tipizzati sicuri dell'app desktop
/// (stessi nomi/argomenti del ToolRegistry sul PC): l'esecuzione resta sul
/// PC tramite RemoteCommandExecutor + PolicyEngine, con allowlist, blocchi
/// sensibili, cartelle in sola lettura e kill switch invariati. Restano
/// fuori strumenti distruttivi/admin (kill processo, eliminazioni definitive,
/// helper elevato, download browser, azioni Antigravity) e l'ibernazione
/// Windows vera, mai eseguibile da remoto.
/// </summary>
public static class GeminiLiveDashboardToolCatalog
{
    public const string SystemInstruction =
        "Sei Grail, assistente personale sul PC dell'utente, raggiunto dalla dashboard " +
        "su telefono con cuffiette. Rispondi in italiano, breve e naturale. Hai gli stessi " +
        "strumenti sicuri della voce nell'app Grail: usali quando l'utente chiede un'azione " +
        "sul PC, inclusi aprire o chiudere la Fotocamera con os_open_app/os_close_camera, " +
        "leggere la finestra attiva con get_screen_context e usare il browser vero con " +
        "Playwright tramite browser_read_page, browser_navigate, browser_click, " +
        "browser_fill_fields, browser_tabs e browser_navigate_back. Non dire di non avere " +
        "permessi prima di aver provato lo strumento adatto: decide la policy del PC. " +
        "Dichiara l'esito reale restituito dallo strumento, non inventarlo. Se uno strumento " +
        "viene rifiutato dalla policy del PC, dillo chiaramente col motivo restituito.";

    private static readonly JsonElement DeclarationsElement = ParseDeclarations();

    /// <summary>Dichiarazioni funzione nel formato Gemini Live (array JSON).</summary>
    public static JsonElement Declarations => DeclarationsElement.Clone();

    public static IReadOnlyList<string> ToolNames { get; } =
        DeclarationsElement.EnumerateArray()
            .Select(tool => tool.GetProperty("name").GetString()!)
            .ToArray();

    private static JsonElement ParseDeclarations()
    {
        using JsonDocument doc = JsonDocument.Parse(DeclarationsJson);
        return doc.RootElement.Clone();
    }

    // Stessi nomi/argomenti degli strumenti tipizzati sul PC. La dashboard
    // TypeScript rispecchia questo elenco per la setup lato browser; la
    // fonte vincolante resta questa, bloccata nel token dal backend.
    public const string DeclarationsJson = """
    [
      {"name":"get_system_status","description":"Legge lo stato attuale del PC: sistema, uptime, CPU, RAM e spazio su disco.","parameters":{"type":"object","properties":{}}},
      {"name":"list_processes","description":"Elenca i processi Windows attivi ordinati per memoria.","parameters":{"type":"object","properties":{"limit":{"type":"integer","description":"Numero massimo di processi (1-50, default 20)."},"name_filter":{"type":"string","description":"Filtro opzionale sul nome del processo."}}}},
      {"name":"list_services","description":"Elenca i servizi Windows in sola lettura con filtro opzionale su stato e nome.","parameters":{"type":"object","properties":{"status":{"type":"string","enum":["all","running","stopped"]},"name_filter":{"type":"string"},"limit":{"type":"integer","description":"Numero massimo di servizi (1-50, default 25)."}}}},
      {"name":"read_event_log","description":"Legge gli eventi recenti del Registro Eventi di Windows (Application o System) in sola lettura.","parameters":{"type":"object","properties":{"log_name":{"type":"string","enum":["Application","System"]},"level":{"type":"string","enum":["all","error","warning"]},"limit":{"type":"integer","description":"Numero massimo di eventi (1-30, default 15)."}}}},
      {"name":"list_installed_apps","description":"Elenca le applicazioni installate su Windows in sola lettura con filtro opzionale sul nome.","parameters":{"type":"object","properties":{"name_filter":{"type":"string"},"limit":{"type":"integer","description":"Numero massimo di app (1-100, default 30)."}}}},
      {"name":"list_startup_items","description":"Elenca i programmi configurati all'avvio di Windows in sola lettura.","parameters":{"type":"object","properties":{"name_filter":{"type":"string"},"limit":{"type":"integer","description":"Numero massimo di voci (1-100, default 30)."}}}},
      {"name":"pc_health_check","description":"Controlla la salute del PC: risorse, dischi, sicurezza, processi, avvio, energia.","parameters":{"type":"object","properties":{}}},
      {"name":"analyze_disk_usage","description":"Analizza cosa occupa spazio per cartella dentro una cartella autorizzata.","parameters":{"type":"object","properties":{"path":{"type":"string"},"max_depth":{"type":"integer"},"top_count":{"type":"integer"}}}},
      {"name":"get_screen_context","description":"Legge in sola lettura il contesto della finestra attiva sul PC (app, titolo redatto, controlli; testo visibile solo se include_visible_text=true). Nessuna immagine; si ferma su password, carte o codici sensibili.","parameters":{"type":"object","properties":{"include_visible_text":{"type":"boolean","description":"Se true legge anche il testo esposto dall'albero di accessibilita (default false)."}}}},
      {"name":"os_media_status","description":"Legge cosa sta suonando su Windows, volume e stato muto.","parameters":{"type":"object","properties":{}}},
      {"name":"os_media_control","description":"Controlla riproduzione e volume di Windows: prossima/precedente, play/pausa, volume, muto.","parameters":{"type":"object","properties":{"action":{"type":"string","enum":["next","previous","play_pause","play","pause","volume_up","volume_down","set_volume","mute","unmute","toggle_mute"]},"volume_percent":{"type":"integer","description":"Volume 0..100, solo per set_volume."},"step_percent":{"type":"integer","description":"Passo volume 1..50, default 10."}},"required":["action"]}},
      {"name":"suspend_pc","description":"Alimentazione PC: 'suspend' mette il PC in standby (dorme), 'lock' blocca lo schermo. Usa 'suspend' quando l'utente dice ibernazione/sospendi/dormi, 'lock' per standby/blocca schermo. Nessuna ibernazione Windows vera da remoto.","parameters":{"type":"object","properties":{"action":{"type":"string","enum":["suspend","lock"]}},"required":["action"]}},
      {"name":"os_open_app","description":"Apre un'applicazione Windows dalla allowlist sicura (es. spotify, chrome, fotocamera, notepad, blocco note, vscode). Per la Fotocamera usa app_name fotocamera.","parameters":{"type":"object","properties":{"app_name":{"type":"string","description":"Nome o alias dell'app, es. fotocamera."}},"required":["app_name"]}},
      {"name":"os_close_camera","description":"Chiude in modo pulito solo l'app Fotocamera di Windows se attiva. Nessuna foto scattata, salvata o inviata; nessun altro processo viene chiuso.","parameters":{"type":"object","properties":{}}},
      {"name":"os_list_windows","description":"Elenca le finestre aperte su Windows.","parameters":{"type":"object","properties":{"query":{"type":"string","description":"Filtro opzionale per nome app o titolo."},"max_windows":{"type":"integer","description":"Numero massimo finestre (default 25)."}}}},
      {"name":"os_window_action","description":"Gestisce una finestra Windows: primo piano, massimizza, minimizza, ripristina, affianca o chiudi. Processi di sistema e finestra Grail restano protetti.","parameters":{"type":"object","properties":{"action":{"type":"string","enum":["focus","maximize","minimize","restore","snap_left","snap_right","snap_side_by_side","close"]},"window_handle":{"type":"integer"},"target":{"type":"string","description":"Nome app o parte del titolo."},"secondary_window_handle":{"type":"integer"},"secondary_target":{"type":"string"}},"required":["action"]}},
      {"name":"os_open_file","description":"Apre un file documento sicuro dentro le cartelle autorizzate con la sua app predefinita. Blocca eseguibili, script e file sensibili.","parameters":{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}},
      {"name":"os_search_and_open_file","description":"Cerca un file per nome nelle cartelle autorizzate e apre il risultato sicuro trovato.","parameters":{"type":"object","properties":{"query":{"type":"string"},"folder":{"type":"string"},"open_first":{"type":"boolean"}},"required":["query"]}},
      {"name":"os_file_write_text","description":"Crea, aggiorna o aggiunge testo a un documento dentro una cartella autorizzata, rispettando sola lettura e backup di annullamento.","parameters":{"type":"object","properties":{"path":{"type":"string"},"mode":{"type":"string","enum":["append","write","create"]},"text":{"type":"string"},"open_after":{"type":"boolean"},"folder_hint":{"type":"string"}},"required":["path","text"]}},
      {"name":"list_directory","description":"Elenca cartelle e file (solo metadati) dentro una cartella autorizzata in sola lettura.","parameters":{"type":"object","properties":{"path":{"type":"string"},"max_entries":{"type":"integer"}}}},
      {"name":"search_files","description":"Cerca file o cartelle per nome esclusivamente dentro le cartelle autorizzate in sola lettura.","parameters":{"type":"object","properties":{"query":{"type":"string"},"path":{"type":"string"},"max_entries":{"type":"integer"},"max_depth":{"type":"integer"}},"required":["query"]}},
      {"name":"get_file_info","description":"Restituisce solo le informazioni di un file o cartella autorizzata, senza leggerne il contenuto.","parameters":{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}},
      {"name":"open_in_explorer","description":"Apre una cartella autorizzata oppure seleziona un file autorizzato in Esplora file.","parameters":{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}},
      {"name":"read_file","description":"Legge il contenuto testuale di un file dentro una cartella autorizzata, con oscuramento automatico dei segreti.","parameters":{"type":"object","properties":{"path":{"type":"string"},"max_chars":{"type":"integer"},"offset_chars":{"type":"integer"}},"required":["path"]}},
      {"name":"browser_read_page","description":"Legge la struttura accessibile della pagina aperta nel browser vero tramite Playwright MCP ufficiale. Leggi la pagina prima di ogni azione, usa solo i ref di questa lettura, una azione alla volta e rileggi per verificare.","parameters":{"type":"object","properties":{}}},
      {"name":"browser_fill_fields","description":"Compila direttamente i campi sicuri della pagina aperta nel browser vero tramite Playwright MCP ufficiale, campo per campo con snapshot fresco. Blocca password, carte incluso il solo tipo, codici, documenti e CAPTCHA; non invia il modulo.","parameters":{"type":"object","properties":{"values":{"type":"object","description":"Coppie etichetta campo -> valore non sensibile indicate dall'utente.","additionalProperties":{"type":"string"}}}}},
      {"name":"browser_navigate","description":"Apre un indirizzo http/https nella scheda concessa del browser vero tramite Playwright MCP ufficiale. Per ricerche note usa l'URL di ricerca diretto, es. YouTube https://www.youtube.com/results?search_query=... o Google https://www.google.com/search?q=...","parameters":{"type":"object","properties":{"url":{"type":"string","description":"Indirizzo completo http:// o https:// da aprire."}},"required":["url"]}},
      {"name":"browser_click","description":"Clicca un pulsante o link nel browser vero tramite Playwright MCP ufficiale, solo con ref fresco dell'ultima lettura pagina. Blocca CAPTCHA e campi sensibili; dopo il click rileggi la pagina.","parameters":{"type":"object","properties":{"ref":{"type":"string","description":"Riferimento elemento dallo snapshot accessibile (es. e12)."},"element":{"type":"string","description":"Etichetta leggibile del pulsante o link."}},"required":["ref","element"]}},
      {"name":"browser_navigate_back","description":"Torna alla pagina precedente nella scheda concessa del browser tramite Playwright MCP ufficiale.","parameters":{"type":"object","properties":{}}},
      {"name":"browser_tabs","description":"Elenca le schede concesse (list), apre una nuova scheda concessa (new) o cambia scheda (select) via Playwright MCP ufficiale.","parameters":{"type":"object","properties":{"action":{"type":"string","enum":["list","new","select"]},"index":{"type":"integer"},"url":{"type":"string"}},"required":["action"]}},
      {"name":"email_list_recent","description":"Legge in sola lettura le ultime email configurate in Grail.","parameters":{"type":"object","properties":{"limit":{"type":"integer","description":"Numero massimo email (1-50)."}}}},
      {"name":"calendar_list_upcoming","description":"Legge in sola lettura i prossimi eventi del calendario configurato in Grail.","parameters":{"type":"object","properties":{"days":{"type":"integer","description":"Giorni da guardare (1-31, default 7)."}}}},
      {"name":"daily_briefing_data","description":"Prepara le sezioni email e calendario del briefing.","parameters":{"type":"object","properties":{}}},
      {"name":"web_search","description":"Esegue una ricerca web leggera e restituisce titoli, fonti ed estratti.","parameters":{"type":"object","properties":{"query":{"type":"string","description":"Testo da cercare (max 200 caratteri)."},"max_results":{"type":"integer","description":"Numero massimo risultati (1-10)."}},"required":["query"]}},
      {"name":"web_fetch","description":"Scarica e legge il testo di una pagina web pubblica http/https, con limiti e senza reti private.","parameters":{"type":"object","properties":{"url":{"type":"string"},"max_chars":{"type":"integer"},"timeout_seconds":{"type":"integer"}},"required":["url"]}},
      {"name":"open_url","description":"Apre un indirizzo web pubblico http/https nel browser del PC.","parameters":{"type":"object","properties":{"url":{"type":"string","description":"Indirizzo web pubblico da aprire."}},"required":["url"]}}
    ]
    """;
}
