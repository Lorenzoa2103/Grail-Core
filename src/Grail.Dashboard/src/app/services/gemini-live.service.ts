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

export interface GeminiLiveTranscriptLine {
  id: number;
  role: 'user' | 'assistant' | 'system';
  text: string;
}

const LIVE_WS_ENDPOINT =
  'wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent';
const INPUT_SAMPLE_RATE = 16000;
const OUTPUT_SAMPLE_RATE = 24000;

/**
 * Strumenti dichiarati a Gemini: sottoinsieme vocale del catalogo Grail,
 * stessi nomi/argomenti degli strumenti tipizzati sul PC. Il PC valida
 * comunque nome, argomenti e policy a ogni comando.
 */
export const GEMINI_LIVE_TOOL_DECLARATIONS = [
  {
    name: 'get_system_status',
    description: 'Legge lo stato attuale del PC: sistema, uptime, CPU, RAM e spazio su disco.',
    parameters: { type: 'object', properties: {} },
  },
  {
    name: 'list_processes',
    description: 'Elenca i processi Windows attivi ordinati per memoria.',
    parameters: {
      type: 'object',
      properties: {
        limit: { type: 'integer', description: 'Numero massimo di processi (1-50, default 20).' },
        name_filter: { type: 'string', description: 'Filtro opzionale sul nome del processo.' },
      },
    },
  },
  {
    name: 'pc_health_check',
    description: 'Controlla la salute del PC: risorse, dischi, sicurezza, processi, avvio, energia.',
    parameters: { type: 'object', properties: {} },
  },
  {
    name: 'os_media_status',
    description: 'Legge cosa sta suonando su Windows, volume e stato muto.',
    parameters: { type: 'object', properties: {} },
  },
  {
    name: 'os_media_control',
    description:
      'Controlla riproduzione e volume di Windows: prossima/precedente, play/pausa, volume, muto.',
    parameters: {
      type: 'object',
      properties: {
        action: {
          type: 'string',
          enum: [
            'next',
            'previous',
            'play_pause',
            'play',
            'pause',
            'volume_up',
            'volume_down',
            'set_volume',
            'mute',
            'unmute',
            'toggle_mute',
          ],
        },
        volume_percent: { type: 'integer', description: 'Volume 0..100, solo per set_volume.' },
        step_percent: { type: 'integer', description: 'Passo volume 1..50, default 10.' },
      },
      required: ['action'],
    },
  },
  {
    name: 'suspend_pc',
    description:
      "Alimentazione PC: 'suspend' mette il PC in standby (dorme), 'lock' blocca lo schermo. " +
      "Usa 'suspend' quando l'utente dice ibernazione/sospendi/dormi, 'lock' per standby/blocca schermo.",
    parameters: {
      type: 'object',
      properties: {
        action: { type: 'string', enum: ['suspend', 'lock'] },
      },
      required: ['action'],
    },
  },
  {
    name: 'os_open_app',
    description:
      "Apre un'applicazione Windows dalla allowlist sicura (es. spotify, chrome, fotocamera, notepad).",
    parameters: {
      type: 'object',
      properties: {
        app_name: { type: 'string', description: "Nome o alias dell'app, es. fotocamera." },
      },
      required: ['app_name'],
    },
  },
  {
    name: 'os_list_windows',
    description: 'Elenca le finestre aperte su Windows.',
    parameters: {
      type: 'object',
      properties: {
        query: { type: 'string', description: 'Filtro opzionale per nome app o titolo.' },
        max_windows: { type: 'integer', description: 'Numero massimo finestre (default 25).' },
      },
    },
  },
  {
    name: 'email_list_recent',
    description: 'Legge in sola lettura le ultime email configurate in Grail.',
    parameters: {
      type: 'object',
      properties: {
        limit: { type: 'integer', description: 'Numero massimo email (1-50).' },
      },
    },
  },
  {
    name: 'calendar_list_upcoming',
    description: 'Legge in sola lettura i prossimi eventi del calendario configurato in Grail.',
    parameters: {
      type: 'object',
      properties: {
        days: { type: 'integer', description: 'Giorni da guardare (1-31, default 7).' },
      },
    },
  },
  {
    name: 'daily_briefing_data',
    description: 'Prepara le sezioni email e calendario del briefing.',
    parameters: { type: 'object', properties: {} },
  },
  {
    name: 'web_search',
    description: 'Esegue una ricerca web leggera e restituisce titoli, fonti ed estratti.',
    parameters: {
      type: 'object',
      properties: {
        query: { type: 'string', description: 'Testo da cercare (max 200 caratteri).' },
        max_results: { type: 'integer', description: 'Numero massimo risultati (1-10).' },
      },
      required: ['query'],
    },
  },
  {
    name: 'open_url',
    description: 'Apre un indirizzo web pubblico http/https nel browser del PC.',
    parameters: {
      type: 'object',
      properties: {
        url: { type: 'string', description: 'Indirizzo web pubblico da aprire.' },
      },
      required: ['url'],
    },
  },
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
      if (!navigator.mediaDevices?.getUserMedia) {
        throw new Error(
          'Questo browser non consente il microfono qui (serve HTTPS e un browser aggiornato). La chat testuale resta disponibile.',
        );
      }

      // Permesso microfono: il browser lo chiede una volta e lo ricorda.
      this.mediaStream = await navigator.mediaDevices.getUserMedia({
        audio: { echoCancellation: true, noiseSuppression: true, channelCount: 1 },
      });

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
                "Sei Grail, assistente personale sul PC dell'utente, raggiunto dalla dashboard " +
                'su telefono con cuffiette. Rispondi in italiano, breve e naturale. Usa gli ' +
                "strumenti quando l'utente chiede un'azione sul PC; dichiara l'esito reale " +
                'restituito dallo strumento, non inventarlo. Se uno strumento viene rifiutato ' +
                'dalla policy del PC, dillo chiaramente.',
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
        const command = await this.api.sendPc2Command(call.name, call.args, false, 20);
        output =
          command.dashboard_detail ||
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

  private describeStartError(err: unknown): string {
    if (err instanceof DOMException && (err.name === 'NotAllowedError' || err.name === 'SecurityError')) {
      return (
        'Permesso microfono negato dal browser: consenti il microfono per questa dashboard ' +
        '(una volta sola, poi il browser lo ricorda). La chat testuale resta disponibile.'
      );
    }
    if (err instanceof DOMException && err.name === 'NotFoundError') {
      return 'Nessun microfono trovato su questo dispositivo. La chat testuale resta disponibile.';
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
