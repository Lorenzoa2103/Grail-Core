import { DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { BackendAuditEntryDto, NormalizedApiError } from '../models/backend.models';
import { BackendApiService } from '../services/backend-api.service';
import { SessionConfigService } from '../services/session-config.service';

type StatusFilter = 'all' | 'ok' | 'auth' | 'rate_limit' | 'errors';

@Component({
  selector: 'app-audit-page',
  standalone: true,
  imports: [DatePipe, FormsModule],
  template: `
    <section class="page-header">
      <div>
        <h2>Audit Log Backend</h2>
        <p class="muted">
          Registro immutabile di soli metadati (<code>GET /api/audit</code>): nessuna chiave grezza,
          passphrase o payload in chiaro.
        </p>
      </div>
      <div class="actions">
        <button class="btn primary" type="button" (click)="loadAudit()" [disabled]="loading()">
          {{ loading() ? 'Caricamento...' : 'Aggiorna audit' }}
        </button>
      </div>
    </section>

    @if (error(); as err) {
      <div class="alert" [class.alert-warn]="err.kind === 'rate_limited'" [class.alert-danger]="err.kind !== 'rate_limited'">
        <strong>{{ err.errorCode }}</strong>: {{ err.message }}
      </div>
    }

    <article class="card">
      <div class="filter-bar">
        <div class="filter-chips">
          <button type="button" class="chip" [class.active]="statusFilter() === 'all'" (click)="statusFilter.set('all')">
            Tutti ({{ entries().length }})
          </button>
          <button type="button" class="chip" [class.active]="statusFilter() === 'ok'" (click)="statusFilter.set('ok')">
            2xx OK
          </button>
          <button type="button" class="chip" [class.active]="statusFilter() === 'auth'" (click)="statusFilter.set('auth')">
            401/403 Auth
          </button>
          <button type="button" class="chip" [class.active]="statusFilter() === 'rate_limit'" (click)="statusFilter.set('rate_limit')">
            429 Rate Limit
          </button>
          <button type="button" class="chip" [class.active]="statusFilter() === 'errors'" (click)="statusFilter.set('errors')">
            4xx/5xx
          </button>
        </div>

        <input
          type="search"
          name="auditSearch"
          [ngModel]="searchText()"
          (ngModelChange)="searchText.set($event)"
          placeholder="Filtra per path, key_id, outcome..."
        />
      </div>

      @if (filteredEntries().length === 0 && !loading()) {
        <p class="muted mt-sm">Nessuna voce di audit corrispondente.</p>
      } @else {
        <div class="table-wrap mt-sm">
          <table>
            <thead>
              <tr>
                <th>UTC</th>
                <th>HTTP</th>
                <th>Richiesta</th>
                <th>Key ID / Ruolo</th>
                <th>Esito</th>
                <th>Summary</th>
              </tr>
            </thead>
            <tbody>
              @for (e of filteredEntries(); track e.id) {
                <tr>
                  <td class="nowrap">{{ e.timestamp_utc | date: 'yyyy-MM-dd HH:mm:ss' : 'UTC' }}</td>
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
                  <td class="nowrap"><code>{{ e.method }} {{ e.path }}</code></td>
                  <td class="nowrap"><code>{{ e.key_id }}</code> ({{ e.role }})</td>
                  <td><code>{{ e.outcome }}</code></td>
                  <td>{{ e.summary }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    </article>
  `,
})
export class AuditPage implements OnInit {
  private readonly api = inject(BackendApiService);
  private readonly session = inject(SessionConfigService);

  readonly loading = signal(false);
  readonly entries = signal<BackendAuditEntryDto[]>([]);
  readonly error = signal<NormalizedApiError | null>(null);
  readonly statusFilter = signal<StatusFilter>('all');
  readonly searchText = signal('');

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

  ngOnInit(): void {
    if (this.session.isConfigured()) {
      void this.loadAudit();
    }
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

