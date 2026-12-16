import { TestBed } from '@angular/core/testing';
import { EncryptedReportEnvelope, SystemSnapshot } from '../models/backend.models';
import { ReportCryptoService } from './report-crypto.service';

const GENESIS_HASH = '0'.repeat(64);

function bytesToBase64(bytes: Uint8Array): string {
  let binary = '';
  for (let i = 0; i < bytes.length; i++) {
    binary += String.fromCharCode(bytes[i]);
  }
  return btoa(binary);
}

async function sha256Hex(bytes: Uint8Array): Promise<string> {
  const buf = await globalThis.crypto.subtle.digest('SHA-256', bytes.slice().buffer);
  return Array.from(new Uint8Array(buf))
    .map((b) => b.toString(16).padStart(2, '0'))
    .join('');
}

async function buildTestEnvelope(
  snapshot: SystemSnapshot,
  passphrase: string,
  sequence = 1,
): Promise<EncryptedReportEnvelope> {
  const enc = new TextEncoder();
  const snapshotBytes = enc.encode(JSON.stringify(snapshot));
  const contentSha = await sha256Hex(snapshotBytes);
  const fileName = `snapshot-${sequence}.json`;
  const capturedDotNetO = '2026-12-16T10:00:00.0000000+00:00';
  const chainHash = await sha256Hex(
    enc.encode(
      [String(sequence), snapshot.snapshot_id, capturedDotNetO, fileName, contentSha, GENESIS_HASH].join('|'),
    ),
  );

  const aad = enc.encode(
    ['1.0', String(sequence), snapshot.snapshot_id, capturedDotNetO, contentSha, GENESIS_HASH, chainHash].join('|'),
  );

  const salt = globalThis.crypto.getRandomValues(new Uint8Array(16));
  const wrapNonce = globalThis.crypto.getRandomValues(new Uint8Array(12));
  const payloadNonce = globalThis.crypto.getRandomValues(new Uint8Array(12));
  const dekRaw = globalThis.crypto.getRandomValues(new Uint8Array(32));

  const iterations = 100_000;
  const baseKey = await globalThis.crypto.subtle.importKey('raw', enc.encode(passphrase), 'PBKDF2', false, [
    'deriveKey',
  ]);
  const kek = await globalThis.crypto.subtle.deriveKey(
    { name: 'PBKDF2', salt: salt.slice().buffer, iterations, hash: 'SHA-256' },
    baseKey,
    { name: 'AES-GCM', length: 256 },
    false,
    ['encrypt'],
  );

  const wrappedFull = new Uint8Array(
    await globalThis.crypto.subtle.encrypt(
      { name: 'AES-GCM', iv: wrapNonce.slice().buffer, additionalData: aad.slice().buffer, tagLength: 128 },
      kek,
      dekRaw.slice().buffer,
    ),
  );
  const wrappedKey = wrappedFull.slice(0, 32);
  const wrapTag = wrappedFull.slice(32);

  const dekKey = await globalThis.crypto.subtle.importKey('raw', dekRaw.slice().buffer, { name: 'AES-GCM' }, false, [
    'encrypt',
  ]);
  const innerBytes = enc.encode(
    JSON.stringify({
      snapshot_file_name: fileName,
      snapshot_payload_base64: bytesToBase64(snapshotBytes),
    }),
  );
  const cipherFull = new Uint8Array(
    await globalThis.crypto.subtle.encrypt(
      { name: 'AES-GCM', iv: payloadNonce.slice().buffer, additionalData: aad.slice().buffer, tagLength: 128 },
      dekKey,
      innerBytes.slice().buffer,
    ),
  );
  const ciphertext = cipherFull.slice(0, cipherFull.length - 16);
  const payloadTag = cipherFull.slice(cipherFull.length - 16);

  return {
    format_version: '1.0',
    sequence,
    snapshot_id: snapshot.snapshot_id,
    // Simulate System.Text.Json serializing without trailing fractional zeros
    captured_utc: '2026-12-16T10:00:00+00:00',
    content_sha256: contentSha,
    previous_chain_hash: GENESIS_HASH,
    chain_hash: chainHash,
    kdf: {
      algorithm: 'PBKDF2-HMAC-SHA256',
      iterations,
      salt_base64: bytesToBase64(salt),
    },
    key_wrap: {
      algorithm: 'AES-256-GCM',
      nonce_base64: bytesToBase64(wrapNonce),
      wrapped_key_base64: bytesToBase64(wrappedKey),
      tag_base64: bytesToBase64(wrapTag),
    },
    cipher: {
      algorithm: 'AES-256-GCM',
      nonce_base64: bytesToBase64(payloadNonce),
      ciphertext_base64: bytesToBase64(ciphertext),
      tag_base64: bytesToBase64(payloadTag),
    },
  };
}

