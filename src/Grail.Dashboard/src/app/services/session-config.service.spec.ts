import { TestBed } from '@angular/core/testing';
import { SessionConfigService, normalizeDirectBackendUrl } from './session-config.service';

describe('SessionConfigService Tailscale address', () => {
  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({});
  });

  it('completes a Tailscale address copied without https', () => {
    expect(normalizeDirectBackendUrl('mio-pc.tail1234.ts.net')).toBe(
      'https://mio-pc.tail1234.ts.net',
    );
    expect(normalizeDirectBackendUrl('https://mio-pc.tail1234.ts.net/')).toBe(
      'https://mio-pc.tail1234.ts.net',
    );
    // Vecchio indirizzo HTTP con porta locale: diventa HTTPS MagicDNS (serve).
    expect(normalizeDirectBackendUrl('http://mio-pc.tail1234.ts.net:18470')).toBe(
      'https://mio-pc.tail1234.ts.net',
    );
    expect(normalizeDirectBackendUrl('mio-pc.tail1234.ts.net:8443')).toBe(
      'https://mio-pc.tail1234.ts.net:8443',
    );

    const session = TestBed.inject(SessionConfigService);
    const result = session.configure({
      backendUrl: 'https://api.example.test',
      directBackendUrl: 'mio-pc.tail1234.ts.net',
      apiKey: 'test-key',
      persistInSessionStorage: false,
    });
    expect(result.ok).toBe(true);
    expect(session.directBackendUrl()).toBe('https://mio-pc.tail1234.ts.net');
    expect(session.routePreference()).toBe('tailscale');
    session.setRoutePreference('cloud');
    expect(session.routePreference()).toBe('cloud');
    // URL HTTPS segnalato dal PC con porta alternativa: adottato per stesso host.
    session.adoptDirectBackendUrl('https://mio-pc.tail1234.ts.net:8443');
    expect(session.directBackendUrl()).toBe('https://mio-pc.tail1234.ts.net:8443');
    // Host diverso non viene adottato in silenzio.
    session.adoptDirectBackendUrl('https://altro.tail1234.ts.net');
    expect(session.directBackendUrl()).toBe('https://mio-pc.tail1234.ts.net:8443');
  });
});
