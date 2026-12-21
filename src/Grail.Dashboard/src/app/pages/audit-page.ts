import { DatePipe } from '@angular/common';
import { Component, computed, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { BackendAuditEntryDto, NormalizedApiError } from '../models/backend.models';
import { BackendApiService } from '../services/backend-api.service';
import { SessionConfigService } from '../services/session-config.service';
import { SkeletonCardComponent } from '../ui/skeleton-card.component';

type StatusFilter = 'all' | 'ok' | 'auth' | 'rate_limit' | 'errors';

@Component({
  selector: 'app-audit-page',
  standalone: true,
  imports: [DatePipe, FormsModule, SkeletonCardComponent],
  template: `
    <div class="page-enter space-y-4">
      <section class="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 class="m-0 text-xl font-bold text-[var(--fg-primary)]">Registro attività</h2>
          <p class="m-0 mt-1 text-sm text-[var(--fg-secondary)]">
            Cronologia delle operazioni del server: registra solo gli eventi e gli esiti, mai password o contenuti privati.
          </p>
        </div>
        <button class="grail-btn grail-btn-primary" type="button" (click)="loadAudit()" [disabled]="loading()">
          {{ loading() ? 'Caricamento...' : 'Aggiorna registro' }}
        </button>
      </section>

      @if (error(); as err) {
        <div class="alert" [class.alert-warn]="err.kind === 'rate_limited'" [class.alert-danger]="err.kind !== 'rate_limited'">
          {{ err.message }}
        </div>
      }

      @if (loading() && entries().length === 0) {
        <app-skeleton-card caption="Caricamento registro attività..." [rows]="4" />
      } @else {
        <article class="grail-card p-5">
          <div class="flex flex-wrap items-center justify-between gap-3">
            <div class="flex flex-wrap items-center gap-1.5">
              <button
                type="button"
                class="grail-btn rounded-full px-3 py-1 text-xs"
                [class.grail-btn-primary]="statusFilter() === 'all'"
                (click)="statusFilter.set('all')"
              >Tutti ({{ entries().length }})</button>
              <button
                type="button"
                class="grail-btn rounded-full px-3 py-1 text-xs"
                [class.grail-btn-primary]="statusFilter() === 'ok'"
                (click)="statusFilter.set('ok')"
              >Riuscite</button>
              <button
                type="button"
                class="grail-btn rounded-full px-3 py-1 text-xs"
                [class.grail-btn-primary]="statusFilter() === 'auth'"
                (click)="statusFilter.set('auth')"
              >Accesso negato</button>
              <button
                type="button"
                class="grail-btn rounded-full px-3 py-1 text-xs"
                [class.grail-btn-primary]="statusFilter() === 'rate_limit'"
                (click)="statusFilter.set('rate_limit')"
              >Limite richieste</button>
              <button
                type="button"
                class="grail-btn rounded-full px-3 py-1 text-xs"
                [class.grail-btn-primary]="statusFilter() === 'errors'"
                (click)="statusFilter.set('errors')"
              >Errori</button>
            </div>

            <input
              class="grail-input w-full sm:max-w-xs"
              type="search"
              name="auditSearch"
              aria-label="Cerca nel registro"
              [ngModel]="searchText()"
              (ngModelChange)="searchText.set($event)"
              placeholder="Cerca nel registro..."
            />
          </div>

          @if (filteredEntries().length === 0) {
            <p class="m-0 mt-4 text-sm text-[var(--fg-secondary)]">Nessuna attività trovata con questi filtri.</p>
          } @else {
            <div class="mt-4 overflow-x-auto">
              <table>
                <thead>
                  <tr>
                    <th>Data</th>
                    <th>Stato</th>
                    <th>Operazione</th>
                    <th>Chiave / Ruolo</th>
                    <th>Esito</th>
                    <th>Dettagli</th>
                  </tr>
                </thead>
                <tbody>
                  @for (e of filteredEntries(); track e.id) {
                    <tr>
                      <td class="whitespace-nowrap">{{ e.timestamp_utc | date: 'dd/MM/yyyy HH:mm:ss' : 'UTC' }}</td>
                      <td>
                        <span
                          class="badge"
                          [class.badge-ok]="e.status_code >= 200 && e.status_code < 300"
                          [class.badge-warn]="e.status_code === 429"
                          [class.badge-danger]="e.status_code >= 400 && e.status_code !== 429"
                        >
                          {{ e.status_code }}
                        </span>
                      </td>
                      <td class="whitespace-nowrap"><code>{{ e.method }} {{ e.path }}</code></td>
                      <td class="whitespace-nowrap"><code>{{ e.key_id }}</code> ({{ e.role }})</td>
                      <td><code>{{ e.outcome }}</code></td>
                      <td>{{ e.summary }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        </article>
      }
    </div>
  `,
})
export class AuditPage {
  private readonly api = inject(BackendApiService);
  private readonly session = inject(SessionConfigService);

  readonly loading = signal(false);
  readonly entries = signal<BackendAuditEntryDto[]>([]);
  readonly error = signal<NormalizedApiError | null>(null);
  readonly statusFilter = signal<StatusFilter>('all');
  readonly searchText = signal('');
  private lastLoadedContext = '';

  readonly filteredEntries = computed(() => {
    const filter = this.statusFilter();
    const q = this.searchText().trim().toLowerCase();

    return this.entries().filter((entry) => {
      if (filter === 'ok' && (entry.status_code < 200 || entry.status_code >= 300)) return false;
      if (filter === 'auth' && entry.status_code !== 401 && entry.status_code !== 403) return false;
      if (filter === 'rate_limit' && entry.status_code !== 429) return false;
      if (filter === 'errors' && entry.status_code < 400) return false;

      if (!q) return true;
      return (
        entry.path.toLowerCase().includes(q) ||
        entry.key_id.toLowerCase().includes(q) ||
        entry.role.toLowerCase().includes(q) ||
        entry.outcome.toLowerCase().includes(q) ||
        entry.summary.toLowerCase().includes(q)
      );
    });
  });

  constructor() {
    effect(() => {
      const configured = this.session.isConfigured();
      const contextKey = `${this.session.backendUrl()}|${this.session.deviceId()}`;
      if (!configured) {
        this.lastLoadedContext = '';
        this.entries.set([]);
        return;
      }

      if (contextKey !== this.lastLoadedContext) {
        this.lastLoadedContext = contextKey;
        void this.loadAudit();
      }
    });
  }

  async loadAudit(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const items = await this.api.getAuditEntries(100);
      this.entries.set(items);
    } catch (err) {
      this.error.set(this.api.normalizeError(err));
    } finally {
      this.loading.set(false);
    }
  }
}
