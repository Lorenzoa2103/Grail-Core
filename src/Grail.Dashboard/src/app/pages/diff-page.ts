import { DatePipe } from '@angular/common';
import { Component, OnInit, inject, signal } from '@angular/core';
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

@Component({
  selector: 'app-diff-page',
  standalone: true,
  imports: [DatePipe, FormsModule],
  template: `
    <section class="page-header">
      <div>
        <h2>Diff tra Snapshot</h2>
        <p class="muted">
          Scarica due report cifrati dal backend, li decifra localmente nel browser e mostra cosa è
          cambiato.
        </p>
      </div>
      <div class="actions">
        <button class="btn" type="button" (click)="loadList()" [disabled]="loading()">
          Aggiorna elenco
        </button>
      </div>
    </section>

    @if (error(); as err) {
      <div class="alert" [class.alert-warn]="err.kind === 'rate_limited'" [class.alert-danger]="err.kind !== 'rate_limited'">
        <strong>{{ err.errorCode }}</strong>: {{ err.message }}
      </div>
    }

    <article class="card">
      @if (reports().length < 2) {
        <p class="muted">
          Servono almeno 2 report cifrati sul backend per calcolare un diff (trovati:
          {{ reports().length }}).
        </p>
      } @else {
        <form class="diff-controls" (ngSubmit)="runDiff()">
          <label>
            <span>Report base (Da)</span>
            <select name="fromId" [ngModel]="fromId()" (ngModelChange)="fromId.set($event)">
              @for (r of reports(); track r.id) {
                <option [value]="r.id">
                  #{{ r.sequence }} — {{ r.captured_utc | date: 'yyyy-MM-dd HH:mm' : 'UTC' }} UTC ({{ r.snapshot_id }})
                </option>
              }
            </select>
          </label>

          <label>
            <span>Report target (A)</span>
            <select name="toId" [ngModel]="toId()" (ngModelChange)="toId.set($event)">
              @for (r of reports(); track r.id) {
                <option [value]="r.id">
                  #{{ r.sequence }} — {{ r.captured_utc | date: 'yyyy-MM-dd HH:mm' : 'UTC' }} UTC ({{ r.snapshot_id }})
                </option>
              }
            </select>
          </label>

          <label>
            <span>Passphrase di recovery (solo in memoria)</span>
            <input
              type="password"
              name="diffPassphrase"
              [ngModel]="passphraseInput()"
              (ngModelChange)="passphraseInput.set($event)"
              placeholder="Passphrase per decifrare entrambi"
              autocomplete="off"
            />
          </label>

          <div class="align-end">
            <button class="btn primary" type="submit" [disabled]="comparing()">
              {{ comparing() ? 'Decifratura e calcolo diff...' : 'Calcola Diff' }}
            </button>
          </div>
        </form>
      }

      @if (cryptoError(); as cerr) {
        <div class="alert alert-danger mt-sm">{{ cerr }}</div>
      }
    </article>

    @if (diff(); as d) {
      <article class="card mt">
        <div class="card-head">
          <h3>
            Risultato Diff: <code>{{ d.fromSnapshotId }}</code> → <code>{{ d.toSnapshotId }}</code>
          </h3>
          <div class="badges">
            <span class="badge badge-ok">+{{ d.addedCount }} aggiunti</span>
            <span class="badge badge-danger">-{{ d.removedCount }} rimossi</span>
            <span class="badge badge-warn">~{{ d.changedCount }} modificati</span>
          </div>
        </div>

        @if (d.items.length === 0) {
          <p class="muted">Nessun cambiamento rilevante rilevato tra i due snapshot.</p>
        } @else {
          <div class="table-wrap">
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
  `,
})
export class DiffPage implements OnInit {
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

  ngOnInit(): void {
    if (this.session.isConfigured()) {
      void this.loadList();
    }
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
        this.cryptoError.set(`Report base: ${fromRes.errorMessage ?? 'decifratura fallita.'}`);
        return;
      }

      const toRes = await this.crypto.decryptAndVerify(toRec.envelope, pass);
      if (!toRes.ok || !toRes.snapshot) {
        this.cryptoError.set(`Report target: ${toRes.errorMessage ?? 'decifratura fallita.'}`);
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

