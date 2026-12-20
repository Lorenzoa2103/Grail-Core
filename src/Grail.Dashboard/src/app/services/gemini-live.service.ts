import { Injectable, inject, signal } from '@angular/core';
import { BackendApiService } from './backend-api.service';

/**
 * Task 65 — Gemini Live in dashboard (telefono/cuffiette, ovunque).
 *
 * Strada scelta, motivata: WebSocket nativo verso Gemini Live con token
 * effimero coniato dal backend, invece dell'SDK @google/genai. Motivi:
 * (1) nessuna nuova dipendenza da aggiungere a package.json/package-lock;
 * (2) stessi frame JSON già usati e testati nell'app desktop
 * (Grail.Core/Voice/GeminiLiveProtocol.cs: setup, realtimeInput audio,
 * toolCall/toolResponse, trascrizioni); (3) il token effimero ufficiale si
 * passa come access_token nella connessione Live (documentazione Google
 * "Ephemeral tokens in Live API"): è un token usa-e-getta da 1 minuto per
 * iniziare, mai la chiave Gemini vera, che resta solo sul backend e non
 * compare in browser, URL della dashboard, log o cronologia.
 *
 * Audio: microfono browser (permesso chiesto una volta, poi il browser lo
 * ricorda) -> PCM 16 kHz in streaming; risposte PCM 24 kHz riprodotte in
 * cuffia. Nessuna registrazione salvata da Grail: trascrizioni solo a
 * schermo, in memoria. Stop immediato col microfono rosso.
 *
 * Strumenti: le function call di Gemini vanno sullo stesso canale comandi
 * dashboard -> PC (BackendApiService.sendPc2Command) e stessa policy del
 * PC: nessuna seconda policy, nessuna duplicazione Render/Tailscale.
 * L'esito reale torna a Gemini come toolResponse.
 */

export type GeminiLiveStatus = 'off' | 'connecting' | 'live' | 'error';

/**
 * Task 72 — stati distinti del consenso microfono in dashboard.
 * 'prompt': mai deciso, al clic deve comparire il popup Chrome.
 * 'requesting': popup in attesa della scelta dell'utente.
 * 'granted': consenso già dato (anche "Consenti" nelle impostazioni sito):
 *   la voce parte senza richiedere nulla e senza falso stato negato.
 * 'denied': l'utente ha rifiutato nel popup appena mostrato.
 * 'blocked': negato/bloccato da impostazioni sito o dal browser, il popup
 *   non può ricomparire da solo: serve lo sblocco guidato.
 * 'unavailable': microfono assente, occupato o non avviabile.
 * 'insecure': contesto non sicuro (niente HTTPS): il browser non espone
 *   proprio il microfono, nessun popup possibile.
 */
export type MicPermissionState =
  | 'unknown'
  | 'prompt'
  | 'requesting'
  | 'granted'
  | 'denied'
  | 'blocked'
  | 'unavailable'
  | 'insecure';

export interface MicPermissionOutcome {
  state: MicPermissionState;
  message: string;
}

/** Passo di sblocco in parole normali, telefono e PC (Task 72). */
export const MIC_UNLOCK_GUIDE =
  'Per sbloccarlo: in Chrome tocca/clicca l\u2019icona a sinistra dell\u2019indirizzo ' +
  '(lucchetto o impostazioni sito) \u2192 Autorizzazioni/Impostazioni sito \u2192 Microfono \u2192 Consenti, ' +
  'poi ricarica la dashboard e premi di nuovo il microfono. Su telefono lo stesso percorso ' +
  'sta nel menu \u22ee \u2192 Impostazioni \u2192 Impostazioni sito \u2192 Microfono.';

/**
 * Classifica l'errore vero di getUserMedia incrociandolo con lo stato del
 * permesso letto prima della richiesta (Permissions API). In particolare:
 * permesso già "granted" (Chrome PC con "Consenti" nelle impostazioni sito)
 * ma richiesta rifiutata = blocco del browser/sistema, NON un permesso da
 * ridare: il messaggio dichiara l'errore vero invece del falso "consenti".
 */
export function classifyMicError(
  errorName: string,
  permissionBefore: MicPermissionState,
): MicPermissionOutcome {
  switch (errorName) {
    case 'NotAllowedError':
      if (permissionBefore === 'granted') {
        return {
          state: 'blocked',
          message:
            'Il permesso microfono per questa dashboard risulta già concesso ("Consenti"), ' +
            'ma il browser ha comunque rifiutato l\u2019accesso (NotAllowedError): non è un consenso da ridare. ' +
            'Controlla che il microfono non sia bloccato dalle impostazioni di sistema/privacy del ' +
            'dispositivo o in uso esclusivo da un\u2019altra app, ricarica la dashboard e riprova. ' +
            'La chat testuale resta disponibile.',
        };
      }
      if (permissionBefore === 'denied' || permissionBefore === 'blocked') {
        return {
          state: 'blocked',
          message:
            'Permesso microfono bloccato nelle impostazioni del sito: il popup di consenso non ' +
            `può ricomparire da solo. ${MIC_UNLOCK_GUIDE} La chat testuale resta disponibile.`,
        };
      }
      if (permissionBefore === 'prompt' || permissionBefore === 'requesting') {
        return {
          state: 'denied',
          message:
            'Consenso microfono negato nel popup Chrome: la voce non parte e il microfono resta spento. ' +
            `Se vuoi riprovare, ${MIC_UNLOCK_GUIDE.charAt(0).toLowerCase()}${MIC_UNLOCK_GUIDE.slice(1)} ` +
            'La chat testuale resta disponibile.',
        };
      }
      return {
        state: 'blocked',
        message:
          'Il browser ha negato il microfono senza mostrare il popup di consenso (NotAllowedError): ' +
          `il permesso è bloccato per questo sito. ${MIC_UNLOCK_GUIDE} La chat testuale resta disponibile.`,
      };
    case 'SecurityError':
      return {
        state: 'insecure',
        message:
          'Microfono non consentito in questo contesto (SecurityError): la dashboard va aperta ' +
          'in HTTPS (o su localhost) perché Chrome mostri il popup di consenso. ' +
          'La chat testuale resta disponibile.',
      };
    case 'NotFoundError':
    case 'OverconstrainedError':
      return {
        state: 'unavailable',
        message:
          'Nessun microfono disponibile su questo dispositivo (o cuffiette non rilevate): ' +
          'collega un microfono e riprova. La chat testuale resta disponibile.',
      };
    case 'NotReadableError':
    case 'AbortError':
      return {
        state: 'unavailable',
        message:
          `Microfono presente ma non avviabile (${errorName}): potrebbe essere in uso da ` +
          'un\u2019altra app o bloccato dal sistema. Chiudi l\u2019altra app, ricarica la dashboard ' +
          'e riprova. La chat testuale resta disponibile.',
      };
    default:
      return {
        state: 'unavailable',
        message:
          `Avvio microfono non riuscito (${errorName || 'errore sconosciuto'}). ` +
          'La chat testuale resta disponibile; riprova col microfono.',
      };
  }
}

