import { Component, OnDestroy, input, output, signal } from '@angular/core';

/**
 * Pulsante distruttivo con conferma a pressione prolungata (default 1 secondo).
 * Il rilascio anticipato annulla l'azione senza emettere `confirmed`.
 */
@Component({
  selector: 'app-hold-to-confirm-button',
  standalone: true,
  template: `
    <button
      type="button"
      class="hold-btn relative inline-flex items-center justify-center overflow-hidden rounded-lg border px-3.5 py-2 text-sm font-semibold transition-transform duration-150 select-none"
      [class.is-holding]="holding()"
      [disabled]="disabled()"
      [attr.title]="hint()"
      (pointerdown)="startHold($event)"
      (pointerup)="cancelHold()"
      (pointerleave)="cancelHold()"
      (pointercancel)="cancelHold()"
      (keydown.space)="startHoldKey($event)"
      (keydown.enter)="startHoldKey($event)"
      (keyup.space)="cancelHold()"
      (keyup.enter)="cancelHold()"
    >
      <span
        class="hold-progress pointer-events-none absolute inset-0 origin-left"
        [style.transform]="'scaleX(' + progress() + ')'"
      ></span>
      <span class="relative z-10 inline-flex items-center gap-1.5">
        <span>{{ label() }}</span>
        <span class="text-xs opacity-75">{{ holding() ? '...' : '(tieni 1s)' }}</span>
      </span>
    </button>
  `,
})
export class HoldToConfirmButtonComponent implements OnDestroy {
  readonly label = input<string>('Elimina');
  readonly durationMs = input<number>(1000);
  readonly disabled = input<boolean>(false);
  readonly hint = input<string>('Tieni premuto per 1 secondo per confermare. Rilascia prima per annullare.');
  readonly confirmed = output<void>();

  readonly holding = signal(false);
  readonly progress = signal(0);

  private startTime = 0;
  private intervalId: ReturnType<typeof setInterval> | null = null;
  private completedCurrentHold = false;

  startHold(event: PointerEvent): void {
    if (this.disabled() || event.button !== 0) {
      return;
    }

    this.beginTimer();
  }

  startHoldKey(event: Event): void {
    const keyEvent = event as KeyboardEvent;
    if (this.disabled() || keyEvent.repeat) {
      return;
    }

    event.preventDefault();
    this.beginTimer();
  }

  cancelHold(): void {
    if (this.intervalId !== null) {
      clearInterval(this.intervalId);
      this.intervalId = null;
    }

    this.holding.set(false);
    this.progress.set(0);
    this.completedCurrentHold = false;
  }

  ngOnDestroy(): void {
    this.cancelHold();
  }

  private beginTimer(): void {
    this.cancelHold();
    this.holding.set(true);
    this.startTime = Date.now();
    const targetMs = Math.max(100, this.durationMs());

    this.intervalId = setInterval(() => {
      const elapsed = Date.now() - this.startTime;
      const ratio = Math.min(1, Math.max(0, elapsed / targetMs));
      this.progress.set(ratio);

      if (ratio >= 1 && !this.completedCurrentHold) {
        this.completedCurrentHold = true;
        this.cancelHold();
        this.confirmed.emit();
      }
    }, 16);
  }
}

