import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import {
  DevicePowerStatusDto,
  EncryptedReportRecordDto,
  HealthResponseDto,
  NormalizedApiError,
  RemoteChannelStatusDto,
  SystemSnapshot,
} from '../models/backend.models';
import { BackendApiService } from '../services/backend-api.service';
import { ReportCryptoService } from '../services/report-crypto.service';
import { SessionConfigService } from '../services/session-config.service';
import { HoldToConfirmButtonComponent } from '../ui/hold-to-confirm-button.component';
import { SkeletonCardComponent } from '../ui/skeleton-card.component';

@Component({
  selector: 'app-status-page',
  standalone: true,
  imports: [
    DatePipe,
    DecimalPipe,
    FormsModule,
    RouterLink,
    HoldToConfirmButtonComponent,
    SkeletonCardComponent,
  ],
  template: `
    <div class="page-enter space-y-4">
      <section class="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 class="m-0 text-xl font-bold text-[var(--fg-primary)]">Stato del PC</h2>
          <p class="m-0 mt-1 text-sm text-[var(--fg-secondary)]">
            Controlla lo stato del server e apri in sicurezza l'ultimo report ricevuto dal tuo computer.
          </p>
        </div>
        <button class="grail-btn grail-btn-primary" type="button" (click)="refresh()" [disabled]="loading()">
          {{ loading() ? 'Aggiornamento...' : 'Aggiorna stato' }}
        </button>
      </section>

      @if (error(); as err) {
        <div class="alert" [class.alert-warn]="err.kind === 'rate_limited'" [class.alert-danger]="err.kind !== 'rate_limited'">
          {{ err.message }}
        </div>
      }

      @if (loading() && !health()) {
        <div class="grid gap-4 md:grid-cols-3">
          <app-skeleton-card caption="Controllo stato del server..." [rows]="3" />
          <app-skeleton-card caption="Recupero ultimo stato noto del PC..." [rows]="3" />
          <app-skeleton-card caption="Recupero ultimo report del PC..." [rows]="4" />
        </div>
      } @else {
        <div class="grid gap-4 md:grid-cols-3">
          <article class="grail-card p-5">
            <div class="mb-3 flex items-center justify-between gap-2">
              <h3 class="m-0 text-base font-semibold text-[var(--fg-primary)]">Stato del server</h3>
              @if (health(); as h) {
                <span class="badge" [class.badge-ok]="h.status === 'healthy'" [class.badge-danger]="h.status !== 'healthy'">
                  {{ h.status === 'healthy' ? 'Online' : h.status }}
                </span>
              } @else {
                <span class="badge badge-neutral">Non verificato</span>
              }
            </div>
            @if (health(); as h) {
              <dl class="m-0 grid grid-cols-1 gap-x-3 gap-y-1.5 text-sm sm:grid-cols-[130px_1fr]">
                <dt class="text-[var(--fg-secondary)]">Servizio</dt>
                <dd class="m-0">{{ h.service }}</dd>
                <dt class="text-[var(--fg-secondary)]">Versione</dt>
                <dd class="m-0">{{ h.version }}</dd>
                <dt class="text-[var(--fg-secondary)]">Ultimo controllo</dt>
                <dd class="m-0">{{ h.timestamp_utc | date: 'dd/MM/yyyy HH:mm:ss' : 'UTC' }} UTC</dd>
              </dl>
            } @else {
              <p class="m-0 text-sm text-[var(--fg-secondary)]">
                Inserisci l'indirizzo del server in alto e clicca <em>Connetti</em> o <em>Aggiorna stato</em>.
              </p>
            }
          </article>

          <article class="grail-card p-5">
            <div class="mb-3 flex items-center justify-between gap-2">
              <h3 class="m-0 text-base font-semibold text-[var(--fg-primary)]">Stato del PC</h3>
              @if (deviceStatus(); as ds) {
                <span
                  class="badge"
                  [class.badge-ok]="ds.state === 'online'"
                  [class.badge-warn]="ds.state === 'standby' || ds.state === 'hibernate'"
                  [class.badge-neutral]="ds.state !== 'online' && ds.state !== 'standby' && ds.state !== 'hibernate'"
                >
                  {{ formatDeviceState(ds.state) }}
                </span>
              } @else {
                <span class="badge badge-neutral">Non disponibile</span>
              }
            </div>
            @if (deviceStatus(); as ds) {
              <dl class="m-0 grid grid-cols-1 gap-x-3 gap-y-1.5 text-sm sm:grid-cols-[120px_1fr]">
                <dt class="text-[var(--fg-secondary)]">Dispositivo</dt>
                <dd class="m-0"><code>{{ ds.device_id }}</code></dd>
                <dt class="text-[var(--fg-secondary)]">Ultimo contatto</dt>
                <dd class="m-0">{{ ds.last_contact_utc | date: 'dd/MM/yyyy HH:mm:ss' : 'UTC' }} UTC</dd>
                @if (ds.last_power_event_title) {
                  <dt class="text-[var(--fg-secondary)]">Ultimo evento</dt>
                  <dd class="m-0">{{ ds.last_power_event_title }}</dd>
                }
                @if (ds.last_wake_request; as wake) {
                  <dt class="text-[var(--fg-secondary)]">Risveglio</dt>
                  <dd class="m-0">
                    {{ formatWakeStatus(wake.status) }}
                    @if (wake.verified_online_utc) {
                      <span class="block text-xs text-[var(--fg-secondary)]">
                        Confermato {{ wake.verified_online_utc | date: 'dd/MM/yyyy HH:mm' : 'UTC' }} UTC
                      </span>
                    } @else if (!wake.magic_packet_sent) {
                      <span class="block text-xs text-[var(--fg-secondary)]">
                        Avvio dal router o da dispositivo in rete locale
                      </span>
                    }
                  </dd>
                }
              </dl>
            } @else {
              <p class="m-0 text-sm text-[var(--fg-secondary)]">
                Quando Grail contatta il server o entra/esce da riposo, l'ultimo stato noto comparirà qui.
              </p>
            }
          </article>

          <article class="grail-card p-5">
            <div class="mb-3 flex items-center justify-between gap-2">
              <h3 class="m-0 text-base font-semibold text-[var(--fg-primary)]">Ultimo report ricevuto</h3>
              @if (latestRecord(); as rec) {
                <span class="badge badge-ok">Report #{{ rec.envelope.sequence }}</span>
              } @else {
                <span class="badge badge-neutral">Nessun report</span>
              }
            </div>
            @if (latestRecord(); as rec) {
              <dl class="m-0 grid grid-cols-1 gap-x-3 gap-y-1.5 text-sm sm:grid-cols-[130px_1fr]">
                <dt class="text-[var(--fg-secondary)]">Dispositivo</dt>
                <dd class="m-0"><code>{{ rec.device_id }}</code></dd>
                <dt class="text-[var(--fg-secondary)]">Codice report</dt>
                <dd class="m-0"><code>{{ rec.envelope.snapshot_id }}</code></dd>
                <dt class="text-[var(--fg-secondary)]">Data e ora</dt>
                <dd class="m-0">{{ rec.envelope.captured_utc | date: 'dd/MM/yyyy HH:mm:ss' : 'UTC' }} UTC</dd>
                <dt class="text-[var(--fg-secondary)]">Protezione</dt>
                <dd class="m-0">Report protetto con firma di integrità</dd>
              </dl>
            } @else {
              <p class="m-0 text-sm text-[var(--fg-secondary)]">
                Quando Grail invia un report dal tuo PC, i dettagli compariranno qui.
              </p>
            }
          </article>
        </div>

        @if (remoteStatus(); as rs) {
          <article class="grail-card p-5">
            <div class="mb-3 flex flex-wrap items-center justify-between gap-2">
              <div>
                <h3 class="m-0 text-base font-semibold text-[var(--fg-primary)]">Collegamento remoto Muse</h3>
                <p class="m-0 mt-0.5 text-xs text-[var(--fg-secondary)]">
                  Canale istantaneo in uscita dal PC. Nessuna porta aperta sul computer.
                </p>
              </div>
              <span class="badge" [class.badge-ok]="rs.connected" [class.badge-neutral]="!rs.connected">
                {{ rs.connected ? 'Connesso in tempo reale' : 'Offline' }}
              </span>
            </div>

            <dl class="m-0 mb-4 grid grid-cols-1 gap-x-3 gap-y-1.5 text-sm sm:grid-cols-[150px_1fr] lg:grid-cols-[150px_1fr_150px_1fr]">
              <dt class="text-[var(--fg-secondary)]">Dispositivo</dt>
              <dd class="m-0"><code>{{ rs.device_id }}</code></dd>
              <dt class="text-[var(--fg-secondary)]">Comandi in coda</dt>
              <dd class="m-0">{{ rs.pending_commands }}</dd>
              <dt class="text-[var(--fg-secondary)]">Ultimo segnale</dt>
              <dd class="m-0">
                @if (rs.last_poll_utc) {
                  {{ rs.last_poll_utc | date: 'dd/MM/yyyy HH:mm:ss' : 'UTC' }} UTC
                } @else {
                  n/d
                }
              </dd>
              <dt class="text-[var(--fg-secondary)]">Ultimo comando</dt>
              <dd class="m-0">
                @if (rs.last_command_utc) {
                  {{ rs.last_command_utc | date: 'dd/MM/yyyy HH:mm:ss' : 'UTC' }} UTC
                } @else {
                  Nessuno
                }
              </dd>
            </dl>

            @if (rs.recent_commands.length > 0) {
              <div class="overflow-x-auto">
                <table>
                  <thead>
                    <tr>
                      <th>Data</th>
                      <th>Strumento</th>
                      <th>Conferma</th>
                      <th>Esito</th>
                      <th>Dettaglio</th>
                    </tr>
                  </thead>
                  <tbody>
                    @for (cmd of rs.recent_commands; track cmd.id) {
                      <tr>
                        <td class="whitespace-nowrap">{{ cmd.created_utc | date: 'dd/MM HH:mm:ss' : 'UTC' }}</td>
                        <td><code>{{ cmd.tool_name }}</code></td>
                        <td>{{ formatConfirmationTier(cmd.confirmation_tier) }}</td>
                        <td>
                          <span
                            class="badge"
                            [class.badge-ok]="cmd.status === 'completed'"
                            [class.badge-warn]="cmd.status === 'pending' || cmd.status === 'dispatched' || cmd.status === 'awaiting_whatsapp_confirmation'"
                            [class.badge-danger]="cmd.status === 'failed' || cmd.status === 'denied' || cmd.status === 'expired'"
                          >
                            {{ formatRemoteStatus(cmd.status) }}
                          </span>
                        </td>
                        <td class="max-w-md whitespace-pre-wrap text-xs">
                          {{ cmd.dashboard_detail || cmd.whatsapp_summary || 'In elaborazione...' }}
                        </td>
                      </tr>
                    }
                  </tbody>
                </table>
              </div>
            } @else {
              <p class="m-0 text-sm text-[var(--fg-secondary)]">
                Nessuna azione remota registrata finora. Quando Muse invierà un comando a Grail, comparirà qui con il dettaglio completo.
              </p>
            }
          </article>
        }
      }

      @if (latestRecord()) {
        <article class="grail-card p-5">
          <div class="mb-2 flex flex-wrap items-center justify-between gap-2">
            <h3 class="m-0 text-base font-semibold text-[var(--fg-primary)]">Sblocca report sul tuo dispositivo</h3>
            @if (decryptedSnapshot()) {
              <span class="badge badge-ok">Aperto e verificato</span>
            } @else {
              <span class="badge badge-warn">Protetto con frase segreta</span>
            }
          </div>
          <p class="m-0 mb-3 text-xs text-[var(--fg-secondary)]">
            La frase segreta di recupero viene usata solo qui nel browser per aprire il report e non viene mai inviata al server.
          </p>
          <form class="flex flex-wrap items-center gap-2.5" (ngSubmit)="decryptLatest()">
            <input
              class="grail-input min-w-[240px] flex-1"
              type="password"
              name="passphrase"
              [ngModel]="passphraseInput()"
              (ngModelChange)="passphraseInput.set($event)"
              placeholder="Inserisci la tua frase segreta di recupero"
              autocomplete="off"
            />
            <button class="grail-btn grail-btn-primary" type="submit" [disabled]="decrypting()">
              {{ decrypting() ? 'Apertura in corso...' : 'Apri report' }}
            </button>
            @if (session.hasPassphrase() || decryptedSnapshot()) {
              <app-hold-to-confirm-button
                label="Blocca e pulisci"
                hint="Tieni premuto per 1 secondo per chiudere il report e dimenticare la frase segreta."
                (confirmed)="lockDecrypted()"
              />
            }
          </form>
          @if (decrypting()) {
            <div class="mt-3">
              <app-skeleton-card caption="Verifica integrità e apertura del report..." [rows]="3" />
            </div>
          }
          @if (decryptError(); as derr) {
            <div class="alert alert-danger mt-3">{{ derr }}</div>
          }
        </article>
      }

      @if (decryptedSnapshot(); as snap) {
        <div class="grid gap-4 md:grid-cols-2">
          <article class="grail-card p-5">
            <h3 class="m-0 mb-3 text-base font-semibold text-[var(--fg-primary)]">Hardware e Sistema</h3>
            <dl class="m-0 grid grid-cols-[115px_1fr] gap-x-3 gap-y-1.5 text-sm">
              <dt class="text-[var(--fg-secondary)]">Sistema</dt>
              <dd class="m-0">{{ snap.windows_build.product_name }} {{ snap.windows_build.display_version }} (Build {{ snap.windows_build.current_build }}.{{ snap.windows_build.ubr ?? 0 }})</dd>
              <dt class="text-[var(--fg-secondary)]">Processore</dt>
              <dd class="m-0">{{ snap.hardware.cpu_name }} ({{ snap.hardware.logical_processors }} core, {{ snap.hardware.architecture }})</dd>
              <dt class="text-[var(--fg-secondary)]">Memoria RAM</dt>
              <dd class="m-0">
                @if (snap.hardware.total_memory_mb) {
                  {{ (snap.hardware.total_memory_mb / 1024) | number: '1.1-1' }} GB totali
                  @if (snap.hardware.available_memory_mb !== null) {
                    ({{ (snap.hardware.available_memory_mb / 1024) | number: '1.1-1' }} GB liberi)
                  }
                } @else {
                  n/d
                }
              </dd>
              <dt class="text-[var(--fg-secondary)]">Scheda video</dt>
              <dd class="m-0">{{ snap.hardware.gpus.join(', ') || 'n/d' }}</dd>
              <dt class="text-[var(--fg-secondary)]">Acceso da</dt>
              <dd class="m-0">{{ snap.windows_build.uptime_minutes | number: '1.0-0' }} minuti</dd>
              <dt class="text-[var(--fg-secondary)]">Privacy</dt>
              <dd class="m-0">{{ snap.redacted ? 'Dati personali oscurati' : 'Standard' }}</dd>
            </dl>
          </article>

          <article class="grail-card p-5">
            <h3 class="m-0 mb-3 text-base font-semibold text-[var(--fg-primary)]">Riepilogo del PC</h3>
            <div class="grid grid-cols-2 gap-2.5 sm:grid-cols-3">
              <div class="rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3 text-center">
                <span class="block text-xl font-bold">{{ snap.disks.length }}</span>
                <span class="text-xs text-[var(--fg-secondary)]">Dischi</span>
              </div>
              <div class="rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3 text-center">
                <span class="block text-xl font-bold">{{ snap.installed_apps.length }}</span>
                <span class="text-xs text-[var(--fg-secondary)]">App installate</span>
              </div>
              <div class="rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3 text-center">
                <span class="block text-xl font-bold">{{ snap.services.length }}</span>
                <span class="text-xs text-[var(--fg-secondary)]">Servizi</span>
              </div>
              <div class="rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3 text-center">
                <span class="block text-xl font-bold">{{ snap.drivers.length }}</span>
                <span class="text-xs text-[var(--fg-secondary)]">Driver</span>
              </div>
              <div class="rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3 text-center">
                <span class="block text-xl font-bold">{{ snap.network.length }}</span>
                <span class="text-xs text-[var(--fg-secondary)]">Schede di rete</span>
              </div>
              <div
                class="rounded-xl border bg-[var(--surface-alt)] p-3 text-center"
                [class.border-red-500/60]="snap.recent_errors.length > 0"
                [class.border-[var(--border)]]="snap.recent_errors.length === 0"
              >
                <span class="block text-xl font-bold">{{ snap.recent_errors.length }}</span>
                <span class="text-xs text-[var(--fg-secondary)]">Errori recenti</span>
              </div>
            </div>
            <div class="mt-3">
              <a class="grail-btn" routerLink="/diff">Confronta con un altro report →</a>
            </div>
          </article>
        </div>

        @if (snap.disks.length > 0) {
          <article class="grail-card p-5">
            <h3 class="m-0 mb-3 text-base font-semibold text-[var(--fg-primary)]">Spazio su disco</h3>
            <div class="overflow-x-auto">
              <table>
                <thead>
                  <tr>
                    <th>Unità</th>
                    <th>Tipo</th>
                    <th>Totale</th>
                    <th>Libero</th>
                    <th>Spazio usato</th>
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
                        <div class="mr-2 inline-block h-2 w-28 overflow-hidden rounded-full bg-[var(--surface-alt)] align-middle">
                          <div
                            class="h-full rounded-full transition-all duration-300"
                            [style.width.%]="d.used_percent"
                            [style.background]="d.used_percent >= 85 ? 'var(--danger)' : 'var(--accent)'"
                          ></div>
                        </div>
                        <span class="text-xs text-[var(--fg-secondary)]">{{ d.used_percent | number: '1.0-1' }}%</span>
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          </article>
        }

        @if (snap.recent_errors.length > 0) {
          <article class="grail-card p-5">
            <h3 class="m-0 mb-3 text-base font-semibold text-[var(--fg-primary)]">
              Errori recenti di Windows ({{ snap.recent_errors.length }})
            </h3>
            <div class="overflow-x-auto">
              <table>
                <thead>
                  <tr>
                    <th>Data</th>
                    <th>Registro</th>
                    <th>Origine</th>
                    <th>Dettaglio</th>
                  </tr>
                </thead>
                <tbody>
                  @for (e of snap.recent_errors.slice(0, 15); track $index) {
                    <tr>
                      <td class="whitespace-nowrap">{{ e.time_utc | date: 'dd/MM/yyyy HH:mm' : 'UTC' }}</td>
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
    </div>
  `,
})
export class StatusPage {
  readonly session = inject(SessionConfigService);
  private readonly api = inject(BackendApiService);
  private readonly crypto = inject(ReportCryptoService);

