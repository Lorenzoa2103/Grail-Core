import { Component, input, output, signal } from '@angular/core';
import { BrnSwitchImports } from '@spartan-ng/brain/switch';

/**
 * Toggle switch Spartan (@spartan-ng/brain) con effetto squash-and-stretch
 * del pallino durante lo scorrimento.
 */
@Component({
  selector: 'app-squash-toggle',
  standalone: true,
  imports: [BrnSwitchImports],
  template: `
    <label
      class="inline-flex cursor-pointer select-none items-center gap-2.5 text-sm text-[var(--fg-secondary)] transition-colors hover:text-[var(--fg-primary)]"
      [attr.title]="hint()"
    >
      <brn-switch
        [checked]="checked()"
        (checkedChange)="onToggle($event)"
        [attr.aria-label]="label()"
        class="squash-track group relative inline-flex h-6 w-11 shrink-0 cursor-pointer items-center rounded-full border p-0.5 transition-colors duration-200 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-[var(--accent)]"
        [class.is-checked]="checked()"
      >
        <brn-switch-thumb
          class="squash-thumb pointer-events-none block h-4 w-4 rounded-full bg-white shadow-sm"
          [class.squash-on]="checked() && animating()"
          [class.squash-off]="!checked() && animating()"
          [class.translate-x-5]="checked()"
          [class.translate-x-0]="!checked()"
        />
      </brn-switch>
      <span>{{ label() }}</span>
    </label>
  `,
})
export class SquashToggleComponent {
  readonly checked = input<boolean>(false);
  readonly label = input<string>('');
  readonly hint = input<string>('');
  readonly checkedChange = output<boolean>();

  readonly animating = signal(false);
  private resetTimer: ReturnType<typeof setTimeout> | null = null;

  onToggle(next: boolean): void {
    this.animating.set(true);
    if (this.resetTimer) {
      clearTimeout(this.resetTimer);
    }
    this.resetTimer = setTimeout(() => this.animating.set(false), 300);
    this.checkedChange.emit(next);
  }
}