export interface GeminiLiveTranscriptLine {
  id: number;
  role: 'user' | 'assistant' | 'system';
  text: string;
}

// Con token effimero (access_token) Google richiede l'endpoint Constrained:
// quello normale chiude subito la sessione (WS 1008).
export const LIVE_WS_ENDPOINT =
  'wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContentConstrained';
const INPUT_SAMPLE_RATE = 16000;
const OUTPUT_SAMPLE_RATE = 24000;

/**
 * Strumenti sicuri dichiarati a Gemini: stessi nomi/argomenti degli
 * strumenti tipizzati sul PC e stesso elenco bloccato dal backend nel
 * token effimero (Grail.Core/Voice/GeminiLiveDashboardToolCatalog.cs).
 * La setup vincolante e' quella del token: senza strumenti li' dentro,
 * Google ignora questa setup client e la voce resta senza permessi.
 * Il PC valida comunque nome, argomenti e policy a ogni comando.
 */
export const GEMINI_LIVE_TOOL_DECLARATIONS = [
    {
      "name": "get_system_status",
      "description": "Legge lo stato attuale del PC: sistema, uptime, CPU, RAM e spazio su disco.",
      "parameters": {
        "type": "object",
        "properties": {}
      }
    },
    {
      "name": "list_processes",
      "description": "Elenca i processi Windows attivi ordinati per memoria.",
      "parameters": {
        "type": "object",
        "properties": {
          "limit": {
            "type": "integer",
            "description": "Numero massimo di processi (1-50, default 20)."
          },
          "name_filter": {
            "type": "string",
            "description": "Filtro opzionale sul nome del processo."
          }
        }
      }
    },
    {
      "name": "list_services",
      "description": "Elenca i servizi Windows in sola lettura con filtro opzionale su stato e nome.",
      "parameters": {
        "type": "object",
        "properties": {
          "status": {
            "type": "string",
            "enum": [
              "all",
              "running",
              "stopped"
            ]
          },
          "name_filter": {
            "type": "string"
          },
          "limit": {
            "type": "integer",
            "description": "Numero massimo di servizi (1-50, default 25)."
          }
        }
      }
    },
    {
      "name": "read_event_log",
      "description": "Legge gli eventi recenti del Registro Eventi di Windows (Application o System) in sola lettura.",
      "parameters": {
        "type": "object",
        "properties": {
          "log_name": {
            "type": "string",
            "enum": [
              "Application",
              "System"
            ]
          },
          "level": {
            "type": "string",
            "enum": [
              "all",
              "error",
              "warning"
            ]
          },
          "limit": {
            "type": "integer",
            "description": "Numero massimo di eventi (1-30, default 15)."
          }
        }
      }
    },
    {
      "name": "list_installed_apps",
      "description": "Elenca le applicazioni installate su Windows in sola lettura con filtro opzionale sul nome.",
      "parameters": {
        "type": "object",
        "properties": {
          "name_filter": {
            "type": "string"
          },
          "limit": {
            "type": "integer",
            "description": "Numero massimo di app (1-100, default 30)."
          }
        }
      }
    },
    {
      "name": "list_startup_items",
      "description": "Elenca i programmi configurati all'avvio di Windows in sola lettura.",
      "parameters": {
        "type": "object",
        "properties": {
          "name_filter": {
            "type": "string"
          },
          "limit": {
            "type": "integer",
            "description": "Numero massimo di voci (1-100, default 30)."
          }
        }
      }
    },
    {
      "name": "pc_health_check",
      "description": "Controlla la salute del PC: risorse, dischi, sicurezza, processi, avvio, energia.",
      "parameters": {
        "type": "object",
        "properties": {}
      }
    },
    {
      "name": "analyze_disk_usage",
      "description": "Analizza cosa occupa spazio per cartella dentro una cartella autorizzata.",
      "parameters": {
        "type": "object",
        "properties": {
          "path": {
            "type": "string"
          },
          "max_depth": {
            "type": "integer"
          },
          "top_count": {
            "type": "integer"
          }
        }
      }
    },
    {
      "name": "get_screen_context",
      "description": "Legge in sola lettura il contesto della finestra attiva sul PC (app, titolo redatto, controlli; testo visibile solo se include_visible_text=true). Nessuna immagine; si ferma su password, carte o codici sensibili.",
      "parameters": {
        "type": "object",
        "properties": {
          "include_visible_text": {
            "type": "boolean",
            "description": "Se true legge anche il testo esposto dall'albero di accessibilita (default false)."
          }
        }
      }
    },
    {
      "name": "os_media_status",
      "description": "Legge cosa sta suonando su Windows, volume e stato muto.",
      "parameters": {
        "type": "object",
        "properties": {}
      }
    },
    {
      "name": "os_media_control",
      "description": "Controlla riproduzione e volume di Windows: prossima/precedente, play/pausa, volume, muto.",
      "parameters": {
        "type": "object",
        "properties": {
          "action": {
            "type": "string",
            "enum": [
              "next",
              "previous",
              "play_pause",
              "play",
              "pause",
              "volume_up",
              "volume_down",
              "set_volume",
              "mute",
              "unmute",
              "toggle_mute"
            ]
          },
          "volume_percent": {
            "type": "integer",
            "description": "Volume 0..100, solo per set_volume."
          },
          "step_percent": {
            "type": "integer",
            "description": "Passo volume 1..50, default 10."
          }
        },
        "required": [
          "action"
        ]
      }
    },
    {
      "name": "suspend_pc",
      "description": "Alimentazione PC: 'suspend' mette il PC in standby (dorme), 'lock' blocca lo schermo. Usa 'suspend' quando l'utente dice ibernazione/sospendi/dormi, 'lock' per standby/blocca schermo. Nessuna ibernazione Windows vera da remoto.",
      "parameters": {
        "type": "object",
        "properties": {
          "action": {
            "type": "string",
            "enum": [
              "suspend",
              "lock"
            ]
          }
        },
        "required": [
          "action"
        ]
      }
    },
    {
      "name": "os_open_app",
      "description": "Apre un'applicazione Windows dalla allowlist sicura (es. spotify, chrome, fotocamera, notepad, blocco note, vscode). Per la Fotocamera usa app_name fotocamera.",
      "parameters": {
        "type": "object",
        "properties": {
          "app_name": {
            "type": "string",
            "description": "Nome o alias dell'app, es. fotocamera."
          }
        },
        "required": [
          "app_name"
        ]
      }
    },
    {
      "name": "os_close_camera",
      "description": "Chiude in modo pulito solo l'app Fotocamera di Windows se attiva. Nessuna foto scattata, salvata o inviata; nessun altro processo viene chiuso.",
      "parameters": {
        "type": "object",
        "properties": {}
      }
    },
    {
      "name": "os_list_windows",
      "description": "Elenca le finestre aperte su Windows.",
      "parameters": {
        "type": "object",
        "properties": {
          "query": {
            "type": "string",
            "description": "Filtro opzionale per nome app o titolo."
          },
          "max_windows": {
            "type": "integer",
            "description": "Numero massimo finestre (default 25)."
          }
        }
      }
    },
    {
      "name": "os_window_action",
      "description": "Gestisce una finestra Windows: primo piano, massimizza, minimizza, ripristina, affianca o chiudi. Processi di sistema e finestra Grail restano protetti.",
      "parameters": {
        "type": "object",
        "properties": {
          "action": {
            "type": "string",
            "enum": [
              "focus",
              "maximize",
              "minimize",
              "restore",
              "snap_left",
              "snap_right",
              "snap_side_by_side",
              "close"
            ]
          },
          "window_handle": {
            "type": "integer"
          },
          "target": {
            "type": "string",
            "description": "Nome app o parte del titolo."
          },
          "secondary_window_handle": {
            "type": "integer"
          },
          "secondary_target": {
            "type": "string"
          }
        },
        "required": [
          "action"
        ]
      }
    },
    {
      "name": "os_open_file",
      "description": "Apre un file documento sicuro dentro le cartelle autorizzate con la sua app predefinita. Blocca eseguibili, script e file sensibili.",
      "parameters": {
        "type": "object",
        "properties": {
          "path": {
            "type": "string"
          }
        },
        "required": [
          "path"
        ]
      }
    },
    {
      "name": "os_search_and_open_file",
      "description": "Cerca un file per nome nelle cartelle autorizzate e apre il risultato sicuro trovato.",
      "parameters": {
        "type": "object",
        "properties": {
          "query": {
            "type": "string"
          },
          "folder": {
            "type": "string"
          },
          "open_first": {
            "type": "boolean"
          }
        },
        "required": [
          "query"
        ]
      }
    },
    {
      "name": "os_file_write_text",
      "description": "Crea, aggiorna o aggiunge testo a un documento dentro una cartella autorizzata, rispettando sola lettura e backup di annullamento.",
      "parameters": {
        "type": "object",
        "properties": {
          "path": {
            "type": "string"
          },
          "mode": {
            "type": "string",
            "enum": [
              "append",
              "write",
              "create"
            ]
          },
          "text": {
            "type": "string"
          },
          "open_after": {
            "type": "boolean"
          },
          "folder_hint": {
            "type": "string"
          }
        },
        "required": [
          "path",
          "text"
        ]
      }
    },
    {
      "name": "list_directory",
      "description": "Elenca cartelle e file (solo metadati) dentro una cartella autorizzata in sola lettura.",
      "parameters": {
        "type": "object",
        "properties": {
          "path": {
            "type": "string"
          },
          "max_entries": {
            "type": "integer"
          }
        }
      }
    },
    {
      "name": "search_files",
      "description": "Cerca file o cartelle per nome esclusivamente dentro le cartelle autorizzate in sola lettura.",
      "parameters": {
        "type": "object",
        "properties": {
          "query": {
            "type": "string"
          },
          "path": {
            "type": "string"
          },
          "max_entries": {
            "type": "integer"
          },
          "max_depth": {
            "type": "integer"
          }
        },
        "required": [
          "query"
        ]
      }
    },
    {
      "name": "get_file_info",
      "description": "Restituisce solo le informazioni di un file o cartella autorizzata, senza leggerne il contenuto.",
      "parameters": {
        "type": "object",
        "properties": {
          "path": {
            "type": "string"
          }
        },
        "required": [
          "path"
        ]
      }
    },
    {
      "name": "open_in_explorer",
      "description": "Apre una cartella autorizzata oppure seleziona un file autorizzato in Esplora file.",
      "parameters": {
        "type": "object",
        "properties": {
          "path": {
            "type": "string"
          }
        },
        "required": [
          "path"
        ]
      }
    },
    {
      "name": "read_file",
      "description": "Legge il contenuto testuale di un file dentro una cartella autorizzata, con oscuramento automatico dei segreti.",
      "parameters": {
        "type": "object",
        "properties": {
          "path": {
            "type": "string"
          },
          "max_chars": {
            "type": "integer"
          },
          "offset_chars": {
            "type": "integer"
          }
        },
        "required": [
          "path"
        ]
      }
    },
    {
      "name": "browser_read_page",
      "description": "Legge la struttura accessibile della pagina aperta nel browser vero tramite Playwright MCP ufficiale. Leggi la pagina prima di ogni azione, usa solo i ref di questa lettura, una azione alla volta e rileggi per verificare.",
      "parameters": {
        "type": "object",
        "properties": {}
      }
    },
    {
      "name": "browser_fill_fields",
      "description": "Compila direttamente i campi sicuri della pagina aperta nel browser vero tramite Playwright MCP ufficiale, campo per campo con snapshot fresco. Blocca password, carte incluso il solo tipo, codici, documenti e CAPTCHA; non invia il modulo.",
      "parameters": {
        "type": "object",
        "properties": {
          "values": {
            "type": "object",
            "description": "Coppie etichetta campo -> valore non sensibile indicate dall'utente.",
            "additionalProperties": {
              "type": "string"
            }
          }
        }
      }
    },
    {
      "name": "browser_navigate",
      "description": "Apre un indirizzo http/https nella scheda concessa del browser vero tramite Playwright MCP ufficiale. Per ricerche note usa l'URL di ricerca diretto, es. YouTube https://www.youtube.com/results?search_query=... o Google https://www.google.com/search?q=...",
      "parameters": {
        "type": "object",
        "properties": {
          "url": {
            "type": "string",
            "description": "Indirizzo completo http:// o https:// da aprire."
          }
        },
        "required": [
          "url"
        ]
      }
    },
    {
      "name": "browser_click",
      "description": "Clicca un pulsante o link nel browser vero tramite Playwright MCP ufficiale, solo con ref fresco dell'ultima lettura pagina. Blocca CAPTCHA e campi sensibili; dopo il click rileggi la pagina.",
      "parameters": {
        "type": "object",
        "properties": {
          "ref": {
            "type": "string",
            "description": "Riferimento elemento dallo snapshot accessibile (es. e12)."
          },
          "element": {
            "type": "string",
            "description": "Etichetta leggibile del pulsante o link."
          }
        },
        "required": [
          "ref",
          "element"
        ]
      }
    },
    {
      "name": "browser_navigate_back",
      "description": "Torna alla pagina precedente nella scheda concessa del browser tramite Playwright MCP ufficiale.",
      "parameters": {
        "type": "object",
        "properties": {}
      }
    },
    {
      "name": "browser_tabs",
      "description": "Elenca le schede concesse (list), apre una nuova scheda concessa (new) o cambia scheda (select) via Playwright MCP ufficiale.",
      "parameters": {
        "type": "object",
        "properties": {
          "action": {
            "type": "string",
            "enum": [
              "list",
              "new",
              "select"
            ]
          },
          "index": {
            "type": "integer"
          },
          "url": {
            "type": "string"
          }
        },
        "required": [
          "action"
        ]
      }
    },
    {
      "name": "email_list_recent",
      "description": "Legge in sola lettura le ultime email configurate in Grail.",
      "parameters": {
        "type": "object",
        "properties": {
          "limit": {
            "type": "integer",
            "description": "Numero massimo email (1-50)."
          }
        }
      }
    },
    {
      "name": "calendar_list_upcoming",
      "description": "Legge in sola lettura i prossimi eventi del calendario configurato in Grail.",
      "parameters": {
        "type": "object",
        "properties": {
          "days": {
            "type": "integer",
            "description": "Giorni da guardare (1-31, default 7)."
          }
        }
      }
    },
    {
      "name": "daily_briefing_data",
      "description": "Prepara le sezioni email e calendario del briefing.",
      "parameters": {
        "type": "object",
        "properties": {}
      }
    },
    {
      "name": "web_search",
      "description": "Esegue una ricerca web leggera e restituisce titoli, fonti ed estratti.",
      "parameters": {
        "type": "object",
        "properties": {
          "query": {
            "type": "string",
            "description": "Testo da cercare (max 200 caratteri)."
          },
          "max_results": {
            "type": "integer",
            "description": "Numero massimo risultati (1-10)."
          }
        },
        "required": [
          "query"
        ]
      }
    },
    {
      "name": "web_fetch",
      "description": "Scarica e legge il testo di una pagina web pubblica http/https, con limiti e senza reti private.",
      "parameters": {
        "type": "object",
        "properties": {
          "url": {
            "type": "string"
          },
          "max_chars": {
            "type": "integer"
          },
          "timeout_seconds": {
            "type": "integer"
          }
        },
        "required": [
          "url"
        ]
      }
    },
    {
      "name": "open_url",
      "description": "Apre un indirizzo web pubblico http/https nel browser del PC.",
      "parameters": {
        "type": "object",
        "properties": {
          "url": {
            "type": "string",
            "description": "Indirizzo web pubblico da aprire."
          }
        },
        "required": [
          "url"
        ]
      }
    }
  ] as const;