  readonly loading = signal(false);
  readonly health = signal<HealthResponseDto | null>(null);
  readonly deviceStatus = signal<DevicePowerStatusDto | null>(null);
  readonly remoteStatus = signal<RemoteChannelStatusDto | null>(null);
  readonly latestRecord = signal<EncryptedReportRecordDto | null>(null);
  readonly error = signal<NormalizedApiError | null>(null);

  readonly passphraseInput = signal(this.session.recoveryPassphrase());
  readonly decrypting = signal(false);
  readonly decryptError = signal<string | null>(null);
  readonly decryptedSnapshot = signal<SystemSnapshot | null>(null);
  private lastLoadedContext = '';

  constructor() {
    effect(() => {
      const hasUrl = this.session.hasBackendUrl();
      const contextKey = `${this.session.backendUrl()}|${this.session.isConfigured()}|${this.session.deviceId()}`;
      if (!hasUrl) {
        this.lastLoadedContext = '';
        this.health.set(null);
        this.deviceStatus.set(null);
        this.remoteStatus.set(null);
        this.latestRecord.set(null);
        return;
      }

      if (contextKey !== this.lastLoadedContext) {
        this.lastLoadedContext = contextKey;
        void this.refresh();
      }
    });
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
      this.deviceStatus.set(null);
      this.remoteStatus.set(null);
      this.latestRecord.set(null);
      this.loading.set(false);
      return;
    }

