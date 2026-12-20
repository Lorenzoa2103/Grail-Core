import {
  GEMINI_LIVE_TOOL_DECLARATIONS,
  LIVE_WS_ENDPOINT,
  base64ToBytes,
  bytesToBase64,
  classifyMicError,
  downsampleTo16k,
  floatToPcm16,
  formatElapsed,
  pcm16ToFloat,
} from './gemini-live.service';

describe('GeminiLiveService helpers (Task 65)', () => {
  it('uses the Constrained endpoint required with ephemeral tokens', () => {
    expect(LIVE_WS_ENDPOINT.endsWith('BidiGenerateContentConstrained')).toBeTrue();
  });

  it('downsamples browser audio to 16 kHz for Gemini Live input', () => {
    const input = new Float32Array(4800).fill(0.5);
    const output = downsampleTo16k(input, 48000);
    expect(output.length).toBe(1600);
    expect(output[0]).toBeCloseTo(0.5);
    expect(downsampleTo16k(input, 16000)).toBe(input);
  });

  it('round-trips PCM16 little-endian audio', () => {
    const original = new Float32Array([0, 0.5, -0.5, 1, -1]);
    const decoded = pcm16ToFloat(floatToPcm16(original));
    expect(decoded.length).toBe(original.length);
    expect(decoded[1]).toBeCloseTo(0.5, 2);
    expect(decoded[2]).toBeCloseTo(-0.5, 2);
    expect(decoded[3]).toBeCloseTo(1, 2);
  });

  it('round-trips base64 audio chunks', () => {
    const bytes = new Uint8Array([0, 1, 2, 250, 255]);
    expect(base64ToBytes(bytesToBase64(bytes))).toEqual(bytes);
  });

  it('formats the voice minutes counter', () => {
    expect(formatElapsed(0)).toBe('0:00');
    expect(formatElapsed(65)).toBe('1:05');
    expect(formatElapsed(900)).toBe('15:00');
  });

  it('declares only typed Grail tools, suspend/lock without remote hibernate', () => {
    const names = GEMINI_LIVE_TOOL_DECLARATIONS.map((tool) => tool.name);
    expect(names).toContain('suspend_pc');
    expect(names).toContain('os_media_control');
    expect(names).toContain('os_open_app');
    // Stessi strumenti sicuri della voce in app: Fotocamera, occhi e
    // Playwright devono essere dichiarati, non solo media/sistema.
    expect(names).toContain('os_close_camera');
    expect(names).toContain('get_screen_context');
    expect(names).toContain('browser_read_page');
    expect(names).toContain('browser_fill_fields');
    expect(names).toContain('browser_navigate');
    expect(names).toContain('browser_click');
    expect(names).toContain('browser_tabs');
    expect(names).toContain('browser_navigate_back');
    expect(new Set(names).size).toBe(names.length);

    const suspend = GEMINI_LIVE_TOOL_DECLARATIONS.find((tool) => tool.name === 'suspend_pc');
    const action = (
      suspend?.parameters as unknown as { properties: { action: { enum: string[] } } }
    ).properties.action;
    expect(action.enum).toEqual(['suspend', 'lock']);

    // Schema Google proto: tipi maiuscoli, niente additionalProperties
    // (il POST auth_tokens lo rifiuta con 400 incolpando la chiave).
    const schemaJson = JSON.stringify(GEMINI_LIVE_TOOL_DECLARATIONS);
    expect(schemaJson).not.toContain('additionalProperties');
    expect(schemaJson).not.toContain('"type":"object"');
    expect(schemaJson).toContain('"type":"OBJECT"');
  });
});

describe('Consenso microfono dashboard (Task 72)', () => {
  it('permesso gia Consenti ma rifiuto browser: errore vero, mai falso "dai il permesso"', () => {
    const outcome = classifyMicError('NotAllowedError', 'granted');
    expect(outcome.state).toBe('blocked');
    expect(outcome.message).toContain('già concesso');
    expect(outcome.message).toContain('NotAllowedError');
    expect(outcome.message).not.toContain('consenti il microfono per questa dashboard');
  });

  it('rifiuto nel popup appena mostrato: stato negato con guida sblocco', () => {
    const outcome = classifyMicError('NotAllowedError', 'prompt');
    expect(outcome.state).toBe('denied');
    expect(outcome.message).toContain('popup Chrome');
    expect(outcome.message).toContain('Impostazioni sito');
    expect(outcome.message).toContain('Consenti');
  });

  it('permesso bloccato nelle impostazioni sito: popup impossibile, guida telefono e PC', () => {
    const outcome = classifyMicError('NotAllowedError', 'blocked');
    expect(outcome.state).toBe('blocked');
    expect(outcome.message).toContain('non può ricomparire');
    expect(outcome.message).toContain('telefono');
    expect(outcome.message).toContain('ricarica la dashboard');
  });

  it('negato senza popup e stato sconosciuto: bloccato con guida, non generico', () => {
    const outcome = classifyMicError('NotAllowedError', 'unknown');
    expect(outcome.state).toBe('blocked');
    expect(outcome.message).toContain('senza mostrare il popup');
  });

  it('contesto non sicuro, microfono assente e occupato sono stati distinti', () => {
    expect(classifyMicError('SecurityError', 'prompt').state).toBe('insecure');
    expect(classifyMicError('SecurityError', 'prompt').message).toContain('HTTPS');
    expect(classifyMicError('NotFoundError', 'granted').state).toBe('unavailable');
    expect(classifyMicError('NotFoundError', 'granted').message).toContain('Nessun microfono');
    expect(classifyMicError('NotReadableError', 'granted').state).toBe('unavailable');
    expect(classifyMicError('NotReadableError', 'granted').message).toContain('in uso');
  });
});
