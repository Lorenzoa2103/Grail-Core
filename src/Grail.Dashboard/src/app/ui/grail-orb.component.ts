import { Component, computed, input, signal } from '@angular/core';

export type GrailOrbSize = 'sm' | 'md' | 'lg';
export type GrailOrbState = 'idle' | 'online' | 'busy' | 'privacy' | 'danger';

/**
 * Orbe ufficiale Grail con anelli azzurri in stile JARVIS.
 * Resta completamente fermo a riposo per non consumare CPU/batteria;
 * anima gli anelli solo durante caricamenti (`busy`) o al passaggio del mouse quando attivo.
 */
@Component({
  selector: 'app-grail-orb',
  standalone: true,
  template: `
    <span
      class="relative inline-flex shrink-0 select-none items-center justify-center rounded-full"
      [class]="containerClass()"
      [class.grail-orb-online]="state() === 'online'"
      [class.grail-orb-busy]="state() === 'busy'"
      [class.grail-orb-glow]="state() === 'online' || state() === 'busy'"
      [class.grail-orb-glow-danger]="state() === 'danger'"
      [attr.data-orb-state]="state()"
      [attr.aria-hidden]="decorative() ? 'true' : null"
      [attr.role]="decorative() ? null : 'img'"
      [attr.aria-label]="decorative() ? null : ariaLabel()"
    >
      <svg
        class="pointer-events-none absolute inset-0 h-full w-full"
        viewBox="0 0 100 100"
        fill="none"
        aria-hidden="true"
      >
        <circle
          class="grail-orb-ring-outer"
          cx="50"
          cy="50"
          r="46"
          [attr.stroke]="ringColor()"
          stroke-width="2"
          stroke-dasharray="48 16 20 14 34 18"
          stroke-linecap="round"
          [attr.opacity]="state() === 'idle' ? '0.42' : '0.88'"
        />
        <circle
          class="grail-orb-ring-inner"
          cx="50"
          cy="50"
          r="39"
          [attr.stroke]="ringColor()"
          stroke-width="1.4"
          stroke-dasharray="28 18 14 22"
          stroke-linecap="round"
          [attr.opacity]="state() === 'idle' ? '0.28' : '0.62'"
        />
      </svg>

      @if (!imageFailed()) {
        <img
          src="grail-icon.png"
          alt=""
          aria-hidden="true"
          draggable="false"
          class="relative z-10 rounded-full object-contain"
          [class]="imageClass()"
          [class.opacity-75]="state() === 'idle'"
          (error)="imageFailed.set(true)"
        />
      } @else {
        <span
          class="relative z-10 inline-flex items-center justify-center rounded-full border border-[var(--border-accent)] bg-[#071a2f] font-bold text-[#7dd3fc]"
          [class]="imageClass()"
          aria-hidden="true"
        >
          G
        </span>
      }
    </span>
  `,
})
export class GrailOrbComponent {
  readonly size = input<GrailOrbSize>('sm');
  readonly state = input<GrailOrbState>('idle');
  readonly decorative = input<boolean>(true);
  readonly ariaLabel = input<string>('Stato Grail');

  readonly imageFailed = signal(false);

  readonly containerClass = computed(() => {
    switch (this.size()) {
      case 'lg':
        return 'h-20 w-20';
      case 'md':
        return 'h-12 w-12';
      default:
        return 'h-9 w-9';
    }
  });

  readonly imageClass = computed(() => {
    switch (this.size()) {
      case 'lg':
        return 'h-14 w-14 text-2xl';
      case 'md':
        return 'h-8.5 w-8.5 text-base';
      default:
        return 'h-6.5 w-6.5 text-xs';
    }
  });

  readonly ringColor = computed(() => {
    switch (this.state()) {
      case 'danger':
        return 'var(--danger)';
      case 'privacy':
        return 'var(--warn)';
      case 'idle':
        return 'var(--fg-secondary)';
      default:
        return 'var(--accent-ring)';
    }
  });
}
