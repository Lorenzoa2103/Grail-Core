import { Injectable, computed, signal } from '@angular/core';

const SESSION_KEY_BACKEND_URL = 'grail_dashboard_backend_url';
const SESSION_KEY_API_KEY = 'grail_dashboard_api_key';
const SESSION_KEY_DEVICE_ID = 'grail_dashboard_device_id';
const SESSION_KEY_PERSIST_SESSION = 'grail_dashboard_persist_session';

/**
 * Runtime-only connection and credential state.
 * - Never embeds secrets or defaults to production URLs.
 * - API key is kept strictly in memory, or optionally in sessionStorage
 *   (cleared automatically when the browser tab closes). Never localStorage.
 * - Recovery passphrase is kept strictly in memory only (never even sessionStorage).
 */
@Injectable({ providedIn: 'root' })
export class SessionConfigService {
  readonly backendUrl = signal<string>(this.readSessionValue(SESSION_KEY_BACKEND_URL) ?? '');
  readonly apiKey = signal<string>(this.readSessionValue(SESSION_KEY_API_KEY) ?? '');
  readonly deviceId = signal<string>(this.readSessionValue(SESSION_KEY_DEVICE_ID) ?? '');
  readonly persistInSessionStorage = signal<boolean>(
    this.readSessionValue(SESSION_KEY_PERSIST_SESSION) === '1',
  );

  // Strictly in-memory only; never persisted to any Web Storage.
  readonly recoveryPassphrase = signal<string>('');

  readonly hasBackendUrl = computed(() => this.isValidHttpUrl(this.backendUrl()));
  readonly isConfigured = computed(
    () => this.hasBackendUrl() && this.apiKey().trim().length > 0,
  );
  readonly hasPassphrase = computed(() => this.recoveryPassphrase().length > 0);

  configure(options: {
    backendUrl: string;
    apiKey: string;
    deviceId?: string;
    persistInSessionStorage: boolean;
  }): { ok: boolean; error?: string } {
    const normalizedUrl = this.normalizeUrl(options.backendUrl);
    if (!this.isValidHttpUrl(normalizedUrl)) {
      return {
        ok: false,
        error: 'Inserisci un URL backend valido (http:// o https://, es. http://localhost:5000).',
      };
    }

    const trimmedKey = options.apiKey.trim();
    const trimmedDevice = (options.deviceId ?? '').trim();

    this.backendUrl.set(normalizedUrl);
    this.apiKey.set(trimmedKey);
    this.deviceId.set(trimmedDevice);
    this.persistInSessionStorage.set(options.persistInSessionStorage);

    if (options.persistInSessionStorage) {
      this.writeSessionValue(SESSION_KEY_PERSIST_SESSION, '1');
      this.writeSessionValue(SESSION_KEY_BACKEND_URL, normalizedUrl);
      this.writeSessionValue(SESSION_KEY_API_KEY, trimmedKey);
      this.writeSessionValue(SESSION_KEY_DEVICE_ID, trimmedDevice);
    } else {
      this.clearSessionStorageOnly();
    }

    return { ok: true };
  }

  setRecoveryPassphrase(passphrase: string): void {
    this.recoveryPassphrase.set(passphrase);
  }

  clearRecoveryPassphrase(): void {
    this.recoveryPassphrase.set('');
  }

  clearAll(): void {
    this.backendUrl.set('');
    this.apiKey.set('');
    this.deviceId.set('');
    this.recoveryPassphrase.set('');
    this.persistInSessionStorage.set(false);
    this.clearSessionStorageOnly();
  }

  normalizeUrl(raw: string): string {
    return raw.trim().replace(/\/+$/, '');
  }

  isValidHttpUrl(raw: string): boolean {
    if (!raw) {
      return false;
    }

    try {
      const parsed = new URL(raw);
      return parsed.protocol === 'http:' || parsed.protocol === 'https:';
    } catch {
      return false;
    }
  }

  private readSessionValue(key: string): string | null {
    try {
      return typeof sessionStorage !== 'undefined' ? sessionStorage.getItem(key) : null;
    } catch {
      return null;
    }
  }

  private writeSessionValue(key: string, value: string): void {
    try {
      if (typeof sessionStorage !== 'undefined') {
        sessionStorage.setItem(key, value);
      }
    } catch {
      // Ignore storage quota/privacy mode errors; memory state remains active.
    }
  }

  private clearSessionStorageOnly(): void {
    try {
      if (typeof sessionStorage !== 'undefined') {
        sessionStorage.removeItem(SESSION_KEY_BACKEND_URL);
        sessionStorage.removeItem(SESSION_KEY_API_KEY);
        sessionStorage.removeItem(SESSION_KEY_DEVICE_ID);
        sessionStorage.removeItem(SESSION_KEY_PERSIST_SESSION);
      }
    } catch {
      // Ignore storage errors.
    }
  }
}

