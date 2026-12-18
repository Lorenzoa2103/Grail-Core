import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { routes } from '../app.routes';
import { Pc2Page } from './pc2-page';
import { SessionConfigService } from '../services/session-config.service';

describe('Pc2Page', () => {
  let httpMock: HttpTestingController;
  let session: SessionConfigService;

  beforeEach(async () => {
    sessionStorage.clear();
    await TestBed.configureTestingModule({
      imports: [Pc2Page],
      providers: [provideRouter(routes), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();

    httpMock = TestBed.inject(HttpTestingController);
    session = TestBed.inject(SessionConfigService);
    session.configure({
      backendUrl: 'https://api.example.test',
      apiKey: 'pc2-test-key',
      deviceId: 'primary-pc',
      persistInSessionStorage: false,
    });
  });

  afterEach(() => {
    httpMock.verify();
    sessionStorage.clear();
  });

  it('loads PC2 overview, shows honest Tailscale status, privacy shield, and triggers Kill Switch', async () => {
    const fixture = TestBed.createComponent(Pc2Page);
    fixture.detectChanges();

    const ovReq = httpMock.expectOne(
      'https://api.example.test/api/pc2/overview?limit=20&deviceId=primary-pc',
    );
    ovReq.flush({
      device_id: 'primary-pc',
      server_utc: '2026-12-17T17:50:00Z',
      device_status: {
        device_id: 'primary-pc',
        state: 'online',
        last_contact_utc: '2026-12-17T17:49:55Z',
        last_power_event_utc: null,
        last_power_event_title: 'PC tornato online',
        last_power_event_source: null,
        last_wake_request: null,
      },
      remote_status: {
        device_id: 'primary-pc',
        connected: true,
        active_pollers: 1,
        last_poll_utc: '2026-12-17T17:49:55Z',
        last_command_utc: null,
        pending_commands: 0,
        recent_commands: [],
      },
      telemetry: {
        device_id: 'primary-pc',
        observer_enabled: true,
        observer_last_check_utc: '2026-12-17T17:00:00Z',
        observer_alerts_count: 0,
        observer_summary: 'Tutto regolare.',
        perception_enabled: true,
        perception_reminders_count: 1,
        perception_summary: '1 promemoria attivo.',
        eyes_state: 'paused_privacy',
        eyes_privacy_reason: 'Campo password attivo',
        screen_projection_enabled: true,
        screen_projection_active: false,
        kill_switch_engaged: false,
        tailscale_installed: false,
        tailscale_connected: false,
        tailscale_state: 'NotInstalled',
        tailscale_summary: 'Tailscale non è installato su questo PC.',
        updated_utc: '2026-12-17T17:49:50Z',
      },
      screen_status: {
        device_id: 'primary-pc',
        lease_active: false,
        frame_available: false,
        privacy_paused: false,
        privacy_reason: null,
        last_frame_seq: null,
        last_frame_utc: null,
      },
      latest_report: null,
    });

    await fixture.whenStable();
    await Promise.resolve();
    await Promise.resolve();
    await fixture.whenStable();
    fixture.detectChanges();

    const text = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(text).toContain('PC2 Remoto');
    expect(text).toContain('STOP EMERGENZA');
    expect(text).toContain('Non installato');
    expect(text).toContain('Pausa privacy');
    expect(text).toContain('RustDesk');
    expect(text).toContain('limitata e lenta');
    expect(text).toContain('Tailscale diretto');
    expect(text).toContain('Cifrato via Render');
    expect(text).toContain('Apri Fotocamera');

    // Trigger Kill Switch
    const ksPromise = fixture.componentInstance.triggerKillSwitch();
    const ksReq = httpMock.expectOne('https://api.example.test/api/pc2/killswitch');
    expect(ksReq.request.method).toBe('POST');
    ksReq.flush({
      device_id: 'primary-pc',
      kill_switch_requested: true,
      screen_cleared: true,
      command: null,
      message: 'Stop emergenza inviato al PC.',
    });
    await ksPromise;

    // Overview refresh triggered after Kill Switch
    const ovRefresh = httpMock.expectOne(
      'https://api.example.test/api/pc2/overview?limit=20&deviceId=primary-pc',
    );
    ovRefresh.flush({
      device_id: 'primary-pc',
      server_utc: '2026-12-17T17:50:10Z',
      device_status: null,
      remote_status: {
        device_id: 'primary-pc',
        connected: true,
        active_pollers: 1,
        last_poll_utc: null,
        last_command_utc: null,
        pending_commands: 0,
        recent_commands: [],
      },
      telemetry: null,
      screen_status: {
        device_id: 'primary-pc',
        lease_active: false,
        frame_available: false,
        privacy_paused: false,
        privacy_reason: null,
        last_frame_seq: null,
        last_frame_utc: null,
      },
      latest_report: null,
    });

    await Promise.resolve();
    expect(fixture.componentInstance.killSwitchTriggered()).toBe(true);

    // Task 54: RustDesk mobile buttons ("Apri RustDesk" and "? Guida") + Play Store note + official links
    expect(text).toContain('Apri RustDesk');
    expect(text).toContain('? Guida');
    fixture.componentInstance.toggleRustDeskGuide();
    fixture.detectChanges();
    const afterGuideText = (fixture.nativeElement as HTMLElement).textContent ?? '';
    expect(afterGuideText).toContain('Play Store');
    expect(afterGuideText).toContain('aarch64');
    expect(afterGuideText).toContain('App Store iOS');
    const html = (fixture.nativeElement as HTMLElement).innerHTML;
    expect(html).toContain('https://github.com/rustdesk/rustdesk/releases/latest');
    expect(html).toContain('https://apps.apple.com/app/rustdesk-remote-desktop/id1588020488');
  });
});