    try {
      const ds = await this.api.getDeviceStatus();
      this.deviceStatus.set(ds);
    } catch (err) {
      const normalized = this.api.normalizeError(err);
      if (normalized.kind === 'not_found') {
        this.deviceStatus.set(null);
      }
    }

    try {
      const rs = await this.api.getRemoteStatus(15);
      this.remoteStatus.set(rs);
    } catch {
      this.remoteStatus.set(null);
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
        this.decryptError.set(res.errorMessage ?? 'Impossibile aprire il report: controlla la frase segreta.');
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

  formatDeviceState(state: string): string {
    switch (state) {
      case 'online':
        return 'Online';
      case 'standby':
        return 'In standby';
      case 'hibernate':
        return 'In ibernazione';
      default:
        return 'Sconosciuto';
    }
  }

  formatWakeStatus(status: string): string {
    switch (status) {
      case 'verified_online':
        return 'PC tornato online';
      case 'sent':
        return 'Segnale inviato';
      case 'pending_relay':
        return 'In attesa di dispositivo in rete locale';
      case 'manual_required':
        return 'Richiesta registrata (serve router/LAN)';
      case 'failed':
        return 'Fallito';
      case 'cancelled':
        return 'Annullato';
      default:
        return status;
    }
  }

  formatRemoteStatus(status: string): string {
    switch (status) {
      case 'completed':
        return 'Completato';
      case 'pending':
        return 'In coda';
      case 'dispatched':
        return 'In esecuzione';
      case 'awaiting_whatsapp_confirmation':
        return 'Attesa conferma WhatsApp';
      case 'denied':
        return 'Negato';
      case 'failed':
        return 'Errore';
      case 'expired':
        return 'Scaduto';
      default:
        return status;
    }
  }

  formatConfirmationTier(tier: string | null): string {
    switch (tier) {
      case 'SafeNoConfirmation':
        return 'Sicuro (automatico)';
      case 'RiskyWhatsAppConfirmation':
        return 'Conferma WhatsApp';
      case 'IrreversibleLocalOnlyConfirmation':
        return 'Solo conferma locale PC';
      default:
        return 'In valutazione';
    }
  }
}
