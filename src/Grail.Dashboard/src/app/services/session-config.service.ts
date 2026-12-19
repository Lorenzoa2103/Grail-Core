import { Injectable, computed, signal } from '@angular/core';

const SESSION_KEY_BACKEND_URL = 'grail_dashboard_backend_url';
const SESSION_KEY_DIRECT_URL = 'grail_dashboard_direct_backend_url';
const SESSION_KEY_API_KEY = 'grail_dashboard_api_key';
const SESSION_KEY_DEVICE_ID = 'grail_dashboard_device_id';
const SESSION_KEY_PERSIST_SESSION = 'grail_dashboard_persist_session';

/** Completa un indirizzo Tailscale copiato senza schema (es. mio-pc.tailXXXX.ts.net). */
export function normalizeDirectBackendUrl(raw: string): string {
  const trimmed = raw.trim().replace(/\/+$/, '');
  if (!trimmed) return '';
  const withScheme = /^https?:\/\//i.test(trimmed)
    ? trimmed
    : trimmed.startsWith('//')
      ? `https:${trimmed}`
      : `https://${trimmed}`;
  try {
    const parsed = new URL(withScheme);
    // Il servizio locale Grail ascolta in HTTP sulla 18470, ma la dashboard
    // HTTPS non può chiamarlo (mixed content): l'app lo espone in HTTPS con
    // `tailscale serve` sul nome MagicDNS senza porta. Quindi un indirizzo
    // *.ts.net senza porta o con la vecchia 18470 diventa https://nome.
    if (parsed.hostname.toLowerCase().endsWith('.ts.net')) {
      if (!parsed.port || parsed.port === '18470') {
        return `https://${parsed.hostname.toLowerCase()}`;
      }
      return `https://${parsed.hostname.toLowerCase()}:${parsed.port}`;
    }
  } catch {
    return withScheme;
  }
  return withScheme;
}

const LOCAL_DEFAULT_BACKEND_URL = 'http://localhost:5080';
const FORBIDDEN_URL_SECRET_PARAMS = [
  'api_key',
  'apikey',
  'x-api-key',
  'key',
  'token',
  'passphrase',
  'secret',
];

export interface RuntimeDashboardConfig {
  defaultBackendUrl?: string;
}

export interface LaunchPrefillResult {
  applied: string[];
  keptExisting: string[];
  warnings: string[];
}

/**
 * Runtime-only connection and credential state.
 * - Never embeds secrets in the bundle or reads credentials from URL/GET parameters.
 * - Pre-fills the non-secret backend URL from /runtime-config.json (Cloudflare Pages)
 *   or loopback default (http://localhost:5080) when running locally.
 * - API key is entered once and remembered in sessionStorage by default (cleared on tab close
 *   or Disconnect), never in localStorage.
 * - Recovery passphrase is kept strictly in memory only (never even sessionStorage).
 */
@Injectable({ providedIn: 'root' })
export class SessionConfigService {
  readonly defaultBackendUrl = signal<string>('');
  readonly backendUrl = signal<string>(this.readSessionValue(SESSION_KEY_BACKEND_URL) ?? '');
  readonly directBackendUrl = signal<string>(normalizeDirectBackendUrl(this.readSessionValue(SESSION_KEY_DIRECT_URL) ?? ''));
  readonly routeFallbackUsed = signal<boolean>(false);
  readonly directRouteError = signal<string>('');
  readonly activeRoute = signal<'direct' | 'cloud' | 'none'>('none');
  readonly apiKey = signal<string>(this.readSessionValue(SESSION_KEY_API_KEY) ?? '');
  readonly deviceId = signal<string>(this.readSessionValue(SESSION_KEY_DEVICE_ID) ?? '');
  readonly persistInSessionStorage = signal<boolean>(
    this.readSessionValue(SESSION_KEY_PERSIST_SESSION) !== '0',
  );
  /** Esito del prefill da "Apri dashboard" (Task 63), da dichiarare in UI. */
  readonly launchPrefill = signal<LaunchPrefillResult | null>(null);

  // Strictly in-memory only; never persisted to any Web Storage.
  readonly recoveryPassphrase = signal<string>('');

