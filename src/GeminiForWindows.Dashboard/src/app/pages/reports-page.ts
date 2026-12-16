import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import {
  EncryptedReportMetadataDto,
  EncryptedReportRecordDto,
  NormalizedApiError,
  SystemSnapshot,
} from '../models/backend.models';
import { BackendApiService } from '../services/backend-api.service';
import { ReportCryptoService } from '../services/report-crypto.service';
import { SessionConfigService } from '../services/session-config.service';

@Component({
  selector: 'app-reports-page',
  standalone: true,
  imports: [DatePipe, DecimalPipe, FormsModule],
  template: `
    <section class="page-header">
      <div>
        <h2>Elenco Report Cifrati</h2>
        <p class="muted">
          Metadati della catena hash salvati sul backend (<code>GET /api/reports</code>). Nessun
          report in chiaro viene mai trasmesso.
        </p>
      </div>
      <div class="actions">
        <button class="btn primary" type="button" (click)="loadReports()" [disabled]="loading()">
          {{ loading() ? 'Caricamento...' : 'Ricarica elenco' }}
        </button>
      </div>
    </section>

    @if (error(); as err) {
      <div class="alert" [class.alert-warn]="err.kind === 'rate_limited'" [class.alert-danger]="err.kind !== 'rate_limited'">
        <strong>{{ err.errorCode }}</strong>: {{ err.message }}
      </div>
    }

    <article class="card">
      @if (reports().length === 0 && !loading()) {
        <p class="muted">
          Nessun report cifrato disponibile. Verifica la connessione (URL + API key ruolo
          <code>client</code>) o sincronizza uno snapshot dall'app PC.
        </p>
      } @else {
        <div class="table-wrap">
          <table>
            <thead>
              <tr>
                <th>Seq</th>
                <th>Dispositivo</th>
                <th>Snapshot ID</th>
                <th>Catturato UTC</th>
                <th>Dimensione</th>
                <th>Chain Hash</th>
                <th>Azioni</th>
              </tr>
            </thead>
            <tbody>
              @for (item of reports(); track item.id) {
                <tr>
                  <td><span class="badge badge-neutral">#{{ item.sequence }}</span></td>
                  <td><code>{{ item.device_id }}</code></td>
                  <td><code>{{ item.snapshot_id }}</code></td>
                  <td class="nowrap">{{ item.captured_utc | date: 'yyyy-MM-dd HH:mm:ss' : 'UTC' }}</td>
                  <td>{{ (item.payload_bytes / 1024) | number: '1.1-1' }} KB</td>
                  <td><code>{{ item.chain_hash.slice(0, 14) }}…</code></td>
                  <td class="nowrap">
                    <button class="btn btn-sm" type="button" (click)="inspectReport(item)">
                      Ispeziona
                    </button>
                  </td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    </article>

    @if (selectedRecord(); as rec) {
      <article class="card mt">
        <div class="card-head">
          <h3>Dettaglio Report #{{ rec.envelope.sequence }} (<code>{{ rec.envelope.snapshot_id }}</code>)</h3>
          <div class="actions">
            @if (reports().length >= 2) {
              <button class="btn btn-sm" type="button" (click)="openInDiff(rec.id)">
                Apri in Diff
              </button>
            }
            <button class="btn btn-sm" type="button" (click)="closeDetail()">Chiudi</button>
          </div>
        </div>

        <dl class="kv">
          <dt>ID Backend</dt>
          <dd><code>{{ rec.id }}</code></dd>
          <dt>Ricevuto UTC</dt>
          <dd>{{ rec.received_utc | date: 'yyyy-MM-dd HH:mm:ss' : 'UTC' }} UTC</dd>
          <dt>Content SHA-256</dt>
          <dd><code>{{ rec.envelope.content_sha256 }}</code></dd>
          <dt>Previous Chain Hash</dt>
          <dd><code>{{ rec.envelope.previous_chain_hash }}</code></dd>
          <dt>Chain Hash</dt>
          <dd><code>{{ rec.envelope.chain_hash }}</code></dd>
        </dl>

        <form class="inline-form mt-sm" (ngSubmit)="decryptSelected()">
          <input
            type="password"
            name="reportPassphrase"
            [ngModel]="passphraseInput()"
            (ngModelChange)="passphraseInput.set($event)"
            placeholder="Passphrase di recovery (decifratura locale)"
            autocomplete="off"
          />
          <button class="btn primary" type="submit" [disabled]="decrypting()">
            {{ decrypting() ? 'Decifratura...' : 'Decifra in locale' }}
          </button>
        </form>

        @if (decryptError(); as derr) {
          <div class="alert alert-danger mt-sm">{{ derr }}</div>
        }

        @if (decryptedSnapshot(); as snap) {
          <div class="alert alert-ok mt-sm">
            Decifratura AES-256-GCM e verifica SHA-256 / hash chain completate in locale.
          </div>
          <dl class="kv mt-sm">
            <dt>Windows</dt>
            <dd>{{ snap.windows_build.product_name }} {{ snap.windows_build.display_version }} (Build {{ snap.windows_build.current_build }})</dd>
            <dt>CPU</dt>
            <dd>{{ snap.hardware.cpu_name }}</dd>
            <dt>Conteggi</dt>
            <dd>
              {{ snap.installed_apps.length }} app · {{ snap.services.length }} servizi ·
              {{ snap.drivers.length }} driver · {{ snap.disks.length }} dischi ·
              {{ snap.recent_errors.length }} errori recenti
            </dd>
          </dl>
        }
      </article>
    }
  `,
})
export class ReportsPage implements OnInit {
  private readonly api = inject(BackendApiService);
  private readonly crypto = inject(ReportCryptoService);
  private readonly session = inject(SessionConfigService);
  private readonly router = inject(Router);