/** Downsample con media a blocchi: da sampleRate del browser a 16 kHz. */
export function downsampleTo16k(input: Float32Array, inputSampleRate: number): Float32Array {
  if (inputSampleRate === INPUT_SAMPLE_RATE) {
    return input;
  }
  const ratio = inputSampleRate / INPUT_SAMPLE_RATE;
  const outputLength = Math.floor(input.length / ratio);
  const output = new Float32Array(outputLength);
  for (let i = 0; i < outputLength; i++) {
    const start = Math.floor(i * ratio);
    const end = Math.min(input.length, Math.floor((i + 1) * ratio));
    let sum = 0;
    for (let j = start; j < end; j++) {
      sum += input[j];
    }
    output[i] = end > start ? sum / (end - start) : 0;
  }
  return output;
}

/** Float32 [-1,1] -> PCM16 little-endian (formato Gemini Live). */
export function floatToPcm16(input: Float32Array): Uint8Array {
  const bytes = new Uint8Array(input.length * 2);
  const view = new DataView(bytes.buffer);
  for (let i = 0; i < input.length; i++) {
    const clamped = Math.max(-1, Math.min(1, input[i]));
    view.setInt16(i * 2, Math.round(clamped * 32767), true);
  }
  return bytes;
}

/** PCM16 little-endian -> Float32 [-1,1] per la riproduzione. */
export function pcm16ToFloat(bytes: Uint8Array): Float32Array<ArrayBuffer> {
  const samples = Math.floor(bytes.length / 2);
  const output = new Float32Array(new ArrayBuffer(samples * 4));
  const view = new DataView(bytes.buffer, bytes.byteOffset, samples * 2);
  for (let i = 0; i < samples; i++) {
    output[i] = view.getInt16(i * 2, true) / 32768;
  }
  return output;
}

