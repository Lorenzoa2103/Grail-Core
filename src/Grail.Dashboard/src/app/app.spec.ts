import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { App } from './app';
import { routes } from './app.routes';
import { SessionConfigService } from './services/session-config.service';

describe('App & SessionConfigService', () => {
  beforeEach(async () => {
    sessionStorage.clear();
    localStorage.clear();

    await TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter(routes), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
  });

  afterEach(() => {
    sessionStorage.clear();
    localStorage.clear();
  });

  it('should render dashboard navigation and zero hardcoded credentials', async () => {
    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    await fixture.whenStable();

    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.querySelector('h1')?.textContent).toContain('Grail');

    const links = Array.from(compiled.querySelectorAll('.nav-tabs a')).map((a) =>
      a.textContent?.trim(),
    );
    expect(links).toEqual(['PC2 Remoto', 'Stato PC', 'Report', 'Diff', 'Audit']);

    const session = TestBed.inject(SessionConfigService);
    expect(session.apiKey()).toBe('');
    expect(session.recoveryPassphrase()).toBe('');
    expect(session.persistInSessionStorage()).toBe(true);
  });

  it('pre-fills backendUrl from runtime-config.json without embedding any API key', async () => {
    const session = TestBed.inject(SessionConfigService);
    const fakeFetch = (async () =>
      new Response(JSON.stringify({ defaultBackendUrl: 'https://grail-api.onrender.com/' }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      })) as unknown as typeof fetch;

    await session.loadRuntimeConfig(fakeFetch);

    expect(session.defaultBackendUrl()).toBe('https://grail-api.onrender.com');
    expect(session.backendUrl()).toBe('https://grail-api.onrender.com');
    expect(session.apiKey()).toBe('');
    expect(localStorage.length).toBe(0);
  });

  it('remembers API key in sessionStorage by default, never localStorage, and keeps passphrase memory-only', () => {
    const session = TestBed.inject(SessionConfigService);
    session.applyDefaultBackendUrl('https://grail-api.onrender.com');

    const result = session.configure({
      backendUrl: 'https://grail-api.onrender.com/',
      apiKey: 'session-only-key',
      deviceId: 'my-pc',
      persistInSessionStorage: true,
    });
    session.setRecoveryPassphrase('my-recovery-passphrase');

    expect(result.ok).toBe(true);
    expect(session.backendUrl()).toBe('https://grail-api.onrender.com');
    expect(localStorage.length).toBe(0);
    expect(sessionStorage.getItem('grail_dashboard_api_key')).toBe('session-only-key');

    // Recovery passphrase must never be stored in sessionStorage or localStorage.
    for (let i = 0; i < sessionStorage.length; i++) {
      const k = sessionStorage.key(i)!;
      expect(sessionStorage.getItem(k)).not.toContain('my-recovery-passphrase');
    }

    // Disconnect wipes credentials while keeping defaultBackendUrl pre-filled.
    session.clearAll();
    expect(session.apiKey()).toBe('');
    expect(session.recoveryPassphrase()).toBe('');
    expect(session.backendUrl()).toBe('https://grail-api.onrender.com');
    expect(sessionStorage.length).toBe(0);
  });

  it('allows memory-only mode when persistInSessionStorage is unchecked and rejects query/secret URLs', () => {
    const session = TestBed.inject(SessionConfigService);

    const badUrl = session.configure({
      backendUrl: 'https://grail-api.onrender.com/?api_key=leak',
      apiKey: 'runtime-only-key',
      persistInSessionStorage: false,
    });
    expect(badUrl.ok).toBe(false);

    const ok = session.configure({
      backendUrl: 'http://localhost:5080/',
      apiKey: 'runtime-only-key',
      persistInSessionStorage: false,
    });
    expect(ok.ok).toBe(true);
    expect(sessionStorage.getItem('grail_dashboard_api_key')).toBeNull();
    expect(sessionStorage.getItem('grail_dashboard_persist_session')).toBe('0');
    expect(localStorage.length).toBe(0);

    // Passing a key in GET query or hash must be flagged and never imported.
    const fakeLocation = {
      pathname: '/status',
      search: '?api_key=should-never-be-read',
      hash: '',
    } as Location;
    expect(session.stripForbiddenUrlSecrets(fakeLocation)).toBe(true);
    expect(session.apiKey()).toBe('runtime-only-key');
  });
});
