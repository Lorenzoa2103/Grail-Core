import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import {
  EncryptedReportRecordDto,
  HealthResponseDto,
  NormalizedApiError,
  SystemSnapshot,
} from '../models/backend.models';
import { BackendApiService } from '../services/backend-api.service';
import { ReportCryptoService } from '../services/report-crypto.service';
import { SessionConfigService } from '../services/session-config.service';

@Component({
  selector: 'app-status-page',
  standalone: true,
  imports: [DatePipe, DecimalPipe, FormsModule, RouterLink],
  template: `
    <section class="page-header">
      <div>
        <h2>Stato PC &amp; Backend</h2>
        <p class="muted">
          Verifica lo stato del backend e decifra localmente l'ultimo report cifrato nel browser.
        </p>
      </div>
      <div class="actions">
        <button class="btn primary" type="button" (click)="refresh()" [disabled]="loading()">
          {{ loading() ? 'Aggiornamento...' : 'Aggiorna stato' }}
        </button>
      </div>
    </section>

    @if (error(); as err) {
      <div class="alert" [class.alert-warn]="err.kind === 'rate_limited'" [class.alert-danger]="err.kind !== 'rate_limited'">
        <strong>{{ err.errorCode }}</strong>: {{ err.message }}
      </div>
    }

    <div class="grid-2">
      <article class="card">
        <div class="card-head">
          <h3>Backend Health (<code>/health</code>)</h3>
          @if (health(); as h) {
            <span class="badge" [class.badge-ok]="h.status === 'healthy'" [class.badge-danger]="h.status !== 'healthy'">
              {{ h.status }}
            </span>
          } @else {
            <span class="badge badge-neutral">Non verificato</span>
          }
        </div>
        @if (health(); as h) {
          <dl class="kv">
            <dt>Servizio</dt>
            <dd>{{ h.service }}</dd>
            <dt>Versione</dt>
            <dd>{{ h.version }}</dd>
            <dt>Timestamp UTC</dt>
            <dd>{{ h.timestamp_utc | date: 'yyyy-MM-dd HH:mm:ss' : 'UTC' }} UTC</dd>
          </dl>
        } @else {
          <p class="muted">Inserisci l'URL del backend in alto e clicca <em>Aggiorna stato</em>.</p>
        }
      </article>

      <article class="card">
        <div class="card-head">
          <h3>Ultimo Report Cifrato</h3>
          @if (latestRecord(); as rec) {
            <span class="badge badge-ok">Seq #{{ rec.envelope.sequence }}</span>
          } @else {
            <span class="badge badge-neutral">Nessun report</span>
          }
        </div>
        @if (latestRecord(); as rec) {
          <dl class="kv">
            <dt>Dispositivo</dt>
            <dd><code>{{ rec.device_id }}</code></dd>
            <dt>Snapshot ID</dt>
            <dd><code>{{ rec.envelope.snapshot_id }}</code></dd>
            <dt>Catturato UTC</dt>
            <dd>{{ rec.envelope.captured_utc | date: 'yyyy-MM-dd HH:mm:ss' : 'UTC' }} UTC</dd>
            <dt>Formato</dt>
            <dd><code>{{ rec.envelope.cipher.algorithm }}</code> ({{ rec.envelope.kdf.algorithm }})</dd>
            <dt>Chain Hash</dt>
            <dd><code>{{ rec.envelope.chain_hash.slice(0, 16) }}…</code></dd>
          </dl>
        } @else {
          <p class="muted">
            Il backend non conserva mai report in chiaro. Quando l'app PC sincronizza un report
            cifrato, i suoi metadati appariranno qui.
          </p>
        }
      </article>
    </div>

    @if (latestRecord()) {
      <article class="card mt">
        <div class="card-head">
          <h3>Decifratura Client-Side (Zero Cleartext sul Backend)</h3>
          @if (decryptedSnapshot()) {
            <span class="badge badge-ok">Decifrato &amp; Hash Chain Verificata</span>
          } @else {
            <span class="badge badge-warn">Cifrato (AES-256-GCM)</span>
          }
        </div>
        <p class="muted small">
          La passphrase di recovery rimane solo nella memoria del browser, non viene mai salvata né
          inviata al backend.
        </p>
        <form class="inline-form" (ngSubmit)="decryptLatest()">
          <input
            type="password"
            name="passphrase"
            [ngModel]="passphraseInput()"
            (ngModelChange)="passphraseInput.set($event)"
            placeholder="Passphrase di recovery (solo in memoria)"
            autocomplete="off"
          />
          <button class="btn primary" type="submit" [disabled]="decrypting()">
            {{ decrypting() ? 'Decifratura PBKDF2...' : 'Decifra in locale' }}
          </button>
          @if (session.hasPassphrase() || decryptedSnapshot()) {
            <button class="btn" type="button" (click)="lockDecrypted()">Blocca / Pulisci</button>
          }
        </form>
        @if (decryptError(); as derr) {
          <div class="alert alert-danger mt-sm">{{ derr }}</div>
        }
      </article>
    }

    @if (decryptedSnapshot(); as snap) {
      <div class="grid-2 mt">
        <article class="card">
          <h3>Hardware &amp; Sistema</h3>
          <dl class="kv">
            <dt>OS</dt>
            <dd>{{ snap.windows_build.product_name }} {{ snap.windows_build.display_version }} (Build {{ snap.windows_build.current_build }}.{{ snap.windows_build.ubr ?? 0 }})</dd>
            <dt>CPU</dt>
            <dd>{{ snap.hardware.cpu_name }} ({{ snap.hardware.logical_processors }} core logici, {{ snap.hardware.architecture }})</dd>
            <dt>RAM</dt>
            <dd>
              @if (snap.hardware.total_memory_mb) {
                {{ (snap.hardware.total_memory_mb / 1024) | number: '1.1-1' }} GB totali
                @if (snap.hardware.available_memory_mb !== null) {
                  ({{ (snap.hardware.available_memory_mb / 1024) | number: '1.1-1' }} GB liberi)
                }
              } @else {
                n/d
              }
            </dd>
            <dt>GPU</dt>
            <dd>{{ snap.hardware.gpus.join(', ') || 'n/d' }}</dd>
            <dt>Uptime</dt>
            <dd>{{ snap.windows_build.uptime_minutes | number: '1.0-0' }} min</dd>
            <dt>Redatto</dt>
            <dd>{{ snap.redacted ? 'Sì (dati sensibili redatti)' : 'No' }}</dd>
          </dl>
        </article>

        <article class="card">
          <h3>Riepilogo Sezioni</h3>
          <div class="stat-grid">
            <div class="stat-box">
              <span class="stat-val">{{ snap.disks.length }}</span>
              <span class="stat-label">Dischi</span>
            </div>
            <div class="stat-box">
              <span class="stat-val">{{ snap.installed_apps.length }}</span>
              <span class="stat-label">App installate</span>
            </div>
            <div class="stat-box">
              <span class="stat-val">{{ snap.services.length }}</span>
              <span class="stat-label">Servizi</span>
            </div>
            <div class="stat-box">
              <span class="stat-val">{{ snap.drivers.length }}</span>
              <span class="stat-label">Driver</span>
            </div>
            <div class="stat-box">
              <span class="stat-val">{{ snap.network.length }}</span>
              <span class="stat-label">Interfacce rete</span>
            </div>
            <div class="stat-box" [class.stat-alert]="snap.recent_errors.length > 0">
              <span class="stat-val">{{ snap.recent_errors.length }}</span>
              <span class="stat-label">Errori recenti</span>
            </div>
          </div>
          <div class="mt-sm">
            <a class="btn" routerLink="/diff">Confronta con un altro report →</a>
          </div>
        </article>
      </div>

      @if (snap.disks.length > 0) {
        <article class="card mt">
          <h3>Dischi</h3>
          <div class="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Unità</th>
                  <th>Tipo / FS</th>
                  <th>Totale</th>
                  <th>Libero</th>
                  <th>Utilizzo</th>
                </tr>
              </thead>
              <tbody>
                @for (d of snap.disks; track d.name) {
                  <tr>
                    <td><code>{{ d.name }}</code></td>
                    <td>{{ d.drive_type }} / {{ d.format }}</td>
                    <td>{{ d.total_gb | number: '1.1-1' }} GB</td>
                    <td>{{ d.free_gb | number: '1.1-1' }} GB</td>
                    <td>
                      <div class="bar-wrap">
                        <div class="bar-fill" [style.width.%]="d.used_percent" [class.bar-high]="d.used_percent >= 85"></div>
                      </div>
                      <span class="small">{{ d.used_percent | number: '1.0-1' }}%</span>
                    </td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        </article>
      }

      @if (snap.recent_errors.length > 0) {
        <article class="card mt">
          <h3>Errori Recenti Event Log ({{ snap.recent_errors.length }})</h3>
          <div class="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>UTC</th>
                  <th>Log</th>
                  <th>Origine / ID</th>
                  <th>Messaggio</th>
                </tr>
              </thead>
              <tbody>
                @for (e of snap.recent_errors.slice(0, 15); track $index) {
                  <tr>
                    <td class="nowrap">{{ e.time_utc | date: 'yyyy-MM-dd HH:mm' : 'UTC' }}</td>
                    <td><span class="badge badge-danger">{{ e.log_name }}</span></td>
                    <td>{{ e.source }} (#{{ e.event_id }})</td>
                    <td>{{ e.message }}</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
        </article>
      }
    }
  `,
})
export class StatusPage implements OnInit {
  readonly session = inject(SessionConfigService);
  private readonly api = inject(BackendApiService);
  private readonly crypto = inject(ReportCryptoService);