export function bytesToBase64(bytes: Uint8Array): string {
  let binary = '';
  const chunk = 0x8000;
  for (let i = 0; i < bytes.length; i += chunk) {
    binary += String.fromCharCode(...bytes.subarray(i, i + chunk));
  }
  return btoa(binary);
}

export function base64ToBytes(base64: string): Uint8Array {
  const binary = atob(base64);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) {
    bytes[i] = binary.charCodeAt(i);
  }
  return bytes;
}

export function formatElapsed(totalSeconds: number): string {
  const safe = Math.max(0, Math.floor(totalSeconds));
  const minutes = Math.floor(safe / 60);
  const seconds = safe % 60;
  return `${minutes}:${String(seconds).padStart(2, '0')}`;
}

interface LiveFunctionCall {
  id: string;
  name: string;
  args: Record<string, unknown>;
}

@Injectable({ providedIn: 'root' })
export class GeminiLiveService {
  private readonly api = inject(BackendApiService);

  readonly status = signal<GeminiLiveStatus>('off');
  readonly errorMessage = signal<string | null>(null);
  /** Task 72: stato consenso microfono distinto (mai chiesto/popup/consentito/negato/bloccato/assente/non sicuro). */
  readonly micPermissionState = signal<MicPermissionState>('unknown');
  readonly elapsedSeconds = signal(0);
  readonly maxSessionSeconds = signal(0);
  /** Minuti voce consumati in questa apertura dashboard (contatore costi). */
  readonly totalVoiceSeconds = signal(0);
  readonly transcript = signal<GeminiLiveTranscriptLine[]>([]);

