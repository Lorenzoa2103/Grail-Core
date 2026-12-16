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
    expect(compiled.querySelector('h1')?.textContent).toContain('GeminiForWindows');

    const links = Array.from(compiled.querySelectorAll('.nav-tabs a')).map((a) =>
      a.textContent?.trim(),
    );
    expect(links).toEqual(['Stato PC', 'Report', 'Diff', 'Audit']);

    const session = TestBed.inject(SessionConfigService);
    expect(session.apiKey()).toBe('');
    expect(session.backendUrl()).toBe('');
    expect(session.recoveryPassphrase()).toBe('');
  });

  it('keeps API key strictly in memory by default and never writes to localStorage', () => {
    const session = TestBed.inject(SessionConfigService);

    const result = session.configure({
      backendUrl: 'http://localhost:5000/',
      apiKey: 'runtime-only-key',
      deviceId: 'my-pc',
      persistInSessionStorage: false,
    });

    expect(result.ok).toBe(true);
    expect(session.backendUrl()).toBe('http://localhost:5000');
    expect(session.apiKey()).toBe('runtime-only-key');
    expect(sessionStorage.length).toBe(0);
    expect(localStorage.length).toBe(0);
  });

  it('persists API key only in sessionStorage when opted-in and keeps passphrase memory-only', () => {
    const session = TestBed.inject(SessionConfigService);

    session.configure({
      backendUrl: 'https://backend.example.test',
      apiKey: 'session-only-key',
      persistInSessionStorage: true,
    });
    session.setRecoveryPassphrase('my-recovery-passphrase');

    expect(localStorage.length).toBe(0);
    expect(sessionStorage.getItem('gfw_dashboard_api_key')).toBe('session-only-key');

    // Recovery passphrase must never be stored in sessionStorage or localStorage.
    for (let i = 0; i < sessionStorage.length; i++) {
      const k = sessionStorage.key(i)!;
      expect(sessionStorage.getItem(k)).not.toContain('my-recovery-passphrase');
    }

    session.clearAll();
    expect(session.apiKey()).toBe('');
    expect(session.recoveryPassphrase()).toBe('');
    expect(sessionStorage.length).toBe(0);
  });
});
