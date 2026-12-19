import { HttpClient, HttpErrorResponse, HttpHeaders, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import {
  ApiErrorResponse,
  BackendAuditEntryDto,
  DevicePowerStatusDto,
  EncryptedReportMetadataDto,
  EncryptedReportRecordDto,
  GeminiLiveTokenDto,
  HealthResponseDto,
  NormalizedApiError,
  Pc2KillSwitchResponseDto,
  Pc2OverviewDto,
  Pc2ScreenFrameResponseDto,
  Pc2ScreenStatusDto,
  RemoteChannelStatusDto,
  RemoteCommandRecordDto,
} from '../models/backend.models';
import { SessionConfigService } from './session-config.service';

export const API_KEY_HEADER = 'X-Api-Key';

/**
 * Typed HTTP client for Grail.Backend (Task 12).
 * Always transmits the API key in the X-Api-Key header (never in query strings)
 * and normalizes 401/403/429/CORS/network errors into clear user-facing messages.
 */
@Injectable({ providedIn: 'root' })
export class BackendApiService {
  private readonly http = inject(HttpClient);
  private readonly session = inject(SessionConfigService);

  async getHealth(): Promise<HealthResponseDto> {
    const baseUrl = this.requireBackendUrl();
    try {
      return await firstValueFrom(this.http.get<HealthResponseDto>(`${baseUrl}/health`));
    } catch (err) {
      throw await this.diagnoseIfNetworkError(err, baseUrl);
    }
  }

  /**
   * Task 62: il browser collassa CORS, server spento e URL sbagliato nello
   * stesso status 0. Una sonda `no-cors` su /health li separa: se risponde
   * (risposta opaca) il backend è vivo ma l'origine non è autorizzata
   * (CORS); se fallisce anche lei, il backend è irraggiungibile (URL
   * sbagliato, server spento o rete assente). Nessuna chiave nella sonda.
   */
  async diagnoseIfNetworkError(err: unknown, baseUrl: string): Promise<NormalizedApiError> {
    const normalized = this.normalizeError(err);
    if (normalized.status !== 0 || normalized.kind !== 'network') {
      return normalized;
    }
    const origin =
      typeof window !== 'undefined' && window.location?.origin ? window.location.origin : 'questa dashboard';
    try {
      const controller = typeof AbortController !== 'undefined' ? new AbortController() : null;
      const timer = controller ? setTimeout(() => controller.abort(), 6000) : null;
      try {
        await fetch(`${baseUrl.replace(/\/+$/, '')}/health`, {
          method: 'GET',
          mode: 'no-cors',
          cache: 'no-store',
          signal: controller?.signal,
        });
      } finally {
        if (timer) clearTimeout(timer);
      }
      return {
        kind: 'cors_blocked',
        status: 0,
        errorCode: 'cors_origin_not_allowed',
        message:
          `Il backend risponde, ma il browser blocca la dashboard: origine ${origin} non autorizzata (CORS). ` +
          'Aggiorna/redeploya il backend (le origini Cloudflare workers.dev/pages.dev sono autorizzate di default) ' +
          `oppure aggiungi ${origin} a GRAIL_BACKEND_CORS_ALLOWED_ORIGINS su Render. La chiave non c'entra: non è ancora stata controllata.`,
        retryAfterSeconds: null,
      };
    } catch {
      return {
        kind: 'backend_unreachable',
        status: 0,
        errorCode: 'backend_unreachable',
        message:
          `Backend irraggiungibile a ${baseUrl}: URL sbagliato, server spento/in avvio su Render o rete assente sul telefono. ` +
          `Controlla l'indirizzo del server e riprova tra poco; l'origine ${origin} e la chiave non sono ancora state controllate.`,
        retryAfterSeconds: null,
      };
    }
  }

  async listReports(limit = 30): Promise<EncryptedReportMetadataDto[]> {
    const baseUrl = this.requireBackendUrl();
    const headers = this.requireAuthHeaders();
    let params = new HttpParams().set('limit', String(limit));
    const deviceId = this.session.deviceId().trim();
    if (deviceId) {
      params = params.set('deviceId', deviceId);
    }

    try {
      return await firstValueFrom(
        this.http.get<EncryptedReportMetadataDto[]>(`${baseUrl}/api/reports`, {
          headers,
          params,
        }),
      );
    } catch (err) {
      throw this.normalizeError(err);
    }
  }

  async getLatestReport(): Promise<EncryptedReportRecordDto> {
    const baseUrl = this.requireBackendUrl();
    const headers = this.requireAuthHeaders();
    let params = new HttpParams();
    const deviceId = this.session.deviceId().trim();
    if (deviceId) {
      params = params.set('deviceId', deviceId);
    }

    try {
      return await firstValueFrom(
        this.http.get<EncryptedReportRecordDto>(`${baseUrl}/api/reports/latest`, {
          headers,
          params,
        }),
      );
    } catch (err) {
      throw this.normalizeError(err);
    }
  }

  async getReportById(id: string): Promise<EncryptedReportRecordDto> {
    const baseUrl = this.requireBackendUrl();
    const headers = this.requireAuthHeaders();
    const encodedId = encodeURIComponent(id.trim());

    try {
      return await firstValueFrom(
        this.http.get<EncryptedReportRecordDto>(`${baseUrl}/api/reports/${encodedId}`, {
          headers,
        }),
      );
    } catch (err) {
      throw this.normalizeError(err);
    }
  }

  async getDeviceStatus(): Promise<DevicePowerStatusDto> {
    const baseUrl = this.requireBackendUrl();
    const headers = this.requireAuthHeaders();
    let params = new HttpParams();
    const deviceId = this.session.deviceId().trim();
    if (deviceId) {
      params = params.set('deviceId', deviceId);
    }

    try {
      return await firstValueFrom(
        this.http.get<DevicePowerStatusDto>(`${baseUrl}/api/device-status`, {
          headers,
          params,
        }),
      );
    } catch (err) {
      throw this.normalizeError(err);
    }
  }

  async getRemoteStatus(limit = 15): Promise<RemoteChannelStatusDto> {
    const baseUrl = this.requireBackendUrl();
    const headers = this.requireAuthHeaders();
    let params = new HttpParams().set('limit', String(limit));
    const deviceId = this.session.deviceId().trim();
    if (deviceId) {
      params = params.set('deviceId', deviceId);
    }

    try {
      return await firstValueFrom(
        this.http.get<RemoteChannelStatusDto>(`${baseUrl}/api/remote/status`, {
          headers,
          params,
        }),
      );
    } catch (err) {
      throw this.normalizeError(err);
    }
  }

  async getPc2Overview(limit = 20): Promise<Pc2OverviewDto> {
    const headers = this.requireAuthHeaders();
    let params = new HttpParams().set('limit', String(limit));
    const deviceId = this.session.deviceId().trim();
    if (deviceId) {
      params = params.set('deviceId', deviceId);
    }

    return this.executePc2<Pc2OverviewDto>((baseUrl) =>
      firstValueFrom(
        this.http.get<Pc2OverviewDto>(`${baseUrl}/api/pc2/overview`, {
          headers,
          params,
        }),
      ),
    );
  }

  async setPc2ScreenLease(active: boolean, leaseSeconds = 45): Promise<Pc2ScreenStatusDto> {
    const headers = this.requireAuthHeaders();
    const deviceId = this.session.deviceId().trim() || null;

    return this.executePc2<Pc2ScreenStatusDto>((baseUrl) =>
      firstValueFrom(
        this.http.post<Pc2ScreenStatusDto>(
          `${baseUrl}/api/pc2/screen/lease`,
          { device_id: deviceId, active, lease_seconds: leaseSeconds },
          { headers },
        ),
      ), false,
    );
  }

  async getPc2ScreenFrame(): Promise<Pc2ScreenFrameResponseDto> {
    const headers = this.requireAuthHeaders();
    let params = new HttpParams();
    const deviceId = this.session.deviceId().trim();
    if (deviceId) {
      params = params.set('deviceId', deviceId);
    }

    return this.executePc2<Pc2ScreenFrameResponseDto>((baseUrl) =>
      firstValueFrom(
        this.http.get<Pc2ScreenFrameResponseDto>(`${baseUrl}/api/pc2/screen/frame`, {
          headers,
          params,
        }),
      ), false,
    );
  }

  async sendPc2Chat(message: string, waitSeconds = 20): Promise<RemoteCommandRecordDto> {
    const headers = this.requireAuthHeaders();
    const deviceId = this.session.deviceId().trim() || null;

    return this.executePc2<RemoteCommandRecordDto>((baseUrl) =>
      firstValueFrom(
        this.http.post<RemoteCommandRecordDto>(
          `${baseUrl}/api/pc2/chat`,
          { device_id: deviceId, message, wait_seconds: waitSeconds },
          { headers },
        ),
      ),
    );
  }

  async sendPc2Command(
    toolName: string,
    args: Record<string, unknown> = {},
    dashboardConfirmed = false,
    waitSeconds = 15,
  ): Promise<RemoteCommandRecordDto> {
    const headers = this.requireAuthHeaders();
    const deviceId = this.session.deviceId().trim() || null;

    return this.executePc2<RemoteCommandRecordDto>((baseUrl) =>
      firstValueFrom(
        this.http.post<RemoteCommandRecordDto>(
          `${baseUrl}/api/pc2/commands`,
          {
            device_id: deviceId,
            tool_name: toolName,
            arguments: args,
            dashboard_confirmed: dashboardConfirmed,
            wait_seconds: waitSeconds,
          },
          { headers },
        ),
      ), false,
    );
  }

  /**
   * Task 65: chiede al backend Render un token effimero Gemini Live.
   * Solo strada cloud (il servizio Tailscale sul PC non conia token e non
   * ha la chiave Gemini): nessuna duplicazione Render/Tailscale. La chiave
   * dashboard viaggia in header come sempre, mai in URL.
   */
  async createGeminiLiveToken(): Promise<GeminiLiveTokenDto> {
    const baseUrl = this.requireBackendUrl();
    const headers = this.requireAuthHeaders();
    try {
      return await firstValueFrom(
        this.http.post<GeminiLiveTokenDto>(`${baseUrl}/api/pc2/gemini-live/token`, {}, { headers }),
      );
    } catch (err) {
      const normalized = this.normalizeError(err);
      // Motivi voce dichiarati dal backend (chiave mancante, quota, rete):
      // il messaggio del server contiene già il passo da fare, non generico.
      const body = err instanceof HttpErrorResponse ? this.extractApiErrorBody(err.error) : null;
      if (body?.message && body.error.startsWith('gemini_')) {
        throw { ...normalized, errorCode: body.error, message: body.message } as NormalizedApiError;
      }
      throw normalized;
    }
  }

  async engagePc2KillSwitch(reason = 'Stop emergenza dalla Dashboard PC2'): Promise<Pc2KillSwitchResponseDto> {
    const headers = this.requireAuthHeaders();
    const deviceId = this.session.deviceId().trim() || null;

    return this.executePc2<Pc2KillSwitchResponseDto>((baseUrl) =>
      firstValueFrom(
        this.http.post<Pc2KillSwitchResponseDto>(
          `${baseUrl}/api/pc2/killswitch`,
          { device_id: deviceId, reason },
          { headers },
        ),
      ),
    );
  }

  /**
   * Dati/comandi: diretto Tailscale prima, fallback Render dichiarato. Schermo: diretto-solo.
   * On any direct failure (network/CORS/timeout or HTTP error from the direct
   * service) it falls back to the Render cloud URL, declaring the real reason
   * in session.directRouteError so the UI never stays encrypted in silence.
   */
  private async executePc2<T>(call: (baseUrl: string) => Promise<T>, allowCloudFallback = true): Promise<T> {
    const directUrl = this.session.directBackendUrl().trim();
    const cloudUrl = this.session.backendUrl().trim();

    if (
      directUrl &&
      this.session.isValidHttpUrl(directUrl)
    ) {
      try {
        // Solo le letture con fallback dichiarato hanno il probe a 6s.
        // Chat/comandi/schermo non vengono mai rieseguiti su un'altra strada:
        // un timeout ambiguo duplicherebbe l'azione sul PC.
        const result = allowCloudFallback
          ? await Promise.race([
              call(directUrl),
              new Promise<never>((_, reject) =>
                setTimeout(() => reject(new HttpErrorResponse({ status: 0 })), 6000),
              ),
            ])
          : await call(directUrl);
        this.session.setActiveRoute('direct', false);
        return result;
      } catch (err) {
        if (!allowCloudFallback) {
          // Schermo/chat/comandi: mai rieseguire su Render dopo un tentativo diretto.
          const status = err instanceof HttpErrorResponse ? err.status : 0;
          this.session.setActiveRoute('none', false,
            status === 0
              ? 'indirizzo HTTPS Tailscale irraggiungibile dal browser (Serve non attivo, certificati HTTPS Tailscale spenti, o dispositivo fuori tailnet)'
              : `risposta HTTP ${status} dal servizio diretto`);
          throw this.normalizeError(err);
        }
        if (!cloudUrl || !this.session.isValidHttpUrl(cloudUrl)) {
          throw this.normalizeError(err);
        }
        // Fallback dichiarato a Render con motivo reale, non generico:
        // anche un HTTP 401/403/404/503 dal servizio diretto (chiave diversa,
        // rete non tailnet, endpoint assente) deve dichiararsi e ripiegare,
        // mai bloccare la dashboard né restare cifrato in silenzio.
        const status = err instanceof HttpErrorResponse ? err.status : 0;
        const body = err instanceof HttpErrorResponse ? this.extractApiErrorBody(err.error) : null;
        const detail = body?.message ? `: ${body.message}` : '';
        this.session.setActiveRoute('cloud', true,
          status === 0
            ? 'indirizzo HTTPS Tailscale irraggiungibile dal browser (Serve non attivo, certificati HTTPS Tailscale spenti, o dispositivo fuori tailnet)'
            : `risposta HTTP ${status} dal servizio diretto${detail}`);
      }
    }

    if (!allowCloudFallback) {
      throw {
        kind: 'network',
        status: 0,
        errorCode: 'tailscale_direct_required',
        message: 'Proiezione schermo solo via Tailscale diretto: inserisci l\'indirizzo Tailscale e attiva il servizio diretto in Grail, oppure usa RustDesk da telefono.',
        retryAfterSeconds: null,
      } as NormalizedApiError;
    }

    const baseUrl = this.requireBackendUrl();
    try {
      const result = await call(baseUrl);
      // Non cancellare il motivo del fallback appena dichiarato: prima il
      // successo cloud azzerava directRouteError e la dashboard diceva
      // «motivo non segnalato» anche quando il motivo era noto.
      const fallback = !!directUrl;
      this.session.setActiveRoute(
        'cloud',
        fallback,
        fallback ? this.session.directRouteError() : '',
      );
      return result;
    } catch (err) {
      throw await this.diagnoseIfNetworkError(err, baseUrl);
    }
  }

  async getAuditEntries(limit = 100): Promise<BackendAuditEntryDto[]> {
    const baseUrl = this.requireBackendUrl();
    const headers = this.requireAuthHeaders();
    const params = new HttpParams().set('limit', String(limit));

    try {
      return await firstValueFrom(
        this.http.get<BackendAuditEntryDto[]>(`${baseUrl}/api/audit`, {
          headers,
          params,
        }),
      );
    } catch (err) {
      throw this.normalizeError(err);
    }
  }

  normalizeError(err: unknown): NormalizedApiError {
    if (this.isNormalizedApiError(err)) {
      return err;
    }

    if (!(err instanceof HttpErrorResponse)) {
      return {
        kind: 'unknown',
        status: 0,
        errorCode: 'unexpected_error',
        message: 'Errore imprevisto durante la chiamata al backend.',
        retryAfterSeconds: null,
      };
    }

    const body = this.extractApiErrorBody(err.error);
    const errorCode = body?.error ?? `http_${err.status}`;

    if (err.status === 0) {
      return {
        kind: 'network',
        status: 0,
        errorCode: 'network_or_cors',
        message:
          'Impossibile raggiungere il backend dal browser (CORS, server spento o URL sbagliato: il browser non li distingue). ' +
          'Premi Connetti per la diagnosi precisa; se usi un dominio personalizzato aggiungi l\'origine della dashboard a GRAIL_BACKEND_CORS_ALLOWED_ORIGINS.',
        retryAfterSeconds: null,
      };
    }

    if (err.status === 401) {
      if (errorCode === 'api_key_revoked') {
        return {
          kind: 'auth_revoked',
          status: 401,
          errorCode,
          message:
            'API key revocata (401). Genera o inserisci una nuova chiave client attiva nel pannello Connessione.',
          retryAfterSeconds: null,
        };
      }

      if (errorCode === 'api_key_missing') {
        return {
          kind: 'auth_missing',
          status: 401,
          errorCode,
          message: 'Header X-Api-Key mancante (401). Inserisci la API key client per continuare.',
          retryAfterSeconds: null,
        };
      }

      return {
        kind: 'auth_invalid',
        status: 401,
        errorCode,
        message:
          'Autenticazione rifiutata (401): API key non valida o backend configurato senza chiavi.',
        retryAfterSeconds: null,
      };
    }

    if (err.status === 403) {
      return {
        kind: 'forbidden',
        status: 403,
        errorCode,
        message:
          'Accesso negato (403): questa operazione richiede una chiave con ruolo "client" (non "agentlink").',
        retryAfterSeconds: null,
      };
    }

    if (err.status === 429) {
      const retryHeader = err.headers?.get('Retry-After');
      const retrySeconds = retryHeader ? Number.parseInt(retryHeader, 10) : Number.NaN;
      const validRetry = Number.isFinite(retrySeconds) && retrySeconds > 0 ? retrySeconds : null;

      return {
        kind: 'rate_limited',
        status: 429,
        errorCode: body?.error ?? 'rate_limited',
        message: validRetry
          ? `Limite richieste superato (429 Too Many Requests). Attendi ${validRetry} secondi prima di riprovare.`
          : 'Limite richieste superato (429 Too Many Requests). Attendi qualche secondo prima di riprovare.',
        retryAfterSeconds: validRetry,
      };
    }

    if (err.status === 404) {
      return {
        kind: 'not_found',
        status: 404,
        errorCode,
        message: body?.message || 'Risorsa non trovata sul backend (404).',
        retryAfterSeconds: null,
      };
    }

    if (err.status >= 500) {
      return {
        kind: 'server',
        status: err.status,
        errorCode,
        message: `Errore interno del backend (${err.status}). Riprova tra poco o verifica /health.`,
        retryAfterSeconds: null,
      };
    }

    return {
      kind: 'unknown',
      status: err.status,
      errorCode,
      message: body?.message || `Richiesta rifiutata dal backend (HTTP ${err.status}).`,
      retryAfterSeconds: null,
    };
  }

  private requireBackendUrl(): string {
    const url = this.session.normalizeUrl(this.session.backendUrl());
    if (!this.session.isValidHttpUrl(url)) {
      const error: NormalizedApiError = {
        kind: 'not_configured',
        status: 0,
        errorCode: 'backend_url_missing',
        message: 'Configura l\'URL del backend nella barra di connessione in alto.',
        retryAfterSeconds: null,
      };
      throw error;
    }

    return url;
  }

  private requireAuthHeaders(): HttpHeaders {
    const key = this.session.apiKey().trim();
    if (!key) {
      const error: NormalizedApiError = {
        kind: 'auth_missing',
        status: 401,
        errorCode: 'api_key_missing',
        message: 'Inserisci la API key client (ruolo client) nella barra di connessione.',
        retryAfterSeconds: null,
      };
      throw error;
    }

    return new HttpHeaders({
      [API_KEY_HEADER]: key,
    });
  }

  private extractApiErrorBody(raw: unknown): ApiErrorResponse | null {
    if (raw && typeof raw === 'object' && 'error' in raw) {
      const candidate = raw as Partial<ApiErrorResponse>;
      return {
        error: typeof candidate.error === 'string' ? candidate.error : 'unknown',
        message: typeof candidate.message === 'string' ? candidate.message : '',
      };
    }

    return null;
  }

  private isNormalizedApiError(err: unknown): err is NormalizedApiError {
    return (
      typeof err === 'object' &&
      err !== null &&
      'kind' in err &&
      'status' in err &&
      'errorCode' in err &&
      'message' in err
    );
  }
}

