import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { App } from '../app';
import { routes } from '../app.routes';
import { ThemeService } from '../services/theme.service';
import { GrailOrbComponent } from './grail-orb.component';
import { HoldToConfirmButtonComponent } from './hold-to-confirm-button.component';
import { SkeletonCardComponent } from './skeleton-card.component';
import { SquashToggleComponent } from './squash-toggle.component';

describe('Modern UI components (Task 25)', () => {
  afterEach(() => {
    vi.useRealTimers();
    document.documentElement.classList.remove('dark');
  });

  it('HoldToConfirmButton cancels on early release and confirms only after 1s hold', () => {
    vi.useFakeTimers();
    const fixture = TestBed.createComponent(HoldToConfirmButtonComponent);
    fixture.componentRef.setInput('label', 'Disconnetti');
    fixture.componentRef.setInput('durationMs', 1000);

    let confirmedCount = 0;
    fixture.componentInstance.confirmed.subscribe(() => confirmedCount++);
    fixture.detectChanges();

    const btn = fixture.nativeElement.querySelector('button') as HTMLButtonElement;

    // Early release at 450ms -> must cancel and NOT confirm.
    btn.dispatchEvent(new MouseEvent('pointerdown', { button: 0 }));
    vi.advanceTimersByTime(450);
    fixture.detectChanges();
    expect(fixture.componentInstance.holding()).toBe(true);
    expect(fixture.componentInstance.progress()).toBeGreaterThan(0);

    btn.dispatchEvent(new MouseEvent('pointerup'));
    fixture.detectChanges();
    expect(fixture.componentInstance.holding()).toBe(false);
    expect(fixture.componentInstance.progress()).toBe(0);
    expect(confirmedCount).toBe(0);

    // Full 1000ms hold -> must confirm exactly once and reset.
    btn.dispatchEvent(new MouseEvent('pointerdown', { button: 0 }));
    vi.advanceTimersByTime(1050);
    fixture.detectChanges();
    expect(confirmedCount).toBe(1);
    expect(fixture.componentInstance.holding()).toBe(false);
    expect(fixture.componentInstance.progress()).toBe(0);
  });

  it('SquashToggleComponent renders Spartan switch and emits checkedChange with squash state', () => {
    const fixture = TestBed.createComponent(SquashToggleComponent);
    fixture.componentRef.setInput('label', 'Ricorda nella sessione');
    fixture.componentRef.setInput('checked', false);

    const emitted: boolean[] = [];
    fixture.componentInstance.checkedChange.subscribe((val) => emitted.push(val));
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('brn-switch')).not.toBeNull();
    expect(el.querySelector('brn-switch-thumb')).not.toBeNull();

    fixture.componentInstance.onToggle(true);
    expect(emitted).toEqual([true]);
    expect(fixture.componentInstance.animating()).toBe(true);
  });

  it('SkeletonCardComponent renders non-blocking shimmer status placeholder', () => {
    const fixture = TestBed.createComponent(SkeletonCardComponent);
    fixture.componentRef.setInput('caption', 'Caricamento report...');
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    expect(el.textContent).toContain('Caricamento report...');
    expect(el.querySelectorAll('.skeleton-bar').length).toBeGreaterThanOrEqual(3);
  });

  it('App opens origin-aware settings menu, switches theme without touching localStorage, and hides technical jargon', async () => {
    localStorage.clear();
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter(routes), provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();

    const fixture = TestBed.createComponent(App);
    fixture.detectChanges();
    await fixture.whenStable();

    const el = fixture.nativeElement as HTMLElement;
    const visibleText = el.textContent ?? '';
    expect(visibleText).not.toMatch(/DPAPI|opt-in|envelope|fail-closed|Zero-cleartext|sessionStorage/i);

    const settingsBtn = el.querySelector('button[aria-label="Apri impostazioni rapide"]') as HTMLButtonElement;
    expect(settingsBtn).not.toBeNull();
    settingsBtn.click();
    fixture.detectChanges();

    const dialog = el.querySelector('[role="dialog"]');
    expect(dialog).not.toBeNull();
    expect(dialog?.classList.contains('origin-menu-panel')).toBe(true);

    const theme = TestBed.inject(ThemeService);
    theme.setMode('dark');
    fixture.detectChanges();
    expect(document.documentElement.classList.contains('dark')).toBe(true);
    expect(localStorage.length).toBe(0);

    theme.setMode('light');
    fixture.detectChanges();
    expect(document.documentElement.classList.contains('dark')).toBe(false);
    expect(localStorage.length).toBe(0);

    expect(el.querySelector('app-grail-orb')).not.toBeNull();
    const quickThemeBtn = el.querySelector('button[aria-label="Passa al tema scuro"]') as HTMLButtonElement;
    expect(quickThemeBtn).not.toBeNull();
    quickThemeBtn.click();
    fixture.detectChanges();
    expect(document.documentElement.classList.contains('dark')).toBe(true);
    expect(localStorage.length).toBe(0);
  });

  it('GrailOrbComponent stays static at rest and animates only when busy', () => {
    const fixture = TestBed.createComponent(GrailOrbComponent);
    fixture.componentRef.setInput('size', 'md');
    fixture.componentRef.setInput('state', 'idle');
    fixture.detectChanges();

    const el = fixture.nativeElement as HTMLElement;
    const shell = el.querySelector('[data-orb-state]') as HTMLElement;
    expect(shell.getAttribute('data-orb-state')).toBe('idle');
    expect(shell.classList.contains('grail-orb-busy')).toBe(false);
    expect(shell.classList.contains('grail-orb-online')).toBe(false);

    fixture.componentRef.setInput('state', 'busy');
    fixture.detectChanges();
    expect(shell.classList.contains('grail-orb-busy')).toBe(true);

    fixture.componentRef.setInput('state', 'privacy');
    fixture.detectChanges();
    expect(shell.getAttribute('data-orb-state')).toBe('privacy');
    expect(shell.classList.contains('grail-orb-busy')).toBe(false);

    fixture.componentInstance.imageFailed.set(true);
    fixture.detectChanges();
    expect(el.textContent).toContain('G');
  });
});

