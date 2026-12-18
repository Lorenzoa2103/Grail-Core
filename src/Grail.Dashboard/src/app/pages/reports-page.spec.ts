import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { routes } from '../app.routes';
import { ReportsPage } from './reports-page';

describe('ReportsPage (Task 52)', () => {
  beforeEach(async () => {
    sessionStorage.clear();
    await TestBed.configureTestingModule({
      imports: [ReportsPage],
      providers: [provideRouter(routes), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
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
});
