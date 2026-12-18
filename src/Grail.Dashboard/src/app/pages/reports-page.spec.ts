import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { routes } from '../app.routes';
import { SessionConfigService } from '../services/session-config.service';
import { ReportsPage } from './reports-page';

describe('ReportsPage (Task 52 & Task 54)', () => {
  let httpMock: HttpTestingController;
  let session: SessionConfigService;

  beforeEach(async () => {
    sessionStorage.clear();
    await TestBed.configureTestingModule({
      imports: [ReportsPage],
      providers: [provideRouter(routes), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();

    httpMock = TestBed.inject(HttpTestingController);
    session = TestBed.inject(SessionConfigService);
  });

  afterEach(() => {
    httpMock.verify();
    sessionStorage.clear();
  });

  it('explains what a report is, what it includes and excludes, in simple Italian', async () => {
    const fixture = TestBed.createComponent(ReportsPage);
    fixture.detectChanges();
    await fixture.whenStable();

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('Report del PC');
    expect(text).toContain("Cos'è il report e cosa contiene");
    expect(text).toContain('Cosa include');
    expect(text).toContain('Cosa non include mai');
    expect(text).toContain('Acquisisci report');
    expect(text).not.toMatch(/DPAPI|opt-in|fail-closed|Zero-cleartext|AES-256-GCM|PBKDF2/i);
  });

  it('automatically loads reports when session becomes configured after mount', async () => {
    const fixture = TestBed.createComponent(ReportsPage);
    fixture.detectChanges();

    session.configure({
      backendUrl: 'https://api.example.test',
      apiKey: 'client-test-key',
      deviceId: 'primary-pc',
      persistInSessionStorage: false,
    });
    fixture.detectChanges();

    const req = httpMock.expectOne(
      'https://api.example.test/api/reports?limit=50&deviceId=primary-pc',
    );
    req.flush([
      {
        id: 'rep-54',
        device_id: 'primary-pc',
        sequence: 5,
        snapshot_id: 'snap-54',
        format_version: '1.0',
        captured_utc: '2026-12-18T10:30:00Z',
        received_utc: '2026-12-18T10:30:02Z',
        content_sha256: 'a'.repeat(64),
        previous_chain_hash: '0'.repeat(64),
        chain_hash: 'b'.repeat(64),
        payload_bytes: 2048,
      },
    ]);

    await fixture.whenStable();
    await Promise.resolve();
    await Promise.resolve();
    await fixture.whenStable();
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('#5');
    expect(text).toContain('snap-54');
  });
});
