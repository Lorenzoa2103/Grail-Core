import { DatePipe } from '@angular/common';
import { Component, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';
import {
  EncryptedReportMetadataDto,
  NormalizedApiError,
  SnapshotDiffSummary,
} from '../models/backend.models';
import { BackendApiService } from '../services/backend-api.service';
import { ReportCryptoService } from '../services/report-crypto.service';
import { SessionConfigService } from '../services/session-config.service';
import { SnapshotDiffService } from '../services/snapshot-diff.service';
import { SkeletonCardComponent } from '../ui/skeleton-card.component';

@Component({
  selector: 'app-diff-page',
  standalone: true,
  imports: [DatePipe, FormsModule, SkeletonCardComponent],
  template: `
    <div class="page-enter space-y-4">
      <section class="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 class="m-0 text-xl font-bold text-[var(--fg-primary)]">Confronto modifiche</h2>
          <p class="m-0 mt-1 text-sm text-[var(--fg-secondary)]">
            Scegli due report del PC per vedere in modo chiaro quali app, servizi o impostazioni sono cambiati.
          </p>
        </div>
        <button class="grail-btn" type="button" (click)="loadList()" [disabled]="loading()">
          Aggiorna elenco
        </button>
      </section>

      @if (error(); as err) {
        <div class="alert" [class.alert-warn]="err.kind === 'rate_limited'" [class.alert-danger]="err.kind !== 'rate_limited'">
          {{ err.message }}
        </div>
      }

      @if (loading() && reports().length === 0) {
        <app-skeleton-card caption="Caricamento report disponibili..." [rows]="3" />
      } @else {
        <article class="grail-card p-5">
          @if (reports().length < 2) {
            <p class="m-0 text-sm text-[var(--fg-secondary)]">
              Servono almeno 2 report salvati per vedere cosa è cambiato (al momento presenti: {{ reports().length }}).
            </p>
          } @else {
            <form class="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4 lg:items-end" (ngSubmit)="runDiff()">
              <label class="flex flex-col gap-1 text-xs font-medium text-[var(--fg-secondary)]">
                <span>Report precedente (Da)</span>
                <select class="grail-input" name="fromId" [ngModel]="fromId()" (ngModelChange)="fromId.set($event)">
                  @for (r of reports(); track r.id) {
                    <option [value]="r.id">
                      #{{ r.sequence }} — {{ r.captured_utc | date: 'dd/MM/yyyy HH:mm' : 'UTC' }} UTC
                    </option>
                  }
                </select>
              </label>

              <label class="flex flex-col gap-1 text-xs font-medium text-[var(--fg-secondary)]">
                <span>Report recente (A)</span>
                <select class="grail-input" name="toId" [ngModel]="toId()" (ngModelChange)="toId.set($event)">
                  @for (r of reports(); track r.id) {
                    <option [value]="r.id">
                      #{{ r.sequence }} — {{ r.captured_utc | date: 'dd/MM/yyyy HH:mm' : 'UTC' }} UTC
                    </option>
                  }
                </select>
              </label>

              <label class="flex flex-col gap-1 text-xs font-medium text-[var(--fg-secondary)]">
                <span>Frase segreta di recupero</span>
                <input
                  class="grail-input"
                  type="password"
                  name="diffPassphrase"
                  [ngModel]="passphraseInput()"
                  (ngModelChange)="passphraseInput.set($event)"
                  placeholder="Frase segreta per aprire i report"
                  autocomplete="off"
                />
              </label>

              <div>
                <button class="grail-btn grail-btn-primary w-full" type="submit" [disabled]="comparing()">
                  {{ comparing() ? 'Confronto in corso...' : 'Confronta report' }}
                </button>
              </div>
            </form>
          }

          @if (comparing()) {
            <div class="mt-4">
              <app-skeleton-card caption="Apertura e confronto dei due report..." [rows]="4" />
            </div>
          }

          @if (cryptoError(); as cerr) {
            <div class="alert alert-danger mt-3">{{ cerr }}</div>
          }
        </article>
      }

      @if (diff(); as d) {
        <article class="grail-card p-5">
          <div class="mb-3 flex flex-wrap items-center justify-between gap-2">
            <h3 class="m-0 text-base font-semibold text-[var(--fg-primary)]">
              Modifiche rilevate: <code>{{ d.fromSnapshotId }}</code> → <code>{{ d.toSnapshotId }}</code>
            </h3>
            <div class="flex flex-wrap items-center gap-1.5">
              <span class="badge badge-ok">+{{ d.addedCount }} aggiunti</span>
              <span class="badge badge-danger">-{{ d.removedCount }} rimossi</span>
              <span class="badge badge-warn">~{{ d.changedCount }} modificati</span>
            </div>
          </div>

          @if (d.items.length === 0) {
            <p class="m-0 text-sm text-[var(--fg-secondary)]">
              Nessun cambiamento rilevante tra i due report selezionati.
            </p>
          } @else {
            <div class="overflow-x-auto">
              <table>
                <thead>
                  <tr>
                    <th>Tipo</th>
                    <th>Sezione</th>
                    <th>Elemento</th>
                    <th>Dettaglio</th>
                  </tr>
                </thead>
                <tbody>
                  @for (item of d.items; track $index) {
                    <tr>
                      <td>
                        <span
                          class="badge"
                          [class.badge-ok]="item.kind === 'added'"
                          [class.badge-danger]="item.kind === 'removed'"
                          [class.badge-warn]="item.kind === 'changed'"
                        >
                          {{ item.kind === 'added' ? '+ Aggiunto' : item.kind === 'removed' ? '- Rimosso' : '~ Modificato' }}
                        </span>
                      </td>
                      <td>{{ item.section }}</td>
                      <td><code>{{ item.name }}</code></td>
                      <td>{{ item.detail }}</td>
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
export class DiffPage {
  private readonly api = inject(BackendApiService);
  private readonly crypto = inject(ReportCryptoService);
  private readonly diffEngine = inject(SnapshotDiffService);
  private readonly session = inject(SessionConfigService);
  private readonly route = inject(ActivatedRoute);

  readonly loading = signal(false);
  readonly comparing = signal(false);
  readonly reports = signal<EncryptedReportMetadataDto[]>([]);
  readonly fromId = signal('');
  readonly toId = signal('');
  readonly passphraseInput = signal(this.session.recoveryPassphrase());
  readonly error = signal<NormalizedApiError | null>(null);
  readonly cryptoError = signal<string | null>(null);
  readonly diff = signal<SnapshotDiffSummary | null>(null);
  private lastLoadedContext = '';

  constructor() {
    effect(() => {
      const configured = this.session.isConfigured();
      const contextKey = `${this.session.backendUrl()}|${this.session.deviceId()}`;
      if (!configured) {
        this.lastLoadedContext = '';
        this.reports.set([]);
        this.diff.set(null);
        return;
      }

      if (contextKey !== this.lastLoadedContext) {
        this.lastLoadedContext = contextKey;
        void this.loadList();
      }
    });
  }

  async loadList(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const items = await this.api.listReports(50);
      this.reports.set(items);
      if (items.length >= 2) {
        const queryTo = this.route.snapshot.queryParamMap.get('to');
        const target = items.find((x) => x.id === queryTo) ?? items[0];
        const base = items.find((x) => x.id !== target.id) ?? items[1];
        this.toId.set(target.id);
        this.fromId.set(base.id);
      }
    } catch (err) {
      this.error.set(this.api.normalizeError(err));
    } finally {
      this.loading.set(false);
    }
  }

  async runDiff(): Promise<void> {
    if (!this.fromId() || !this.toId()) return;
    if (this.fromId() === this.toId()) {
      this.cryptoError.set('Seleziona due report diversi per il confronto.');
      return;
    }

    this.comparing.set(true);
    this.error.set(null);
    this.cryptoError.set(null);
    this.diff.set(null);

    try {
      const [fromRec, toRec] = await Promise.all([
        this.api.getReportById(this.fromId()),
        this.api.getReportById(this.toId()),
      ]);

      const pass = this.passphraseInput();
      const fromRes = await this.crypto.decryptAndVerify(fromRec.envelope, pass);
      if (!fromRes.ok || !fromRes.snapshot) {
        this.cryptoError.set(`Report precedente: ${fromRes.errorMessage ?? 'impossibile aprire il report.'}`);
        return;
      }

      const toRes = await this.crypto.decryptAndVerify(toRec.envelope, pass);
      if (!toRes.ok || !toRes.snapshot) {
        this.cryptoError.set(`Report recente: ${toRes.errorMessage ?? 'impossibile aprire il report.'}`);
        return;
      }

      this.session.setRecoveryPassphrase(pass);
      this.diff.set(this.diffEngine.compare(fromRes.snapshot, toRes.snapshot));
    } catch (err) {
      this.error.set(this.api.normalizeError(err));
    } finally {
      this.comparing.set(false);
    }
  }
}
