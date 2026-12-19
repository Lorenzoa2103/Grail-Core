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
    expect(session.hasDirectBackendUrl()).toBe(true);
    // URL HTTPS segnalato dal PC con porta alternativa: adottato per stesso host.
    session.adoptDirectBackendUrl('https://mio-pc.tail1234.ts.net:8443');
    expect(session.directBackendUrl()).toBe('https://mio-pc.tail1234.ts.net:8443');
    // Host diverso non viene adottato in silenzio.
    session.adoptDirectBackendUrl('https://altro.tail1234.ts.net');
    expect(session.directBackendUrl()).toBe('https://mio-pc.tail1234.ts.net:8443');
  });
  it('Task 63: launch prefill fills empty fields, keeps saved values, strips URL', () => {
    const session = TestBed.inject(SessionConfigService);
    const loc = {
      pathname: '/pc2',
      search: '',
      hash:
        '#grail_backend_url=' +
        encodeURIComponent('https://api.example.test') +
        '&grail_direct_url=' +
        encodeURIComponent('mio-pc.tail1234.ts.net') +
        '&grail_device_id=primary-pc&api_key=non-deve-entrare',
    } as Location;
    const result = session.applyLaunchPrefillFromUrl(loc);
    expect(result?.applied).toContain('indirizzo Tailscale diretto');
    expect(session.backendUrl()).toBe('https://api.example.test');
    expect(session.directBackendUrl()).toBe('https://mio-pc.tail1234.ts.net');
    expect(session.deviceId()).toBe('primary-pc');
    expect(session.apiKey()).toBe('');

    // Valore già salvato diverso: mantenuto e dichiarato, non sovrascritto.
    const loc2 = {
      pathname: '/pc2',
      search: '',
      hash: '#grail_direct_url=' + encodeURIComponent('altro.tail1234.ts.net'),
    } as Location;
    const result2 = session.applyLaunchPrefillFromUrl(loc2);
    expect(result2?.keptExisting).toContain('indirizzo Tailscale diretto');
    expect(session.directBackendUrl()).toBe('https://mio-pc.tail1234.ts.net');

    // Solo nome MagicDNS: precompila e dichiara ponte HTTPS non pronto.
    session.clearAll();
    const loc3 = {
      pathname: '/pc2',
      search: '',
      hash: '#grail_tailscale_dns=mio-pc.tail1234.ts.net',
    } as Location;
    const result3 = session.applyLaunchPrefillFromUrl(loc3);
    expect(session.directBackendUrl()).toBe('https://mio-pc.tail1234.ts.net');
    expect(result3?.warnings.join(' ')).toContain('ponte HTTPS');
  });

});