describe('ReportCryptoService', () => {
  let service: ReportCryptoService;

  const sampleSnapshot: SystemSnapshot = {
    schema_version: '1.0',
    snapshot_id: 'snap-crypto-01',
    captured_utc: '2026-12-16T10:00:00+00:00',
    app_version: '0.1.0',
    redacted: true,
    hardware: {
      cpu_name: 'AMD Ryzen Test',
      architecture: 'X64',
      logical_processors: 16,
      total_memory_mb: 32768,
      available_memory_mb: 16384,
      gpus: ['Test GPU'],
    },
    windows_build: {
      os_description: 'Windows 11',
      product_name: 'Windows 11 Pro',
      edition_id: 'Professional',
      display_version: '24H2',
      current_build: '26100',
      ubr: 100,
      os_version: '10.0.26100',
      uptime_minutes: 120,
    },
    drivers: [],
    installed_apps: [{ name: 'Git', version: '2.47.0', publisher: 'Git', install_date: null }],
    services: [],
    network: [],
    disks: [{ name: 'C:\\', drive_type: 'Fixed', format: 'NTFS', total_gb: 500, free_gb: 200, used_percent: 60 }],
    recent_errors: [],
  };

  beforeEach(() => {
    TestBed.configureTestingModule({});
    service = TestBed.inject(ReportCryptoService);
  });

  it('normalizes ISO timestamps to .NET DateTimeOffset roundtrip O format', () => {
    expect(service.formatDotNetRoundtripUtc('2026-12-16T10:00:00+00:00')).toBe(
      '2026-12-16T10:00:00.0000000+00:00',
    );
    expect(service.formatDotNetRoundtripUtc('2026-12-16T10:00:00.123Z')).toBe(
      '2026-12-16T10:00:00.1230000+00:00',
    );
  });

  it('decrypts a valid AES-256-GCM envelope and verifies SHA-256 + hash chain', async () => {
    const envelope = await buildTestEnvelope(sampleSnapshot, 'correct-recovery-passphrase');
    const result = await service.decryptAndVerify(envelope, 'correct-recovery-passphrase');

    expect(result.ok).toBe(true);
    expect(result.chainVerified).toBe(true);
    expect(result.snapshot?.snapshot_id).toBe('snap-crypto-01');
    expect(result.snapshot?.hardware.cpu_name).toBe('AMD Ryzen Test');
  });

  it('rejects wrong passphrase and tampered envelope cleanly', async () => {
    const envelope = await buildTestEnvelope(sampleSnapshot, 'correct-recovery-passphrase');

    const wrongPass = await service.decryptAndVerify(envelope, 'wrong-passphrase');
    expect(wrongPass.ok).toBe(false);
    expect(wrongPass.snapshot).toBeUndefined();

    const tampered: EncryptedReportEnvelope = {
      ...envelope,
      sequence: 99, // alters AAD
    };
    const tamperedRes = await service.decryptAndVerify(tampered, 'correct-recovery-passphrase');
    expect(tamperedRes.ok).toBe(false);
  });
});

