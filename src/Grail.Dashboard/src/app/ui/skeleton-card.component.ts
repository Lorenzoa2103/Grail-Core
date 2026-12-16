import { Component, input } from '@angular/core';

/**
 * Segnaposto animato (shimmer skeleton) per il caricamento senza bloccare la pagina.
 */
@Component({
  selector: 'app-skeleton-card',
  standalone: true,
  template: `
    <div class="grail-card p-5" role="status" aria-live="polite">
      <div class="mb-3 text-xs font-semibold text-[var(--fg-secondary)]">{{ caption() }}</div>
      <div class="space-y-2.5">
        <div class="skeleton-bar h-3.5 w-2/5 rounded-md"></div>
        <div class="skeleton-bar h-3 w-full rounded-md"></div>
        <div class="skeleton-bar h-3 w-5/6 rounded-md"></div>
        @if (rows() > 3) {
          <div class="skeleton-bar h-3 w-2/3 rounded-md"></div>
        }
      </div>
    </div>
  `,
})
export class SkeletonCardComponent {
  readonly caption = input<string>('Caricamento dati in corso...');
  readonly rows = input<number>(4);
}