  readonly hasBackendUrl = computed(() => this.isValidHttpUrl(this.backendUrl()));
  readonly hasDirectBackendUrl = computed(() => this.isValidHttpUrl(this.directBackendUrl()));
  readonly isConfigured = computed(
    () => (this.hasBackendUrl() || this.hasDirectBackendUrl()) && this.apiKey().trim().length > 0,
  );
  readonly hasPassphrase = computed(() => this.recoveryPassphrase().length > 0);

  async loadRuntimeConfig(
    fetcher: typeof fetch | null = typeof fetch !== 'undefined' ? fetch.bind(globalThis) : null,
  ): Promise<void> {
    let resolvedDefault = '';

    if (fetcher) {
      try {
        const response = await fetcher('/runtime-config.json', { cache: 'no-store' });
        if (response.ok) {
          const parsed = (await response.json()) as RuntimeDashboardConfig | null;
          const candidate = this.normalizeOriginOnly(parsed?.defaultBackendUrl ?? '');
          if (candidate) {
            resolvedDefault = candidate;
          }
        }
      } catch {
        // Non-fatal: runtime-config.json may be absent in unit tests or custom static setups.
      }
    }

    if (!resolvedDefault && this.isLocalLoopbackHost()) {
      resolvedDefault = LOCAL_DEFAULT_BACKEND_URL;
    }

    if (resolvedDefault) {
      this.applyDefaultBackendUrl(resolvedDefault);
    }
  }

  applyDefaultBackendUrl(rawUrl: string): void {
    const normalized = this.normalizeOriginOnly(rawUrl);
    if (!normalized) {
      return;
    }

    this.defaultBackendUrl.set(normalized);
    if (!this.backendUrl().trim()) {
      this.backendUrl.set(normalized);
    }
  }