  readonly loading = signal(false);
  readonly health = signal<HealthResponseDto | null>(null);
  readonly latestRecord = signal<EncryptedReportRecordDto | null>(null);
  readonly error = signal<NormalizedApiError | null>(null);

  readonly passphraseInput = signal(this.session.recoveryPassphrase());
  readonly decrypting = signal(false);
  readonly decryptError = signal<string | null>(null);
  readonly decryptedSnapshot = signal<SystemSnapshot | null>(null);

  ngOnInit(): void {
    if (this.session.hasBackendUrl()) {
      void this.refresh();
    }
  }

  async refresh(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    this.decryptError.set(null);

    try {
      const h = await this.api.getHealth();
      this.health.set(h);
    } catch (err) {
      this.health.set(null);
      this.error.set(this.api.normalizeError(err));
      this.loading.set(false);
      return;
    }

    if (!this.session.isConfigured()) {
      this.latestRecord.set(null);
      this.loading.set(false);
      return;
    }

    try {
      const latest = await this.api.getLatestReport();
      this.latestRecord.set(latest);
      if (this.session.hasPassphrase()) {
        this.passphraseInput.set(this.session.recoveryPassphrase());
        await this.decryptLatest();
      }
    } catch (err) {
      const normalized = this.api.normalizeError(err);
      if (normalized.kind === 'not_found') {
        this.latestRecord.set(null);
        this.decryptedSnapshot.set(null);
      } else {
        this.error.set(normalized);
      }
    } finally {
      this.loading.set(false);
    }
  }

  async decryptLatest(): Promise<void> {
    const rec = this.latestRecord();
    if (!rec) return;

    const pass = this.passphraseInput();
    this.decrypting.set(true);
    this.decryptError.set(null);

    try {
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

  lockDecrypted(): void {
    this.session.clearRecoveryPassphrase();
    this.passphraseInput.set('');
    this.decryptedSnapshot.set(null);
    this.decryptError.set(null);
  }
}

