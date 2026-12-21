import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { NgIcon, provideIcons } from '@ng-icons/core';
import {
  lucideFileLock2,
  lucideGitCompareArrows,
  lucideInfo,
  lucideRefreshCw,
  lucideShieldCheck,
} from '@ng-icons/lucide';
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
  imports: [DatePipe, DecimalPipe, FormsModule, NgIcon, SkeletonCardComponent],
  viewProviders: [
    provideIcons({
      lucideFileLock2,
      lucideGitCompareArrows,
      lucideInfo,
      lucideRefreshCw,
      lucideShieldCheck,
    }),
  ],
  template: `
    <div class="page-enter space-y-4">
      <section class="flex flex-wrap items-center justify-between gap-3">
        <div class="min-w-0">
          <h2 class="m-0 text-xl font-bold text-[var(--fg-primary)]">Report del PC</h2>
          <p class="m-0 mt-1 text-sm text-[var(--fg-secondary)]">
            Tutti i report protetti ricevuti dal tuo computer. Puoi aprirne uno in qualsiasi momento con la tua frase segreta.
          </p>
        </div>
        <button class="grail-btn grail-btn-primary" type="button" (click)="loadReports()" [disabled]="loading()">
          <ng-icon name="lucideRefreshCw" size="15" [class.animate-spin]="loading()" aria-hidden="true" />
          <span>{{ loading() ? 'Caricamento...' : 'Aggiorna elenco' }}</span>
        </button>
      </section>

      <!-- Scheda unica esplicativa (coerente con la scheda Report dell'app WPF) -->
      <article class="grail-card p-4 sm:p-5" aria-label="Cos'è il report">
        <div class="flex items-start gap-2.5">
          <span class="grail-icon-pill mt-0.5">
            <ng-icon name="lucideInfo" size="16" aria-hidden="true" />
          </span>
          <div class="min-w-0 space-y-2.5">
            <div>
              <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Cos'è il report e cosa contiene</h3>
              <p class="m-0 mt-1 text-xs leading-relaxed text-[var(--fg-secondary)]">
                Il report è una fotografia sicura dello stato del tuo PC, utile se Windows si blocca o per capire cosa è cambiato dopo un aggiornamento. Ogni report viene creato dall'app Grail (scheda Report) e cifrato prima di lasciare il computer.
              </p>
            </div>
            <div class="grid gap-2.5 text-xs sm:grid-cols-2">
              <div class="rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3">
                <span class="block font-semibold text-[var(--fg-primary)]">Cosa include</span>
                <p class="m-0 mt-1 leading-relaxed text-[var(--fg-secondary)]">
                  Versione di Windows, processore, dischi, app installate, driver, servizi, errori recenti e modifiche rispetto al report precedente.
                </p>
              </div>
              <div class="rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3">
                <span class="inline-flex items-center gap-1.5 font-semibold text-[var(--fg-primary)]">
                  <ng-icon name="lucideShieldCheck" size="14" class="text-[var(--ok)]" aria-hidden="true" />
                  <span>Cosa non include mai</span>
                </span>
                <p class="m-0 mt-1 leading-relaxed text-[var(--fg-secondary)]">
                  Nessuna password, chiave di accesso, file personale, foto o conversazione di Grail Chat. La lettura avviene solo sul tuo dispositivo.
                </p>
              </div>
            </div>
          </div>
        </div>
      </article>

      @if (!session.isConfigured()) {
        <div class="alert alert-warn" role="status">
          Inserisci l'indirizzo del server e la tua chiave di accesso qui sopra per caricare i report dal PC.
        </div>
      }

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
            <div class="space-y-1.5 text-sm text-[var(--fg-secondary)]">
              <p class="m-0">
                Nessun report disponibile sul server al momento
                @if (session.deviceId().trim()) {
                  per il nome PC <code>{{ session.deviceId().trim() }}</code>
                }.
              </p>
              <p class="m-0 text-xs">
                Premi <strong>Acquisisci report</strong> nella scheda Report dell'app Grail sul tuo PC (con collegamento al server e frase segreta configurati) per inviarlo qui. Se il server gratuito si è riavviato, basta acquisire o inviare di nuovo un report (lo storico permanente resta su GitHub se attivo).
              </p>
            </div>
          } @else {
            <!-- Vista smartphone a schede impilate (zero sovrapposizioni) -->
            <div class="space-y-2.5 sm:hidden">
              @for (item of reports(); track item.id) {
                <div class="rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3.5">
                  <div class="flex items-center justify-between gap-2">
                    <span class="badge badge-neutral">Report #{{ item.sequence }}</span>
                    <span class="text-xs text-[var(--fg-secondary)]">{{ (item.payload_bytes / 1024) | number: '1.1-1' }} KB</span>
                  </div>
                  <p class="m-0 mt-2 text-xs text-[var(--fg-secondary)]">
                    {{ item.captured_utc | date: 'dd/MM/yyyy HH:mm' : 'UTC' }} UTC · <code>{{ item.device_id }}</code>
                  </p>
                  <button class="grail-btn mt-2.5 w-full py-1.5 text-xs" type="button" (click)="inspectReport(item)">
                    <ng-icon name="lucideFileLock2" size="14" aria-hidden="true" />
                    <span>Apri dettaglio</span>
                  </button>
                </div>
              }
            </div>

            <!-- Vista tablet/desktop a tabella -->
            <div class="hidden overflow-x-auto sm:block">
              <table>
                <thead>
                  <tr>
                    <th>Report</th>
                    <th>Dispositivo</th>
                    <th>Codice</th>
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
            <div class="flex flex-wrap items-center gap-2">
              @if (reports().length >= 2) {
                <button class="grail-btn px-2.5 py-1 text-xs" type="button" (click)="openInDiff(rec.id)">
                  <ng-icon name="lucideGitCompareArrows" size="14" aria-hidden="true" />
                  <span>Confronta modifiche</span>
                </button>
              }
              <button class="grail-btn px-2.5 py-1 text-xs" type="button" (click)="closeDetail()">Chiudi</button>
            </div>
          </div>

          <dl class="m-0 grid grid-cols-1 gap-x-3 gap-y-1.5 text-sm sm:grid-cols-[135px_1fr]">
            <dt class="text-[var(--fg-secondary)]">Ricevuto il</dt>
            <dd class="m-0">{{ rec.received_utc | date: 'dd/MM/yyyy HH:mm:ss' : 'UTC' }} UTC</dd>
            <dt class="text-[var(--fg-secondary)]">Firma integrità</dt>
            <dd class="m-0 break-all"><code>{{ rec.envelope.chain_hash.slice(0, 24) }}…</code></dd>
          </dl>

          <form class="mt-4 flex flex-col gap-2.5 sm:flex-row sm:items-center" (ngSubmit)="decryptSelected()">
            <input
              class="grail-input min-w-0 w-full sm:flex-1"
              type="password"
              name="reportPassphrase"
              aria-label="Frase segreta di recupero"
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
            <dl class="m-0 mt-3 grid grid-cols-1 gap-x-3 gap-y-1.5 text-sm sm:grid-cols-[120px_1fr]">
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
export class ReportsPage {
  private readonly api = inject(BackendApiService);
  private readonly crypto = inject(ReportCryptoService);
  readonly session = inject(SessionConfigService);
  private readonly router = inject(Router);

  readonly loading = signal(false);
  readonly reports = signal<EncryptedReportMetadataDto[]>([]);
  readonly error = signal<NormalizedApiError | null>(null);

  readonly selectedRecord = signal<EncryptedReportRecordDto | null>(null);
  readonly passphraseInput = signal(this.session.recoveryPassphrase());
  readonly decrypting = signal(false);
  readonly decryptError = signal<string | null>(null);
  readonly decryptedSnapshot = signal<SystemSnapshot | null>(null);
  private lastLoadedContext = '';

  constructor() {
    effect(() => {
      const configured = this.session.isConfigured();
      const contextKey = `${this.session.backendUrl()}|${this.session.deviceId()}`;
      if (!configured) {
        this.lastLoadedContext = '';
        this.reports.set([]);
        this.selectedRecord.set(null);
        this.decryptedSnapshot.set(null);
        return;
      }

      if (contextKey !== this.lastLoadedContext) {
        this.lastLoadedContext = contextKey;
        void this.loadReports();
      }
    });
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
