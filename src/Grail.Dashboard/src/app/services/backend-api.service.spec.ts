import { HttpHeaders, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { NormalizedApiError } from '../models/backend.models';
import { API_KEY_HEADER, BackendApiService } from './backend-api.service';
import { SessionConfigService } from './session-config.service';

describe('BackendApiService', () => {
  let api: BackendApiService;
  let session: SessionConfigService;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });

    api = TestBed.inject(BackendApiService);
    session = TestBed.inject(SessionConfigService);
    httpMock = TestBed.inject(HttpTestingController);

    session.configure({
      backendUrl: 'https://api.example.test',
      apiKey: 'test-client-secret-key',
      deviceId: 'workstation-1',
      persistInSessionStorage: false,
    });
  });

  afterEach(() => {
    httpMock.verify();
    sessionStorage.clear();
  });

  it('calls /health without X-Api-Key header', async () => {
    const promise = api.getHealth();
    const req = httpMock.expectOne('https://api.example.test/health');
    expect(req.request.method).toBe('GET');
    expect(req.request.headers.has(API_KEY_HEADER)).toBe(false);

    req.flush({
      status: 'healthy',
      service: 'Grail.Backend',
      version: '0.1.0',
      timestamp_utc: '2026-12-16T10:00:00Z',
    });

    const res = await promise;
    expect(res.status).toBe('healthy');
  });

  it('sends X-Api-Key strictly in header (never query string) for protected endpoints', async () => {
    const promise = api.listReports(10);
    const req = httpMock.expectOne(
      (r) => r.url === 'https://api.example.test/api/reports' && r.params.get('limit') === '10',
    );
    expect(req.request.headers.get(API_KEY_HEADER)).toBe('test-client-secret-key');
    expect(req.request.urlWithParams).not.toContain('test-client-secret-key');
    expect(req.request.params.has('api_key')).toBe(false);
    req.flush([]);

    const items = await promise;
    expect(items).toEqual([]);
  });

  it('maps 401 revoked key and 403 forbidden role into clear auth errors', async () => {
    const p401 = api.getAuditEntries(20);
    const req401 = httpMock.expectOne('https://api.example.test/api/audit?limit=20');
    req401.flush(
      { error: 'api_key_revoked', message: 'API key has been revoked.' },
      { status: 401, statusText: 'Unauthorized' },
    );

    await expect(p401).rejects.toMatchObject<Partial<NormalizedApiError>>({
      kind: 'auth_revoked',
      status: 401,
      errorCode: 'api_key_revoked',
    });

    const p403 = api.getLatestReport();
    const req403 = httpMock.expectOne(
      'https://api.example.test/api/reports/latest?deviceId=workstation-1',
    );
    req403.flush(
      { error: 'forbidden', message: 'Client role required.' },
      { status: 403, statusText: 'Forbidden' },
    );

    await expect(p403).rejects.toMatchObject<Partial<NormalizedApiError>>({
      kind: 'forbidden',
      status: 403,
      errorCode: 'forbidden',
    });
  });

  it('maps 429 rate limit with Retry-After header clearly', async () => {
    const p429 = api.listReports(5);
    const req429 = httpMock.expectOne(
      'https://api.example.test/api/reports?limit=5&deviceId=workstation-1',
    );
    req429.flush(
      { error: 'rate_limited', message: 'Too many requests.' },
      {
        status: 429,
        statusText: 'Too Many Requests',
        headers: new HttpHeaders({ 'Retry-After': '45' }),
      },
    );

    await expect(p429).rejects.toMatchObject<Partial<NormalizedApiError>>({
      kind: 'rate_limited',
      status: 429,
      retryAfterSeconds: 45,
    });
  });

  it('fetches device power status with X-Api-Key header and deviceId param', async () => {
    const promise = api.getDeviceStatus();
    const req = httpMock.expectOne(
      'https://api.example.test/api/device-status?deviceId=workstation-1',
    );
    expect(req.request.method).toBe('GET');
    expect(req.request.headers.get(API_KEY_HEADER)).toBe('test-client-secret-key');

    req.flush({
      device_id: 'workstation-1',
      state: 'online',
      last_contact_utc: '2026-12-17T09:00:00Z',
      last_power_event_utc: '2026-12-17T09:00:00Z',
      last_power_event_title: 'PC tornato online',
      last_power_event_source: 'agentlink_power_state',
      last_wake_request: null,
    });

    const res = await promise;
    expect(res.state).toBe('online');
    expect(res.device_id).toBe('workstation-1');
  });

  it('fetches remote AgentLink status and recent commands with X-Api-Key header', async () => {
    const promise = api.getRemoteStatus(10);
    const req = httpMock.expectOne(
      'https://api.example.test/api/remote/status?limit=10&deviceId=workstation-1',
    );
    expect(req.request.method).toBe('GET');
    expect(req.request.headers.get(API_KEY_HEADER)).toBe('test-client-secret-key');

    req.flush({
      device_id: 'workstation-1',
      connected: true,
      active_pollers: 1,
      last_poll_utc: '2026-12-17T16:30:00Z',
      last_command_utc: '2026-12-17T16:29:50Z',
      pending_commands: 0,
      recent_commands: [
        {
          id: 'cmd-1',
          device_id: 'workstation-1',
          tool_name: 'get_system_status',
          status: 'completed',
          whatsapp_confirmed: false,
          confirmation_tier: 'SafeNoConfirmation',
          policy_decision: 'Allowed',
          whatsapp_summary: 'OK (get_system_status): CPU 10%',
          dashboard_detail: 'CPU 10%, RAM 8 GB liberi',
          error_code: null,
          duration_ms: 42,
          created_utc: '2026-12-17T16:29:50Z',
          expires_utc: '2026-12-17T16:31:50Z',
          dispatched_utc: '2026-12-17T16:29:50Z',
          completed_utc: '2026-12-17T16:29:51Z',
        },
      ],
    });

    const res = await promise;
    expect(res.connected).toBe(true);
    expect(res.recent_commands.length).toBe(1);
    expect(res.recent_commands[0].tool_name).toBe('get_system_status');
  });

  it('calls PC2 chat and killswitch via Render; screen lease without direct address fails declared', async () => {
    const chatP = api.sendPc2Chat('Stato disco?', 15);
    const chatReq = httpMock.expectOne('https://api.example.test/api/pc2/chat');
    expect(chatReq.request.method).toBe('POST');
    expect(chatReq.request.headers.get(API_KEY_HEADER)).toBe('test-client-secret-key');
    expect(chatReq.request.body).toMatchObject({
      device_id: 'workstation-1',
      message: 'Stato disco?',
      wait_seconds: 15,
    });
    chatReq.flush({
      id: 'chat-1',
      device_id: 'workstation-1',
      tool_name: 'pc2_chat',
      status: 'completed',
      whatsapp_confirmed: false,
      confirmation_tier: 'SafeNoConfirmation',
      policy_decision: 'Allowed',
      whatsapp_summary: 'OK',
      dashboard_detail: 'Disco C libero 120 GB',
      error_code: null,
      duration_ms: 150,
      created_utc: '2026-12-17T17:55:00Z',
      expires_utc: '2026-12-17T17:58:00Z',
      dispatched_utc: '2026-12-17T17:55:00Z',
      completed_utc: '2026-12-17T17:55:01Z',
    });
    const chatRes = await chatP;
    expect(chatRes.dashboard_detail).toContain('120 GB');

    await expect(api.setPc2ScreenLease(true, 45)).rejects.toMatchObject({
      errorCode: 'tailscale_direct_required',
    });

    const ksP = api.engagePc2KillSwitch('Test');
    const ksReq = httpMock.expectOne('https://api.example.test/api/pc2/killswitch');
    expect(ksReq.request.headers.get(API_KEY_HEADER)).toBe('test-client-secret-key');
    ksReq.flush({
      device_id: 'workstation-1',
      kill_switch_requested: true,
      command: null,
      message: 'Stop emergenza attivato.',
    });
    expect((await ksP).kill_switch_requested).toBe(true);
  });

  it('screen lease is Tailscale-direct only: direct failure never calls Render', async () => {
    session.configure({
      backendUrl: 'https://api.example.test',
      directBackendUrl: 'https://my-pc.tail1234.ts.net',
      apiKey: 'test-client-secret-key',
      deviceId: 'workstation-1',
      persistInSessionStorage: false,
    });

    const leaseP = api.setPc2ScreenLease(false);
    const directReq = httpMock.expectOne('https://my-pc.tail1234.ts.net/api/pc2/screen/lease');
    directReq.error(new ProgressEvent('error'));
    await expect(leaseP).rejects.toBeTruthy();
    httpMock.expectNone('https://api.example.test/api/pc2/screen/lease');
    expect(session.directRouteError()).toContain('irraggiungibile');
  });

  it('chat direct failure is never retried via Render (no duplicate execution)', async () => {
    session.configure({
      backendUrl: 'https://api.example.test',
      directBackendUrl: 'https://my-pc.tail1234.ts.net',
      apiKey: 'test-client-secret-key',
      deviceId: 'workstation-1',
      persistInSessionStorage: false,
    });

    const chatP = api.sendPc2Chat('Sospendi', 15);
    const directReq = httpMock.expectOne('https://my-pc.tail1234.ts.net/api/pc2/chat');
    directReq.error(new ProgressEvent('error'));
    await expect(chatP).rejects.toBeTruthy();
    httpMock.expectNone('https://api.example.test/api/pc2/chat');
  });

  it('falls back declared also on HTTP error from the direct service, with real reason', async () => {
    session.configure({
      backendUrl: 'https://api.example.test',
      directBackendUrl: 'https://my-pc.tail1234.ts.net',
      apiKey: 'test-client-secret-key',
      deviceId: 'workstation-1',
      persistInSessionStorage: false,
    });

    const ovP = api.getPc2Overview(5);
    const directReq = httpMock.expectOne(
      'https://my-pc.tail1234.ts.net/api/pc2/overview?limit=5&deviceId=workstation-1',
    );
    directReq.flush(
      { error: 'forbidden_network', message: 'Accesso consentito solo dalla rete privata Tailscale.' },
      { status: 403, statusText: 'Forbidden' },
    );

    await Promise.resolve();
    await Promise.resolve();

    const cloudReq = httpMock.expectOne(
      'https://api.example.test/api/pc2/overview?limit=5&deviceId=workstation-1',
    );
    cloudReq.flush({
      device_id: 'workstation-1',
      server_utc: '2026-12-18T15:30:00Z',
      device_status: null,
      remote_status: {
        device_id: 'workstation-1',
        connected: true,
        active_pollers: 1,
        last_poll_utc: null,
        last_command_utc: null,
        pending_commands: 0,
        recent_commands: [],
      },
      telemetry: null,
      latest_report: null,
    });

    expect((await ovP).device_id).toBe('workstation-1');
    expect(session.activeRoute()).toBe('cloud');
    expect(session.routeFallbackUsed()).toBe(true);
    expect(session.directRouteError()).toContain('HTTP 403');
    expect(session.directRouteError()).toContain('rete privata Tailscale');
  });
  it('Task 62: separates CORS block from unreachable backend on status 0', async () => {
    const originalFetch = globalThis.fetch;
    try {
      // Backend vivo ma origine non autorizzata: sonda no-cors risponde opaca.
      globalThis.fetch = (async () => new Response(null, { status: 200 })) as typeof fetch;
      const corsErr = await api.diagnoseIfNetworkError(
        { kind: 'network', status: 0, errorCode: 'network_or_cors', message: 'x', retryAfterSeconds: null },
        'https://api.example.test',
      );
      expect(corsErr.kind).toBe('cors_blocked');
      expect(corsErr.message).toContain('CORS');

      // Backend spento/URL sbagliato: anche la sonda fallisce.
      globalThis.fetch = (async () => {
        throw new TypeError('Failed to fetch');
      }) as typeof fetch;
      const downErr = await api.diagnoseIfNetworkError(
        { kind: 'network', status: 0, errorCode: 'network_or_cors', message: 'x', retryAfterSeconds: null },
        'https://api.example.test',
      );
      expect(downErr.kind).toBe('backend_unreachable');
      expect(downErr.message).toContain('irraggiungibile');
    } finally {
      globalThis.fetch = originalFetch;
    }
  });


  it('mints Gemini Live token only via cloud backend, key in header, declared errors kept', async () => {
    const promise = api.createGeminiLiveToken();
    const req = httpMock.expectOne('https://api.example.test/api/pc2/gemini-live/token');
    expect(req.request.method).toBe('POST');
    expect(req.request.headers.get(API_KEY_HEADER)).toBe('test-client-secret-key');
    expect(req.request.urlWithParams).not.toContain('test-client-secret-key');
    req.flush({
      token: 'auth_tokens/fake-ephemeral-token-not-a-secret',
      model: 'gemini-2.5-flash-native-audio-latest',
      expires_utc: '2026-12-19T00:15:00Z',
      new_session_expires_utc: '2026-12-19T00:01:00Z',
      max_session_seconds: 900,
    });
    const token = await promise;
    expect(token.max_session_seconds).toBe(900);
    expect(token.model).toContain('gemini');

    const failing = api.createGeminiLiveToken();
    const failReq = httpMock.expectOne('https://api.example.test/api/pc2/gemini-live/token');
    failReq.flush(
      {
        error: 'gemini_key_missing',
        message: 'Imposta GEMINI_API_KEY una volta sola sul backend. La chat resta.',
      },
      { status: 503, statusText: 'Service Unavailable' },
    );
    await expect(failing).rejects.toMatchObject<Partial<NormalizedApiError>>({
      errorCode: 'gemini_key_missing',
      message: expect.stringContaining('GEMINI_API_KEY'),
    });
  });
});

