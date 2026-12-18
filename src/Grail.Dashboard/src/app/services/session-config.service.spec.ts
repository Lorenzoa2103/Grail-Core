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
  });
});