  private socket: WebSocket | null = null;
  private mediaStream: MediaStream | null = null;
  private audioContext: AudioContext | null = null;
  private micSource: MediaStreamAudioSourceNode | null = null;
  private micNode: AudioWorkletNode | ScriptProcessorNode | null = null;
  private micWorkletUrl: string | null = null;
  private playbackSources = new Set<AudioBufferSourceNode>();
  private nextPlaybackTime = 0;
  private sessionStartedAtMs = 0;
  private elapsedTimer: ReturnType<typeof setInterval> | null = null;
  private capTimer: ReturnType<typeof setTimeout> | null = null;
  private setupComplete = false;
  private stopping = false;
  private nextLineId = 1;

  get isActive(): boolean {
    return this.status() === 'live' || this.status() === 'connecting';
  }

  async toggle(): Promise<void> {
    if (this.isActive) {
      this.stop('Microfono spento: sessione voce chiusa subito.');
      return;
    }
    await this.start();
  }

  async start(): Promise<void> {
    if (this.isActive) {
      return;
    }
    this.stopping = false;
    this.setupComplete = false;
    this.errorMessage.set(null);
    this.status.set('connecting');

    try {
      // Task 72: nessuna richiesta senza gesto utente — start() parte solo
      // dal clic sul microfono, e getUserMedia viene chiamato subito, in
      // modo sincrono dentro quel gesto, così Chrome mostra il popup di
      // consenso su telefono e PC quando il permesso non è ancora deciso.
      if (!window.isSecureContext) {
        this.micPermissionState.set('insecure');
        throw new Error(
          'Contesto non sicuro: senza HTTPS (o localhost) Chrome non espone il microfono e ' +
            'non può mostrare il popup di consenso. Apri la dashboard dal suo indirizzo HTTPS. ' +
            'La chat testuale resta disponibile.',
        );
      }
      if (!navigator.mediaDevices?.getUserMedia) {
        this.micPermissionState.set('unavailable');
        throw new Error(
          'Questo browser non espone il microfono qui (serve un browser aggiornato con accesso ' +
            'al microfono). La chat testuale resta disponibile.',
        );
      }

      // getUserMedia parte subito, dentro il gesto del clic: è questo che
      // fa comparire il popup Chrome quando il permesso è da decidere.
      const streamPromise = navigator.mediaDevices.getUserMedia({
        audio: { echoCancellation: true, noiseSuppression: true, channelCount: 1 },
      });
      // Evita unhandled rejection mentre leggiamo lo stato del permesso.
      streamPromise.catch(() => {});

      // Stato permesso (sola lettura, non è una richiesta): distingue
      // mai-chiesto/consentito/bloccato e impedisce il falso "dai il
      // permesso" quando Chrome ha già "Consenti" nelle impostazioni sito.
      const permissionBefore = await this.readMicPermissionState();
      if (permissionBefore === 'prompt') {
        // Popup in attesa della scelta dell'utente in Chrome.
        this.micPermissionState.set('requesting');
      } else if (permissionBefore !== 'unknown') {
        this.micPermissionState.set(permissionBefore);
      }

      try {
        this.mediaStream = await streamPromise;
      } catch (micErr) {
        const outcome = classifyMicError(
          micErr instanceof DOMException ? micErr.name : '',
          permissionBefore,
        );
        this.micPermissionState.set(outcome.state);
        throw new Error(outcome.message);
      }
      this.micPermissionState.set('granted');

      // Token effimero dal backend: se chiave/quota/rete mancano, il
      // backend dichiara il motivo col passo da fare e la voce non parte.
      const token = await this.api.createGeminiLiveToken();
      this.maxSessionSeconds.set(token.max_session_seconds);

      const AudioContextCtor =
        window.AudioContext ??
        (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
      if (!AudioContextCtor) {
        throw new Error('Audio non supportato da questo browser. La chat testuale resta disponibile.');
      }
      this.audioContext = new AudioContextCtor();
      await this.audioContext.resume();

      // Token usa-e-getta come access_token: strada ufficiale Google per
      // WebSocket browser (l'header Authorization non è impostabile da
      // browser). Non è la chiave vera e scade in circa un minuto.
      const socket = new WebSocket(
        `${LIVE_WS_ENDPOINT}?access_token=${encodeURIComponent(token.token)}`,
      );
      this.socket = socket;
      socket.binaryType = 'arraybuffer';

      socket.onopen = () => {
        socket.send(JSON.stringify(this.buildSetupMessage(token.model)));
      };
      socket.onmessage = (event) => {
        void this.handleServerMessage(event.data);
      };
      socket.onerror = () => {
        if (!this.stopping && !this.setupComplete) {
          this.fail(
            'Connessione voce a Gemini non riuscita (rete, quota o token scaduto). ' +
              'La chat testuale resta disponibile; riprova col microfono.',
          );
        }
      };
      socket.onclose = () => {
        if (this.stopping) {
          return;
        }
        if (this.setupComplete) {
          this.stop('Sessione voce chiusa da Gemini (limite sessione o rete). Microfono spento; la chat resta.');
        } else if (this.status() === 'connecting') {
          this.fail(
            'Gemini ha chiuso la sessione prima di partire (quota, chiave o modello da verificare sul backend). ' +
              'La chat testuale resta disponibile.',
          );
        }
      };
    } catch (err) {
      this.fail(this.describeStartError(err));
    }
  }

  /** Stop immediato: microfono rosso, audio tagliato, nessuna registrazione. */
  stop(reason?: string): void {
    const wasLive = this.setupComplete;
    this.stopping = true;
    this.setupComplete = false;
    this.teardownAudioAndSocket();
    this.status.set('off');
    if (wasLive && this.sessionStartedAtMs > 0) {
      const seconds = Math.round((Date.now() - this.sessionStartedAtMs) / 1000);
      this.totalVoiceSeconds.update((total) => total + seconds);
    }
    this.sessionStartedAtMs = 0;
    this.elapsedSeconds.set(0);
    if (reason) {
      this.pushTranscript('system', reason);
    }
  }

  private fail(message: string): void {
    this.stopping = true;
    this.setupComplete = false;
    this.teardownAudioAndSocket();
    this.status.set('error');
    this.errorMessage.set(message);
    this.pushTranscript('system', message);
    this.sessionStartedAtMs = 0;
    this.elapsedSeconds.set(0);
  }

  private teardownAudioAndSocket(): void {
    if (this.elapsedTimer !== null) {
      clearInterval(this.elapsedTimer);
      this.elapsedTimer = null;
    }
    if (this.capTimer !== null) {
      clearTimeout(this.capTimer);
      this.capTimer = null;
    }
    for (const source of this.playbackSources) {
      try {
        source.stop();
      } catch {
        // Già fermata.
      }
    }
    this.playbackSources.clear();
    this.nextPlaybackTime = 0;

    if (this.micNode) {
      this.micNode.disconnect();
      if ('onaudioprocess' in this.micNode) {
        (this.micNode as ScriptProcessorNode).onaudioprocess = null;
      }
      this.micNode = null;
    }
    this.micSource?.disconnect();
    this.micSource = null;
    if (this.micWorkletUrl) {
      URL.revokeObjectURL(this.micWorkletUrl);
      this.micWorkletUrl = null;
    }
    for (const track of this.mediaStream?.getTracks() ?? []) {
      track.stop();
    }
    this.mediaStream = null;
    if (this.socket) {
      this.socket.onopen = null;
      this.socket.onmessage = null;
      this.socket.onerror = null;
      this.socket.onclose = null;
      try {
        this.socket.close();
      } catch {
        // Già chiusa.
      }
      this.socket = null;
    }
    if (this.audioContext) {
      void this.audioContext.close().catch(() => {});
      this.audioContext = null;
    }
  }

  private buildSetupMessage(model: string): unknown {
    const normalizedModel = model.startsWith('models/') ? model : `models/${model}`;
    return {
      setup: {
        model: normalizedModel,
        generationConfig: { responseModalities: ['AUDIO'] },
        systemInstruction: {
          parts: [
            {
              text:
                "Sei Grail, assistente personale sul PC dell'utente, raggiunto dalla dashboard su telefono con cuffiette. Rispondi in italiano, breve e naturale. Hai gli stessi strumenti sicuri della voce nell'app Grail: usali quando l'utente chiede un'azione sul PC, inclusi aprire o chiudere la Fotocamera con os_open_app/os_close_camera, leggere la finestra attiva con get_screen_context e usare il browser vero con Playwright tramite browser_read_page, browser_navigate, browser_click, browser_fill_fields, browser_tabs e browser_navigate_back. Non dire di non avere permessi prima di aver provato lo strumento adatto: decide la policy del PC. Dichiara l'esito reale restituito dallo strumento, non inventarlo. Se uno strumento viene rifiutato dalla policy del PC, dillo chiaramente col motivo restituito.",
            },
          ],
        },
        inputAudioTranscription: {},
        outputAudioTranscription: {},
        tools: [{ functionDeclarations: GEMINI_LIVE_TOOL_DECLARATIONS }],
      },
    };
  }

  private async startMicrophoneStreaming(): Promise<void> {
    if (!this.audioContext || !this.mediaStream) {
      return;
    }
    const context = this.audioContext;
    this.micSource = context.createMediaStreamSource(this.mediaStream);

    const sendChunk = (float32: Float32Array) => {
      if (!this.setupComplete || !this.socket || this.socket.readyState !== WebSocket.OPEN) {
        return;
      }
      const pcm = floatToPcm16(downsampleTo16k(float32, context.sampleRate));
      this.socket.send(
        JSON.stringify({
          realtimeInput: {
            audio: { mimeType: `audio/pcm;rate=${INPUT_SAMPLE_RATE}`, data: bytesToBase64(pcm) },
          },
        }),
      );
    };

    // AudioWorklet dove disponibile (telefono/browser moderni), altrimenti
    // ScriptProcessor: una sola strada attiva, scelta dichiarata dal browser.
    if (context.audioWorklet) {
      const processorCode = `
        class GrailMicProcessor extends AudioWorkletProcessor {
          process(inputs) {
            const channel = inputs[0] && inputs[0][0];
            if (channel) { this.port.postMessage(channel.slice(0)); }
            return true;
          }
        }
        registerProcessor('grail-mic-processor', GrailMicProcessor);`;
      this.micWorkletUrl = URL.createObjectURL(
        new Blob([processorCode], { type: 'application/javascript' }),
      );
      await context.audioWorklet.addModule(this.micWorkletUrl);
      const node = new AudioWorkletNode(context, 'grail-mic-processor');
      node.port.onmessage = (event: MessageEvent<Float32Array>) => sendChunk(event.data);
      this.micNode = node;
      this.micSource.connect(node);
      // Il worklet non deve suonare in cuffia: nessun collegamento a destination.
    } else {
      const node = context.createScriptProcessor(4096, 1, 1);
      node.onaudioprocess = (event) => {
        sendChunk(new Float32Array(event.inputBuffer.getChannelData(0)));
      };
      this.micNode = node;
      this.micSource.connect(node);
      node.connect(context.destination);
    }
  }

  private playPcm24k(base64: string): void {
    if (!this.audioContext) {
      return;
    }
    const context = this.audioContext;
    const samples = pcm16ToFloat(base64ToBytes(base64));
    if (samples.length === 0) {
      return;
    }
    const buffer = context.createBuffer(1, samples.length, OUTPUT_SAMPLE_RATE);
    buffer.copyToChannel(samples, 0);
    const source = context.createBufferSource();
    source.buffer = buffer;
    source.connect(context.destination);
    const startAt = Math.max(context.currentTime, this.nextPlaybackTime);
    source.start(startAt);
    this.nextPlaybackTime = startAt + buffer.duration;
    this.playbackSources.add(source);
    source.onended = () => this.playbackSources.delete(source);
  }

  private clearPlaybackQueue(): void {
    // Barge-in: l'utente parla sopra, l'audio già in coda va tagliato.
    for (const source of this.playbackSources) {
      try {
        source.stop();
      } catch {
        // Già fermata.
      }
    }
    this.playbackSources.clear();
    this.nextPlaybackTime = 0;
  }

  private async handleServerMessage(data: unknown): Promise<void> {
    let text: string;
    if (typeof data === 'string') {
      text = data;
    } else if (data instanceof ArrayBuffer) {
      text = new TextDecoder().decode(data);
    } else if (data instanceof Blob) {
      text = await data.text();
    } else {
      return;
    }

    let message: Record<string, unknown>;
    try {
      message = JSON.parse(text) as Record<string, unknown>;
    } catch {
      return;
    }

    if ('setupComplete' in message && !this.setupComplete) {
      this.setupComplete = true;
      this.status.set('live');
      this.errorMessage.set(null);
      this.sessionStartedAtMs = Date.now();
      this.elapsedSeconds.set(0);
      this.pushTranscript(
        'system',
        `Gemini Live attivo: parla pure. Tetto sessione ${formatElapsed(this.maxSessionSeconds())} minuti, poi il microfono si spegne da solo.`,
      );
      this.elapsedTimer = setInterval(() => {
        this.elapsedSeconds.set(Math.floor((Date.now() - this.sessionStartedAtMs) / 1000));
      }, 500);
      const capMs = Math.max(1, this.maxSessionSeconds()) * 1000;
      this.capTimer = setTimeout(() => {
        this.stop(
          `Tetto sessione voce raggiunto (${formatElapsed(this.maxSessionSeconds())} minuti): microfono spento per contenere i costi. Riaccendilo per continuare.`,
        );
      }, capMs);
      try {
        await this.startMicrophoneStreaming();
      } catch {
        this.fail('Microfono non avviabile in questo browser. La chat testuale resta disponibile.');
      }
      return;
    }

    const serverContent = message['serverContent'] as Record<string, unknown> | undefined;
    if (serverContent) {
      if (serverContent['interrupted'] === true) {
        this.clearPlaybackQueue();
      }
      const modelTurn = serverContent['modelTurn'] as Record<string, unknown> | undefined;
      const parts = modelTurn?.['parts'] as Record<string, unknown>[] | undefined;
      for (const part of parts ?? []) {
        const inlineData = part['inlineData'] as Record<string, unknown> | undefined;
        if (
          typeof inlineData?.['mimeType'] === 'string' &&
          (inlineData['mimeType'] as string).startsWith('audio/pcm') &&
          typeof inlineData['data'] === 'string'
        ) {
          this.playPcm24k(inlineData['data'] as string);
        }
      }
      this.appendTranscription(serverContent['inputTranscription'], 'user');
      this.appendTranscription(serverContent['outputTranscription'], 'assistant');
    }

    const toolCall = message['toolCall'] as Record<string, unknown> | undefined;
    const functionCalls = toolCall?.['functionCalls'] as Record<string, unknown>[] | undefined;
    if (functionCalls && functionCalls.length > 0) {
      await this.executeToolCalls(
        functionCalls.map((call) => ({
          id: typeof call['id'] === 'string' ? (call['id'] as string) : `call-${Date.now()}`,
          name: typeof call['name'] === 'string' ? (call['name'] as string) : '',
          args:
            call['args'] && typeof call['args'] === 'object'
              ? (call['args'] as Record<string, unknown>)
              : {},
        })),
      );
    }

    if ('goAway' in message) {
      this.stop('Gemini sta chiudendo la sessione voce (limite di durata): microfono spento. Riaccendilo per continuare.');
    }
  }

  private appendTranscription(raw: unknown, role: 'user' | 'assistant'): void {
    const transcription = raw as Record<string, unknown> | undefined;
    const text = typeof transcription?.['text'] === 'string' ? (transcription['text'] as string).trim() : '';
    if (!text) {
      return;
    }
    // Le trascrizioni arrivano a pezzi: accodale all'ultima riga dello
    // stesso parlante finché non cambia turno. Solo memoria, mai salvate.
    this.transcript.update((lines) => {
      const last = lines[lines.length - 1];
      if (last && last.role === role) {
        return [...lines.slice(0, -1), { ...last, text: `${last.text} ${text}`.trim() }];
      }
      return [...lines.slice(-29), { id: this.nextLineId++, role, text }];
    });
  }

  private async executeToolCalls(calls: LiveFunctionCall[]): Promise<void> {
    const responses: { id: string; name: string; response: { output: string } }[] = [];
    for (const call of calls) {
      let output: string;
      try {
        // Stesso canale comandi dashboard -> PC e stessa policy: il PC
        // decide ed esegue, qui si dichiara solo l'esito reale.
        // Attesa massima del canale comandi: Playwright e occhi possono
        // richiedere piu' dei 20s precedenti; oltre, l'esito va dichiarato
        // come ancora in corso, mai come riuscito.
        const command = await this.api.sendPc2Command(call.name, call.args, 25);
        output =
          command.status === 'pending' || command.status === 'dispatched'
            ? `Comando ${call.name} inviato al PC ma non ancora concluso entro l'attesa massima: ` +
              'dichiara che e ancora in corso, non che e riuscito.'
            : command.dashboard_detail ||
              command.whatsapp_summary ||
              `Comando ${call.name}: stato ${command.status}.`;
        this.pushTranscript('system', `Strumento ${call.name}: ${command.status}.`);
      } catch (err) {
        output = `Strumento ${call.name} non eseguito: ${this.api.normalizeError(err).message}`;
        this.pushTranscript('system', output);
      }
      responses.push({ id: call.id, name: call.name, response: { output } });
    }

    if (this.socket && this.socket.readyState === WebSocket.OPEN) {
      this.socket.send(JSON.stringify({ toolResponse: { functionResponses: responses } }));
    }
  }

  private pushTranscript(role: GeminiLiveTranscriptLine['role'], text: string): void {
    this.transcript.update((lines) => [
      ...lines.slice(-29),
      { id: this.nextLineId++, role, text },
    ]);
  }

  /**
   * Task 72: legge lo stato del permesso microfono senza richiederlo
   * (Permissions API). 'prompt' = mai deciso, il popup deve comparire al
   * clic; 'granted' = già consentito, nessuna richiesta ripetuta;
   * 'denied' = bloccato nelle impostazioni sito, popup impossibile.
   * Browser senza Permissions API per il microfono: 'unknown', decide
   * l'esito vero di getUserMedia.
   */
  private async readMicPermissionState(): Promise<MicPermissionState> {
    try {
      if (!navigator.permissions?.query) {
        return 'unknown';
      }
      const status = await navigator.permissions.query({
        name: 'microphone' as PermissionName,
      });
      if (status.state === 'granted') return 'granted';
      if (status.state === 'denied') return 'blocked';
      return 'prompt';
    } catch {
      return 'unknown';
    }
  }

  private describeStartError(err: unknown): string {
    if (err instanceof DOMException) {
      // Residuo difensivo: il percorso principale classifica già in start()
      // con lo stato permesso; qui resta solo la classificazione per nome.
      const outcome = classifyMicError(err.name, this.micPermissionState());
      this.micPermissionState.set(outcome.state);
      return outcome.message;
    }
    const normalized = this.api.normalizeError(err);
    if (normalized.errorCode.startsWith('gemini_') || normalized.kind !== 'unknown') {
      return normalized.message;
    }
    return err instanceof Error
      ? err.message
      : 'Avvio voce non riuscito. La chat testuale resta disponibile.';
  }
}
