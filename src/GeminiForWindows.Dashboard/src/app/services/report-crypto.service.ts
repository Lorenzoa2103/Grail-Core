import { Injectable } from '@angular/core';
import {
  DecryptedReportResult,
  EncryptedReportEnvelope,
  SystemSnapshot,
} from '../models/backend.models';

interface EncryptedReportInnerPayload {
  snapshot_file_name: string;
  snapshot_payload_base64: string;
}

const FORMAT_VERSION = '1.0';
const KDF_ALGORITHM = 'PBKDF2-HMAC-SHA256';
const CIPHER_ALGORITHM = 'AES-256-GCM';
const MIN_KDF_ITERATIONS = 100_000;
const SALT_BYTES = 16;
const KEY_BYTES = 32;
const NONCE_BYTES = 12;
const TAG_BYTES = 16;

/**
 * Pure Web Crypto API implementation of GeminiForWindows ReportCryptoEngine (Task 11).
 * Decrypts AES-256-GCM envelopes (PBKDF2-HMAC-SHA256 key wrap + AAD) strictly in browser memory
 * and verifies SHA-256 content hash and hash chain continuity.
 */
@Injectable({ providedIn: 'root' })
export class ReportCryptoService {
  private readonly encoder = new TextEncoder();
  private readonly decoder = new TextDecoder('utf-8', { fatal: true });