  /**
   * Task 63: prefill da "Apri dashboard" in Grail. Nel frammento (#...)
   * viaggiano solo dati non segreti (backend, indirizzo Tailscale diretto o
   * nome MagicDNS, nome PC); eventuali parametri segreti vengono ignorati
   * e rimossi. I valori già salvati/modificati non vengono sovrascritti in
   * silenzio: restano e l'esito lo dichiara. Il frammento viene sempre
   * ripulito dalla barra degli indirizzi dopo la lettura.
   */
  applyLaunchPrefillFromUrl(
    loc: Location | null = typeof window !== 'undefined' ? window.location : null,
  ): LaunchPrefillResult | null {
    if (!loc) return null;
    const hashParams = new URLSearchParams((loc.hash ?? '').replace(/^#\/?/, ''));
    const queryParams = new URLSearchParams(loc.search ?? '');
    const get = (name: string) => hashParams.get(name) ?? queryParams.get(name);
    const backendRaw = get('grail_backend_url');
    const directRaw = get('grail_direct_url');
    const dnsRaw = get('grail_tailscale_dns');
    const deviceRaw = get('grail_device_id');
    if (!backendRaw && !directRaw && !dnsRaw && !deviceRaw) {
      return null;
    }

    const result: LaunchPrefillResult = { applied: [], keptExisting: [], warnings: [] };
    const applyField = (
      label: string,
      candidate: string,
      current: string,
      set: (value: string) => void,
    ) => {
      if (!candidate) return;
      if (!current.trim()) {
        set(candidate);
        result.applied.push(label);
      } else if (current.trim() !== candidate) {
        result.keptExisting.push(label);
      }
    };

    const backend = backendRaw ? this.normalizeOriginOnly(backendRaw) : '';
    if (backendRaw && !backend) {
      result.warnings.push('indirizzo backend passato da Grail non valido, campo lasciato modificabile');
    }
    applyField('indirizzo server', backend, this.backendUrl(), (v) => {
      this.backendUrl.set(v);
      if (this.persistInSessionStorage()) this.writeSessionValue(SESSION_KEY_BACKEND_URL, v);
    });

    let direct = directRaw ? normalizeDirectBackendUrl(directRaw) : '';
    if (direct && !/^https:\/\/[^/]+\.ts\.net(:\d+)?$/i.test(direct)) {
      result.warnings.push('indirizzo Tailscale passato da Grail non valido, campo lasciato modificabile');
      direct = '';
    }
    if (!direct && dnsRaw) {
      const dns = dnsRaw.trim().toLowerCase().replace(/\.$/, '');
      if (/^[a-z0-9-]+(\.[a-z0-9-]+)*\.ts\.net$/.test(dns)) {
        direct = `https://${dns}`;
        result.warnings.push(
          'nome Tailscale precompilato, ma il ponte HTTPS sul PC non risulta ancora pronto: in Grail premi "Verifica Tailscale e dashboard" (MagicDNS e certificati HTTPS), poi riapri la dashboard',
        );
      } else {
        result.warnings.push('nome Tailscale passato da Grail non valido, campo lasciato modificabile');
      }
    }
    applyField('indirizzo Tailscale diretto', direct, this.directBackendUrl(), (v) => {
      this.directBackendUrl.set(v);
      if (this.persistInSessionStorage()) this.writeSessionValue(SESSION_KEY_DIRECT_URL, v);
    });

    const device = (deviceRaw ?? '').trim();
    if (device && /^[A-Za-z0-9._-]{1,64}$/.test(device)) {
      applyField('nome PC', device, this.deviceId(), (v) => {
        this.deviceId.set(v);
        if (this.persistInSessionStorage()) this.writeSessionValue(SESSION_KEY_DEVICE_ID, v);
      });
    } else if (device) {
      result.warnings.push('nome PC passato da Grail non valido, campo lasciato modificabile');
    }

    // Ripulisci URL: via frammento/query di prefill (e qualsiasi segreto).
    try {
      if (typeof window !== 'undefined' && window.history?.replaceState) {
        window.history.replaceState(null, '', loc.pathname || '/');
      }
    } catch {
      // Ignore history API restrictions in synthetic test environments.
    }
    this.launchPrefill.set(result);
    return result;
  }

  /**
   * Detects and strips any accidental secret parameters from the browser URL
   * (query string or hash). Never imports credentials from GET/URL.
   */
  stripForbiddenUrlSecrets(loc: Location | null = typeof window !== 'undefined' ? window.location : null): boolean {
    if (!loc) {
      return false;
    }

    const combined = `${loc.search ?? ''}&${(loc.hash ?? '').replace(/^#/, '')}`.toLowerCase();
    if (!combined || combined === '&') {
      return false;
    }

    const hasForbidden = FORBIDDEN_URL_SECRET_PARAMS.some(
      (param) =>
        combined.includes(`${param}=`) ||
        combined.includes(`?${param}`) ||
        combined.includes(`&${param}`),
    );

    if (hasForbidden) {
      try {
        if (typeof window !== 'undefined' && window.history?.replaceState) {
          window.history.replaceState(null, '', loc.pathname || '/');
        }
      } catch {
        // Ignore history API restrictions in synthetic test environments.
      }
      return true;
    }

    return false;
  }

  configure(options: {
    backendUrl: string;
    directBackendUrl?: string;
    apiKey: string;
    deviceId?: string;
    persistInSessionStorage: boolean;
  }): { ok: boolean; error?: string } {
    const normalizedUrl = this.normalizeUrl(options.backendUrl);
    if (!this.isValidHttpUrl(normalizedUrl)) {
      return {
        ok: false,
        error: 'Inserisci un URL backend valido (http:// o https://, senza credenziali o parametri query).',
      };
    }

    const normalizedDirect = normalizeDirectBackendUrl(options.directBackendUrl ?? '');
    if (normalizedDirect && !this.isValidHttpUrl(normalizedDirect)) {
      return {
        ok: false,
        error: 'Inserisci un indirizzo Tailscale valido (anche senza https://, senza credenziali o parametri query).',
      };
    }

    const trimmedKey = options.apiKey.trim();
    const trimmedDevice = (options.deviceId ?? '').trim();

    this.backendUrl.set(normalizedUrl);
    this.directBackendUrl.set(normalizedDirect);
    this.activeRoute.set('none');
    this.apiKey.set(trimmedKey);
    this.deviceId.set(trimmedDevice);
    this.persistInSessionStorage.set(options.persistInSessionStorage);

    if (options.persistInSessionStorage) {
      this.writeSessionValue(SESSION_KEY_PERSIST_SESSION, '1');
      this.writeSessionValue(SESSION_KEY_BACKEND_URL, normalizedUrl);
      if (normalizedDirect) {
        this.writeSessionValue(SESSION_KEY_DIRECT_URL, normalizedDirect);
      } else {
        this.removeSessionValue(SESSION_KEY_DIRECT_URL);
      }
      this.writeSessionValue(SESSION_KEY_API_KEY, trimmedKey);
      this.writeSessionValue(SESSION_KEY_DEVICE_ID, trimmedDevice);
    } else {
      this.clearSessionStorageOnly();
      this.writeSessionValue(SESSION_KEY_PERSIST_SESSION, '0');
    }

    return { ok: true };
  }

  /** Adotta l'indirizzo HTTPS Tailscale segnalato dal PC, se manca o è lo stesso host senza porta. */
  adoptDirectBackendUrl(raw: string): void {
    const candidate = normalizeDirectBackendUrl(raw ?? '');
    if (!candidate || !this.isValidHttpUrl(candidate) || !candidate.startsWith('https://')) return;
    const current = this.directBackendUrl().trim();
    if (current === candidate) return;
    try {
      const candHost = new URL(candidate).hostname.toLowerCase();
      if (!candHost.endsWith('.ts.net')) return;
      if (current && new URL(current).hostname.toLowerCase() !== candHost) return;
    } catch {
      return;
    }
    this.directBackendUrl.set(candidate);
    if (this.persistInSessionStorage()) {
      this.writeSessionValue(SESSION_KEY_DIRECT_URL, candidate);
    }
  }

  setActiveRoute(route: 'direct' | 'cloud' | 'none', fallbackUsed = false, directError = ''): void {
    this.activeRoute.set(route);
    this.routeFallbackUsed.set(fallbackUsed);
    this.directRouteError.set(route === 'direct' ? '' : directError);
  }

  setRecoveryPassphrase(passphrase: string): void {
    this.recoveryPassphrase.set(passphrase);
  }

  clearRecoveryPassphrase(): void {
    this.recoveryPassphrase.set('');
  }

  clearAll(): void {
    this.backendUrl.set(this.defaultBackendUrl());
    this.directBackendUrl.set('');
    this.activeRoute.set('none');
    this.routeFallbackUsed.set(false);
    this.apiKey.set('');
    this.deviceId.set('');
    this.recoveryPassphrase.set('');
    this.persistInSessionStorage.set(true);
    this.clearSessionStorageOnly();
  }

  normalizeUrl(raw: string): string {
    return raw.trim().replace(/\/+$/, '');
  }

  normalizeOriginOnly(raw: string): string {
    const trimmed = raw.trim();
    if (!trimmed || trimmed.includes('*')) {
      return '';
    }

    try {
      const parsed = new URL(trimmed);
      if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') {
        return '';
      }
      if (parsed.username || parsed.password || parsed.search || parsed.hash) {
        return '';
      }
      if (parsed.pathname && parsed.pathname !== '/') {
        return '';
      }
      return parsed.origin;
    } catch {
      return '';
    }
  }

  isValidHttpUrl(raw: string): boolean {
    if (!raw) {
      return false;
    }

    try {
      const parsed = new URL(raw);
      if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') {
        return false;
      }
      if (parsed.username || parsed.password || parsed.search || parsed.hash) {
        return false;
      }
      return true;
    } catch {
      return false;
    }
  }

  private isLocalLoopbackHost(): boolean {
    try {
      const host = typeof window !== 'undefined' ? window.location?.hostname : '';
      return host === 'localhost' || host === '127.0.0.1';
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

  private removeSessionValue(key: string): void {
    try {
      if (typeof sessionStorage !== 'undefined') {
        sessionStorage.removeItem(key);
      }
    } catch {
      // Ignore storage errors.
    }
  }

  private clearSessionStorageOnly(): void {
    try {
      if (typeof sessionStorage !== 'undefined') {
        sessionStorage.removeItem(SESSION_KEY_BACKEND_URL);
        sessionStorage.removeItem(SESSION_KEY_DIRECT_URL);
        sessionStorage.removeItem(SESSION_KEY_API_KEY);
        sessionStorage.removeItem(SESSION_KEY_DEVICE_ID);
        sessionStorage.removeItem(SESSION_KEY_PERSIST_SESSION);
      }
    } catch {
      // Ignore storage errors.
    }
  }
}
