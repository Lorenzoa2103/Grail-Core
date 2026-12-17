import { TestBed } from '@angular/core/testing';
import { Pc2ScreenFrameDto } from '../models/backend.models';
import { ScreenCryptoService } from './screen-crypto.service';

describe('ScreenCryptoService', () => {
  let service: ScreenCryptoService;

  beforeEach(() => {
    TestBed.configureTestingModule({});
    service = TestBed.inject(ScreenCryptoService);
  });

  async function encryptLikeDotNet(
    plainBytes: Uint8Array,
    apiKey: string,
    deviceId: string,
    frameSeq: number,
    capturedUtcIso: string,
    contentType: string,
    width: number,
    height: number,
  ): Promise<Pc2ScreenFrameDto> {
    const enc = new TextEncoder();
    const keyHash = await crypto.subtle.digest('SHA-256', enc.encode(`grail-pc2-screen-v1:${apiKey}`));
    const aesKey = await crypto.subtle.importKey('raw', keyHash, { name: 'AES-GCM' }, false, ['encrypt']);
    const nonce = crypto.getRandomValues(new Uint8Array(12));
    const capturedRoundtrip = capturedUtcIso.replace('Z', '0000+00:00');
    const aad = enc.encode(`${deviceId}|${frameSeq}|${capturedRoundtrip}|${contentType}|${width}|${height}`);

    const encrypted = new Uint8Array(
      await crypto.subtle.encrypt(
        { name: 'AES-GCM', iv: nonce, additionalData: aad, tagLength: 128 },
        aesKey,
        plainBytes.buffer as ArrayBuffer,
      ),
    );
    const cipher = encrypted.slice(0, encrypted.length - 16);
    const tag = encrypted.slice(encrypted.length - 16);

    const toB64 = (arr: Uint8Array) => btoa(String.fromCharCode(...arr));
    return {
      device_id: deviceId,
      frame_seq: frameSeq,
      captured_utc: capturedUtcIso,
      privacy_paused: false,
      privacy_reason: null,
      active_window_title: 'Test Window',
      content_type: contentType,
      width,
      height,
      frame_sha256_prefix: '1234567890ab',
      algorithm: 'AES-256-GCM',
      nonce_base64: toB64(nonce),
      ciphertext_base64: toB64(cipher),
      tag_base64: toB64(tag),
    };
  }

  it('decrypts a valid AES-256-GCM frame in browser memory and rejects wrong keys', async () => {
    const sample = new Uint8Array([0x89, 0x50, 0x4e, 0x47, 1, 2, 3, 4]);
    const frame = await encryptLikeDotNet(
      sample,
      'dashboard-secret-key',
      'primary-pc',
      7,
      '2026-12-17T17:45:00.000Z',
      'image/png',
      800,
      450,
    );

    const ok = await service.decryptFrame(frame, 'dashboard-secret-key');
    expect(ok.ok).toBe(true);
    expect(Array.from(ok.bytes!)).toEqual(Array.from(sample));

    const wrongKey = await service.decryptFrame(frame, 'wrong-key');
    expect(wrongKey.ok).toBe(false);
  });

  it('refuses to decrypt when privacy_paused is true', async () => {
    const res = await service.decryptFrame(
      {
        device_id: 'primary-pc',
        frame_seq: 8,
        captured_utc: '2026-12-17T17:45:05Z',
        privacy_paused: true,
        privacy_reason: 'Campo password attivo',
        active_window_title: null,
        content_type: 'image/png',
        width: 0,
        height: 0,
        frame_sha256_prefix: null,
        algorithm: 'AES-256-GCM',
        nonce_base64: null,
        ciphertext_base64: null,
        tag_base64: null,
      },
      'dashboard-secret-key',
    );
    expect(res.ok).toBe(false);
    expect(res.errorMessage).toContain('privacy');
  });
});