  async decryptAndVerify(
    envelope: EncryptedReportEnvelope,
    passphrase: string,
  ): Promise<DecryptedReportResult> {
    if (!passphrase || !passphrase.trim()) {
      return {
        ok: false,
        errorMessage: 'Inserisci la passphrase di recovery per decifrare il report in locale.',
      };
    }

    if (
      !envelope ||
      envelope.format_version !== FORMAT_VERSION ||
      !envelope.kdf ||
      envelope.kdf.algorithm !== KDF_ALGORITHM ||
      envelope.kdf.iterations < MIN_KDF_ITERATIONS ||
      !envelope.key_wrap ||
      envelope.key_wrap.algorithm !== CIPHER_ALGORITHM ||
      !envelope.cipher ||
      envelope.cipher.algorithm !== CIPHER_ALGORITHM
    ) {
      return {
        ok: false,
        errorMessage: 'Intestazione crittografica del report non valida o non supportata.',
      };
    }

    let salt: Uint8Array;
    let wrapNonce: Uint8Array;
    let wrappedKey: Uint8Array;
    let wrapTag: Uint8Array;
    let payloadNonce: Uint8Array;
    let ciphertext: Uint8Array;
    let payloadTag: Uint8Array;

    try {
      salt = this.base64ToBytes(envelope.kdf.salt_base64);
      wrapNonce = this.base64ToBytes(envelope.key_wrap.nonce_base64);
      wrappedKey = this.base64ToBytes(envelope.key_wrap.wrapped_key_base64);
      wrapTag = this.base64ToBytes(envelope.key_wrap.tag_base64);
      payloadNonce = this.base64ToBytes(envelope.cipher.nonce_base64);
      ciphertext = this.base64ToBytes(envelope.cipher.ciphertext_base64);
      payloadTag = this.base64ToBytes(envelope.cipher.tag_base64);
    } catch {
      return {
        ok: false,
        errorMessage: 'Envelope cifrato corrotto (codifica Base64 non valida).',
      };
    }

    if (
      salt.length !== SALT_BYTES ||
      wrapNonce.length !== NONCE_BYTES ||
      wrappedKey.length !== KEY_BYTES ||
      wrapTag.length !== TAG_BYTES ||
      payloadNonce.length !== NONCE_BYTES ||
      payloadTag.length !== TAG_BYTES
    ) {
      return {
        ok: false,
        errorMessage: 'Dimensioni dei parametri crittografici nell\'envelope non valide.',
      };
    }

    const subtle = globalThis.crypto?.subtle;
    if (!subtle) {
      return {
        ok: false,
        errorMessage:
          'Web Crypto API (crypto.subtle) non disponibile: apri la dashboard in HTTPS o su localhost.',
      };
    }

    const capturedRoundtrip = this.formatDotNetRoundtripUtc(envelope.captured_utc);
    const aad = this.encoder.encode(
      [
        envelope.format_version,
        String(envelope.sequence),
        envelope.snapshot_id,
        capturedRoundtrip,
        envelope.content_sha256.toLowerCase(),
        envelope.previous_chain_hash.toLowerCase(),
        envelope.chain_hash.toLowerCase(),
      ].join('|'),
    );

    try {
      const baseKey = await subtle.importKey(
        'raw',
        this.encoder.encode(passphrase),
        'PBKDF2',
        false,
        ['deriveKey'],
      );

      const kek = await subtle.deriveKey(
        {
          name: 'PBKDF2',
          salt: this.toBufferSource(salt),
          iterations: envelope.kdf.iterations,
          hash: 'SHA-256',
        },
        baseKey,
        { name: 'AES-GCM', length: 256 },
        false,
        ['decrypt'],
      );

      const wrappedCombined = this.concatBytes(wrappedKey, wrapTag);
      const rawDekBuffer = await subtle.decrypt(
        {
          name: 'AES-GCM',
          iv: this.toBufferSource(wrapNonce),
          additionalData: this.toBufferSource(aad),
          tagLength: TAG_BYTES * 8,
        },
        kek,
        this.toBufferSource(wrappedCombined),
      );

      const dekKey = await subtle.importKey('raw', rawDekBuffer, { name: 'AES-GCM' }, false, [
        'decrypt',
      ]);

      const cipherCombined = this.concatBytes(ciphertext, payloadTag);
      const innerPlainBuffer = await subtle.decrypt(
        {
          name: 'AES-GCM',
          iv: this.toBufferSource(payloadNonce),
          additionalData: this.toBufferSource(aad),
          tagLength: TAG_BYTES * 8,
        },
        dekKey,
        this.toBufferSource(cipherCombined),
      );

      const innerJson = this.decoder.decode(new Uint8Array(innerPlainBuffer));
      const inner = JSON.parse(innerJson) as Partial<EncryptedReportInnerPayload>;
      if (!inner.snapshot_file_name || !inner.snapshot_payload_base64) {
        return {
          ok: false,
          errorMessage: 'Payload interno decifrato incompleto o non valido.',
        };
      }

      const snapshotBytes = this.base64ToBytes(inner.snapshot_payload_base64);
      const actualContentSha = await this.sha256Hex(snapshotBytes);
      if (actualContentSha !== envelope.content_sha256.toLowerCase()) {
        return {
          ok: false,
          errorMessage: 'Verifica integrità fallita: hash SHA-256 del contenuto non corrisponde.',
        };
      }

      const safeFileName = inner.snapshot_file_name.split(/[\\/]/).pop() ?? inner.snapshot_file_name;
      const chainCanonical = [
        String(envelope.sequence),
        envelope.snapshot_id,
        capturedRoundtrip,
        safeFileName,
        envelope.content_sha256.toLowerCase(),
        envelope.previous_chain_hash.toLowerCase(),
      ].join('|');
      const recomputedChainHash = await this.sha256Hex(this.encoder.encode(chainCanonical));
      if (recomputedChainHash !== envelope.chain_hash.toLowerCase()) {
        return {
          ok: false,
          errorMessage: 'Verifica hash chain fallita: chain_hash non coerente con i metadati.',
        };
      }

      const snapshot = JSON.parse(this.decoder.decode(snapshotBytes)) as SystemSnapshot;
      if (
        !snapshot ||
        typeof snapshot.snapshot_id !== 'string' ||
        snapshot.snapshot_id.toLowerCase() !== envelope.snapshot_id.toLowerCase()
      ) {
        return {
          ok: false,
          errorMessage: 'Verifica integrità fallita: snapshot_id non corrisponde all\'envelope.',
        };
      }

      return {
        ok: true,
        snapshot,
        fileName: safeFileName,
        chainVerified: true,
      };
    } catch {
      return {
        ok: false,
        errorMessage:
          'Decifratura fallita: passphrase errata oppure envelope cifrato manomesso/corrotto.',
      };
    }
  }

  /**
   * Formats an ISO-8601 UTC timestamp to match .NET's DateTimeOffset.ToUniversalTime().ToString("O")
   * format: YYYY-MM-DDTHH:mm:ss.fffffff+00:00 (always 7 fractional digits and +00:00).
   */
  formatDotNetRoundtripUtc(iso: string): string {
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

    const isoMillis = parsed.toISOString(); // YYYY-MM-DDTHH:mm:ss.sssZ
    return `${isoMillis.slice(0, -1)}0000+00:00`;
  }

  private async sha256Hex(bytes: Uint8Array): Promise<string> {
    const hashBuffer = await globalThis.crypto.subtle.digest('SHA-256', this.toBufferSource(bytes));
    return Array.from(new Uint8Array(hashBuffer))
      .map((b) => b.toString(16).padStart(2, '0'))
      .join('');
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

