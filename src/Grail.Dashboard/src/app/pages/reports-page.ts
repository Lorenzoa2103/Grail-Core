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
import { SkeletonCardComponent } from '../ui/skeleton-card.component';

@Component({
  selector: 'app-reports-page',
  standalone: true,
  imports: [DatePipe, DecimalPipe, FormsModule, SkeletonCardComponent],
  template: `
    <div class="page-enter space-y-4">
      <section class="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 class="m-0 text-xl font-bold text-[var(--fg-primary)]">Elenco Report</h2>
          <p class="m-0 mt-1 text-sm text-[var(--fg-secondary)]">
            Tutti i report protetti ricevuti dal tuo PC. Puoi aprirne uno in qualsiasi momento con la tua frase segreta.
          </p>
        </div>
        <button class="grail-btn grail-btn-primary" type="button" (click)="loadReports()" [disabled]="loading()">
          {{ loading() ? 'Caricamento...' : 'Aggiorna elenco' }}
        </button>
      </section>

      @if (error(); as err) {
        <div class="alert" [class.alert-warn]="err.kind === 'rate_limited'" [class.alert-danger]="err.kind !== 'rate_limited'">
          {{ err.message }}
        </div>
      }

      @if (loading() && reports().length === 0) {
        <app-skeleton-card caption="Recupero elenco report dal server..." [rows]="4" />
      } @else {
        <article class="grail-card p-5">
          @if (reports().length === 0) {
            <p class="m-0 text-sm text-[var(--fg-secondary)]">
              Nessun report disponibile. Verifica il collegamento in alto o crea un nuovo report dall'app Grail sul tuo PC.
            </p>
          } @else {
            <div class="overflow-x-auto">
              <table>
                <thead>
                  <tr>
                    <th>N.</th>
                    <th>Dispositivo</th>
                    <th>Codice report</th>
                    <th>Data</th>
                    <th>Dimensione</th>
                    <th>Azioni</th>
                  </tr>
                </thead>
                <tbody>
                  @for (item of reports(); track item.id) {
                    <tr>
                      <td><span class="badge badge-neutral">#{{ item.sequence }}</span></td>
                      <td><code>{{ item.device_id }}</code></td>
                      <td><code>{{ item.snapshot_id }}</code></td>
                      <td class="whitespace-nowrap">{{ item.captured_utc | date: 'dd/MM/yyyy HH:mm' : 'UTC' }} UTC</td>
                      <td>{{ (item.payload_bytes / 1024) | number: '1.1-1' }} KB</td>
                      <td class="whitespace-nowrap">
                        <button class="grail-btn px-2.5 py-1 text-xs" type="button" (click)="inspectReport(item)">
                          Apri dettaglio
                        </button>
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        </article>
      }

      @if (selectedRecord(); as rec) {
        <article class="grail-card p-5">
          <div class="mb-3 flex flex-wrap items-center justify-between gap-2">
            <h3 class="m-0 text-base font-semibold text-[var(--fg-primary)]">
              Report #{{ rec.envelope.sequence }} (<code>{{ rec.envelope.snapshot_id }}</code>)
            </h3>
            <div class="flex items-center gap-2">
              @if (reports().length >= 2) {
                <button class="grail-btn px-2.5 py-1 text-xs" type="button" (click)="openInDiff(rec.id)">
                  Confronta modifiche
                </button>
              }
              <button class="grail-btn px-2.5 py-1 text-xs" type="button" (click)="closeDetail()">Chiudi</button>
            </div>
          </div>

          <dl class="m-0 grid grid-cols-[135px_1fr] gap-x-3 gap-y-1.5 text-sm">
            <dt class="text-[var(--fg-secondary)]">Ricevuto il</dt>
            <dd class="m-0">{{ rec.received_utc | date: 'dd/MM/yyyy HH:mm:ss' : 'UTC' }} UTC</dd>
            <dt class="text-[var(--fg-secondary)]">Firma integrità</dt>
            <dd class="m-0 break-all"><code>{{ rec.envelope.chain_hash.slice(0, 24) }}…</code></dd>
          </dl>

          <form class="mt-4 flex flex-wrap items-center gap-2.5" (ngSubmit)="decryptSelected()">
            <input
              class="grail-input min-w-[240px] flex-1"
              type="password"
              name="reportPassphrase"
              [ngModel]="passphraseInput()"
              (ngModelChange)="passphraseInput.set($event)"
              placeholder="Inserisci la frase segreta di recupero"
              autocomplete="off"
            />
            <button class="grail-btn grail-btn-primary" type="submit" [disabled]="decrypting()">
              {{ decrypting() ? 'Apertura...' : 'Apri report' }}
            </button>
          </form>

          @if (decryptError(); as derr) {
            <div class="alert alert-danger mt-3">{{ derr }}</div>
          }

          @if (decryptedSnapshot(); as snap) {
            <div class="alert alert-ok mt-3">
              Report aperto e verificato correttamente sul tuo dispositivo.
            </div>
            <dl class="m-0 mt-3 grid grid-cols-[120px_1fr] gap-x-3 gap-y-1.5 text-sm">
              <dt class="text-[var(--fg-secondary)]">Windows</dt>
              <dd class="m-0">{{ snap.windows_build.product_name }} {{ snap.windows_build.display_version }} (Build {{ snap.windows_build.current_build }})</dd>
              <dt class="text-[var(--fg-secondary)]">Processore</dt>
              <dd class="m-0">{{ snap.hardware.cpu_name }}</dd>
              <dt class="text-[var(--fg-secondary)]">Elementi</dt>
              <dd class="m-0">
                {{ snap.installed_apps.length }} app · {{ snap.services.length }} servizi ·
                {{ snap.drivers.length }} driver · {{ snap.disks.length }} dischi ·
                {{ snap.recent_errors.length }} errori recenti
              </dd>
            </dl>
          }
        </article>
      }
    </div>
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
        this.decryptError.set(res.errorMessage ?? 'Impossibile aprire il report: controlla la frase segreta.');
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
