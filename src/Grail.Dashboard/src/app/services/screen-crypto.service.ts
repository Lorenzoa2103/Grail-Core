import { Injectable } from '@angular/core';
import { Pc2ScreenFrameDto } from '../models/backend.models';

const SCREEN_KEY_DOMAIN_PREFIX = 'grail-pc2-screen-v1:';
const CIPHER_ALGORITHM = 'AES-256-GCM';
const NONCE_BYTES = 12;
const TAG_BYTES = 16;

export interface DecryptedScreenFrameResult {
  ok: boolean;
  bytes?: Uint8Array;
  contentType?: string;
  errorMessage?: string;
}

/**
 * Pure Web Crypto API implementation of Grail Pc2ScreenCrypto (Task 44).
 * Decrypts AES-256-GCM screen frames strictly in browser memory using the dashboard key
 * so the backend only ever relays opaque ciphertext in RAM.
 */
@Injectable({ providedIn: 'root' })
export class ScreenCryptoService {
  private readonly encoder = new TextEncoder();

  async decryptFrame(
    frame: Pc2ScreenFrameDto,
    clientApiKey: string,
  ): Promise<DecryptedScreenFrameResult> {
    if (!clientApiKey || !clientApiKey.trim()) {
      return { ok: false, errorMessage: 'Chiave dashboard mancante per decifrare lo schermo.' };
    }

    if (frame.privacy_paused) {
      return { ok: false, errorMessage: 'Schermo oscurato per privacy.' };
    }

    if (
      frame.algorithm !== CIPHER_ALGORITHM ||
      !frame.nonce_base64 ||
      !frame.ciphertext_base64 ||
      !frame.tag_base64
    ) {
      return { ok: false, errorMessage: 'Formato crittografico dello schermo non valido.' };
    }

    const subtle = globalThis.crypto?.subtle;
    if (!subtle) {
      return {
        ok: false,
        errorMessage: 'Web Crypto API non disponibile: usa HTTPS o localhost.',
      };
    }

    let nonce: Uint8Array;
    let ciphertext: Uint8Array;
    let tag: Uint8Array;
    try {
      nonce = this.base64ToBytes(frame.nonce_base64);
      ciphertext = this.base64ToBytes(frame.ciphertext_base64);
      tag = this.base64ToBytes(frame.tag_base64);
    } catch {
      return { ok: false, errorMessage: 'Dati schermo cifrati non validi (Base64).' };
    }

    if (nonce.length !== NONCE_BYTES || tag.length !== TAG_BYTES || ciphertext.length === 0) {
      return { ok: false, errorMessage: 'Parametri crittografici dello schermo non validi.' };
    }

    try {
      const keyMaterial = await subtle.digest(
        'SHA-256',
        this.toBufferSource(this.encoder.encode(SCREEN_KEY_DOMAIN_PREFIX + clientApiKey.trim())),
      );
      const aesKey = await subtle.importKey('raw', keyMaterial, { name: 'AES-GCM' }, false, [
        'decrypt',
      ]);

      const capturedRoundtrip = this.formatDotNetRoundtripUtc(frame.captured_utc);
      const aad = this.encoder.encode(
        [
          frame.device_id.trim(),
          String(frame.frame_seq),
          capturedRoundtrip,
          (frame.content_type || 'image/png').trim().toLowerCase(),
          String(frame.width),
          String(frame.height),
        ].join('|'),
      );

      const combined = this.concatBytes(ciphertext, tag);
      const plainBuffer = await subtle.decrypt(
        {
          name: 'AES-GCM',
          iv: this.toBufferSource(nonce),
          additionalData: this.toBufferSource(aad),
          tagLength: TAG_BYTES * 8,
        },
        aesKey,
        this.toBufferSource(combined),
      );

      return {
        ok: true,
        bytes: new Uint8Array(plainBuffer),
        contentType: frame.content_type || 'image/png',
      };
    } catch {
      return {
        ok: false,
        errorMessage: 'Impossibile decifrare il fotogramma: controlla la chiave di accesso.',
      };
    }
  }

  private formatDotNetRoundtripUtc(iso: string): string {
    const trimmed = iso.trim();
    const match =
      /^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2})(?:\.(\d+))?(Z|[+-]00:00)$/.exec(trimmed);
    if (match) {
      const base = match[1];
      const frac = (match[2] ?? '').padEnd(7, '0').slice(0, 7);
      return `${base}.${frac}+00:00`;
    }

    const parsed = new Date(trimmed);
    if (Number.isNaN(parsed.getTime())) {
      return trimmed;
    }

    const isoMillis = parsed.toISOString();
    return `${isoMillis.slice(0, -1)}0000+00:00`;
  }

  private base64ToBytes(b64: string): Uint8Array {
    const binary = atob(b64);
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) {
      bytes[i] = binary.charCodeAt(i);
    }
    return bytes;
  }

  private concatBytes(a: Uint8Array, b: Uint8Array): Uint8Array {
    const out = new Uint8Array(a.length + b.length);
    out.set(a, 0);
    out.set(b, a.length);
    return out;
  }

  private toBufferSource(bytes: Uint8Array): ArrayBuffer {
    const copy = new Uint8Array(bytes.byteLength);
    copy.set(bytes);
    return copy.buffer;
  }
}