  readonly loading = signal(false);
  readonly reports = signal<EncryptedReportMetadataDto[]>([]);
  readonly error = signal<NormalizedApiError | null>(null);

  readonly selectedRecord = signal<EncryptedReportRecordDto | null>(null);
  readonly passphraseInput = signal(this.session.recoveryPassphrase());
  readonly decrypting = signal(false);
  readonly decryptError = signal<string | null>(null);
  readonly decryptedSnapshot = signal<SystemSnapshot | null>(null);

  ngOnInit(): void {
    if (this.session.isConfigured()) {
      void this.loadReports();
    }
  }

  async loadReports(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const items = await this.api.listReports(50);
      this.reports.set(items);
    } catch (err) {
      this.error.set(this.api.normalizeError(err));
    } finally {
      this.loading.set(false);
    }
  }

  async inspectReport(meta: EncryptedReportMetadataDto): Promise<void> {
    this.error.set(null);
    this.decryptError.set(null);
    this.decryptedSnapshot.set(null);

    try {
      const rec = await this.api.getReportById(meta.id);
      this.selectedRecord.set(rec);
      if (this.session.hasPassphrase()) {
        this.passphraseInput.set(this.session.recoveryPassphrase());
        await this.decryptSelected();
      }
    } catch (err) {
      this.error.set(this.api.normalizeError(err));
    }
  }

  async decryptSelected(): Promise<void> {
    const rec = this.selectedRecord();
    if (!rec) return;

    this.decrypting.set(true);
    this.decryptError.set(null);
    try {
      const pass = this.passphraseInput();
      const res = await this.crypto.decryptAndVerify(rec.envelope, pass);
      if (!res.ok || !res.snapshot) {
        this.decryptedSnapshot.set(null);
        this.decryptError.set(res.errorMessage ?? 'Decifratura fallita.');
        return;
      }
      this.session.setRecoveryPassphrase(pass);
      this.decryptedSnapshot.set(res.snapshot);
    } finally {
      this.decrypting.set(false);
    }
  }

  openInDiff(targetId: string): void {
    void this.router.navigate(['/diff'], { queryParams: { to: targetId } });
  }

  closeDetail(): void {
    this.selectedRecord.set(null);
    this.decryptedSnapshot.set(null);
    this.decryptError.set(null);
  }
}

