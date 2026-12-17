import { DatePipe } from '@angular/common';
import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import {
  NormalizedApiError,
  Pc2ChatMessageItem,
  Pc2OverviewDto,
  Pc2ScreenFrameResponseDto,
  RemoteCommandRecordDto,
} from '../models/backend.models';
import { BackendApiService } from '../services/backend-api.service';
import { ScreenCryptoService } from '../services/screen-crypto.service';
import { SessionConfigService } from '../services/session-config.service';
import { SkeletonCardComponent } from '../ui/skeleton-card.component';

interface PendingRiskyConfirmation {
  toolName: string;
  args: Record<string, unknown>;
  label: string;
  detail: string;
}

@Component({
  selector: 'app-pc2-page',
  standalone: true,
  imports: [DatePipe, FormsModule, RouterLink, SkeletonCardComponent],
  template: `
    <div class="page-enter space-y-4">
      <!-- Barra stato PC2 + Stop emergenza sempre visibile -->
      <section class="grail-card flex flex-wrap items-center justify-between gap-3 p-4 sm:p-5">
        <div>
          <div class="flex flex-wrap items-center gap-2">
            <h2 class="m-0 text-xl font-bold text-[var(--fg-primary)]">PC2 Remoto</h2>
            @if (overview(); as ov) {
              <span class="badge" [class.badge-ok]="ov.remote_status.connected" [class.badge-neutral]="!ov.remote_status.connected">
                {{ ov.remote_status.connected ? 'PC collegato in diretta' : 'PC offline' }}
              </span>
              @if (ov.telemetry?.kill_switch_engaged || killSwitchTriggered()) {
                <span class="badge badge-danger">Stop emergenza attivo</span>
              }
            }
          </div>
          <p class="m-0 mt-1 text-sm text-[var(--fg-secondary)]">
            Controlla il tuo PC da telefono o browser: schermo cifrato con pausa privacy, chat con Grail, stato e report.
          </p>
        </div>

        <div class="flex flex-wrap items-center gap-2">
          <button
            class="grail-btn"
            type="button"
            (click)="refreshOverview()"
            [disabled]="loading() || !session.isConfigured()"
          >
            {{ loading() ? 'Aggiornamento...' : 'Aggiorna tutto' }}
          </button>
          <button
            class="grail-btn border-red-600 bg-red-600 text-white hover:bg-red-700"
            type="button"
            [disabled]="killSwitchBusy() || !session.isConfigured()"
            (click)="triggerKillSwitch()"
          >
            {{ killSwitchBusy() ? 'Blocco in corso...' : 'STOP EMERGENZA' }}
          </button>
        </div>
      </section>

      @if (!session.isConfigured()) {
        <div class="alert alert-warn">
          Inserisci l'indirizzo del server e la tua chiave di accesso nella barra in alto per collegarti al tuo PC2 remoto.
        </div>
      }

      @if (error(); as err) {
        <div class="alert" [class.alert-warn]="err.kind === 'rate_limited'" [class.alert-danger]="err.kind !== 'rate_limited'">
          {{ err.message }}
        </div>
      }

      @if (actionBanner(); as banner) {
        <div
          class="alert"
          [class.alert-ok]="banner.kind === 'ok'"
          [class.alert-warn]="banner.kind === 'warn'"
          [class.alert-danger]="banner.kind === 'danger'"
        >
          {{ banner.text }}
        </div>
      }

      @if (loading() && !overview()) {
        <div class="grid gap-4 lg:grid-cols-2">
          <app-skeleton-card caption="Caricamento proiezione schermo PC2..." [rows]="4" />
          <app-skeleton-card caption="Caricamento Grail Chat e timeline azioni..." [rows]="4" />
        </div>
      } @else {
        <!-- Griglia principale responsive: Schermo PC + Grail Chat & Comandi -->
        <div class="grid gap-4 lg:grid-cols-2">
          <!-- 1. Proiezione Schermo PC (cifrata in RAM, pausa privacy Task 39) -->
          <article class="grail-card flex flex-col gap-3 p-4 sm:p-5">
            <div class="flex flex-wrap items-center justify-between gap-2">
              <div>
                <h3 class="m-0 text-base font-semibold text-[var(--fg-primary)]">Schermo del PC</h3>
                <p class="m-0 mt-0.5 text-xs text-[var(--fg-secondary)]">
                  Cifrato sul PC e aperto solo qui in memoria. Nessuno screenshot viene mai salvato.
                </p>
              </div>
              <span
                class="badge"
                [class.badge-ok]="screenBadgeKind() === 'ok'"
                [class.badge-warn]="screenBadgeKind() === 'warn'"
                [class.badge-danger]="screenBadgeKind() === 'danger'"
                [class.badge-neutral]="screenBadgeKind() === 'neutral'"
              >
                {{ screenBadgeLabel() }}
              </span>
            </div>

            <div class="flex flex-wrap items-center gap-2">
              @if (!screenWatching()) {
                <button
                  class="grail-btn grail-btn-primary"
                  type="button"
                  [disabled]="!session.isConfigured() || screenBusy() || killSwitchTriggered()"
                  (click)="startScreenProjection()"
                >
                  Avvia proiezione schermo
                </button>
              } @else {
                <button
                  class="grail-btn border-amber-500/60"
                  type="button"
                  [disabled]="screenBusy()"
                  (click)="stopScreenProjection()"
                >
                  Ferma proiezione
                </button>
                <button
                  class="grail-btn"
                  type="button"
                  [disabled]="screenBusy()"
                  (click)="pollScreenFrameOnce()"
                >
                  Aggiorna ora
                </button>
              }
            </div>

            <!-- Area visualizzazione schermo -->
            <div class="relative flex min-h-[220px] items-center justify-center overflow-hidden rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3 text-center">
              @if (screenKillSwitchActive()) {
                <div class="max-w-sm space-y-1.5 py-6">
                  <span class="badge badge-danger">Stop emergenza attivo</span>
                  <p class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Proiezione bloccata</p>
                  <p class="m-0 text-xs text-[var(--fg-secondary)]">
                    Lo Stop emergenza ha fermato subito la proiezione schermo. Per riattivarla sblocca Grail sul PC.
                  </p>
                </div>
              } @else if (screenPrivacyPaused()) {
                <div class="max-w-sm space-y-1.5 py-6">
                  <span class="badge badge-warn">Pausa privacy automatica</span>
                  <p class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Schermo oscurato per proteggere i tuoi dati</p>
                  <p class="m-0 text-xs text-[var(--fg-secondary)]">
                    {{ screenPrivacyReason() || 'Rilevato un campo password, carta di pagamento o codice di sicurezza.' }}
                    Appena esci dalla schermata sensibile, la vista riprende da sola.
                  </p>
                </div>
              } @else if (screenImageUrl(); as imgUrl) {
                <div class="w-full space-y-2">
                  <img
                    [src]="imgUrl"
                    alt="Proiezione schermo cifrata del PC"
                    draggable="false"
                    class="mx-auto max-h-[360px] w-full rounded-lg border border-[var(--border)] object-contain select-none"
                  />
                  <div class="flex flex-wrap items-center justify-between gap-2 text-left text-xs text-[var(--fg-secondary)]">
                    <span>
                      @if (screenWindowTitle()) {
                        Finestra: <strong>{{ screenWindowTitle() }}</strong>
                      } @else {
                        Schermo cifrato in memoria
                      }
                    </span>
                    @if (screenLastUpdatedUtc(); as ts) {
                      <span>Aggiornato {{ ts | date: 'HH:mm:ss' : 'UTC' }} UTC</span>
                    }
                  </div>
                </div>
              } @else if (screenWatching()) {
                <div class="max-w-sm space-y-1.5 py-6">
                  <p class="m-0 text-sm font-medium text-[var(--fg-primary)]">In attesa del primo fotogramma cifrato dal PC...</p>
                  <p class="m-0 text-xs text-[var(--fg-secondary)]">
                    Assicurati che su Grail sul PC sia attivo l'interruttore <em>Proiezione schermo verso Dashboard PC2</em> nella scheda Dashboard Web.
                  </p>
                </div>
              } @else {
                <div class="max-w-sm space-y-1.5 py-6">
                  <p class="m-0 text-sm font-medium text-[var(--fg-primary)]">Proiezione schermo spenta</p>
                  <p class="m-0 text-xs text-[var(--fg-secondary)]">
                    Premi <em>Avvia proiezione schermo</em> quando vuoi vedere cosa succede sul tuo PC. Nessuna immagine resta salvata.
                  </p>
                </div>
              }
            </div>

            @if (screenError(); as serr) {
              <div class="alert alert-danger">{{ serr }}</div>
            }
          </article>

          <!-- 2. Grail Chat & Comandi Remoti -->
          <article class="grail-card flex flex-col gap-3 p-4 sm:p-5">
            <div>
              <h3 class="m-0 text-base font-semibold text-[var(--fg-primary)]">Parla con Grail dal telefono</h3>
              <p class="m-0 mt-0.5 text-xs text-[var(--fg-secondary)]">
                Invia domande o comandi al tuo PC. Le azioni sicure partono subito; quelle rischiose chiedono conferma; quelle irreversibili si confermano solo sul PC.
              </p>
            </div>

            <!-- Comandi rapidi sicuri (Task 43) -->
            <div class="flex flex-wrap gap-1.5">
              <button
                class="grail-btn px-2.5 py-1 text-xs"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured()"
                (click)="runQuickTool('get_system_status', {}, 'Controlla stato PC')"
              >Stato sistema</button>
              <button
                class="grail-btn px-2.5 py-1 text-xs"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured()"
                (click)="runQuickTool('list_processes', { limit: 10 }, 'Processi attivi')"
              >Processi attivi</button>
              <button
                class="grail-btn px-2.5 py-1 text-xs"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured()"
                (click)="runQuickTool('os_media_control', { action: 'play_pause' }, 'Play/Pausa musica')"
              >Play / Pausa</button>
              <button
                class="grail-btn px-2.5 py-1 text-xs"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured()"
                (click)="runQuickTool('os_media_control', { action: 'next' }, 'Brano successivo')"
              >Prossima canzone</button>
              <button
                class="grail-btn px-2.5 py-1 text-xs"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured()"
                (click)="runQuickTool('suspend_pc', { action: 'lock' }, 'Blocca schermo')"
              >Blocca schermo</button>
              <button
                class="grail-btn px-2.5 py-1 text-xs"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured()"
                (click)="runQuickTool('suspend_pc', { action: 'suspend' }, 'Metti PC in standby')"
              >Sospendi PC</button>
            </div>

            <!-- Conferma inline per azioni rischiose (Tier 2) -->
            @if (pendingConfirmation(); as conf) {
              <div class="alert alert-warn space-y-2">
                <div class="text-sm font-semibold">Conferma richiesta: {{ conf.label }}</div>
                <p class="m-0 text-xs">{{ conf.detail }}</p>
                <div class="flex flex-wrap gap-2">
                  <button
                    class="grail-btn grail-btn-primary px-3 py-1 text-xs"
                    type="button"
                    [disabled]="commandBusy()"
                    (click)="confirmPendingRiskyAction()"
                  >Conferma ed esegui</button>
                  <button
                    class="grail-btn px-3 py-1 text-xs"
                    type="button"
                    (click)="cancelPendingConfirmation()"
                  >Annulla</button>
                </div>
              </div>
            }

            <!-- Area messaggi chat -->
            <div class="flex max-h-[260px] min-h-[140px] flex-col gap-2 overflow-y-auto rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3">
              @if (chatMessages().length === 0) {
                <p class="m-0 my-auto text-center text-xs text-[var(--fg-secondary)]">
                  Scrivi qui sotto per chiedere qualcosa a Grail sul tuo PC (es. "Quanto spazio libero ho su C?" o "Metti in pausa la musica").
                </p>
              } @else {
                @for (msg of chatMessages(); track msg.id) {
                  <div
                    class="rounded-lg px-3 py-2 text-xs whitespace-pre-wrap"
                    [class.ml-6]="msg.role === 'user'"
                    [class.mr-6]="msg.role !== 'user'"
                    [class.bg-[var(--accent-soft)]]="msg.role === 'user'"
                    [class.bg-[var(--surface-solid)]]="msg.role !== 'user'"
                    [class.border]="true"
                    [class.border-[var(--border)]]="true"
                  >
                    <div class="mb-0.5 flex items-center justify-between gap-2 text-[10px] font-semibold uppercase tracking-wide text-[var(--fg-secondary)]">
                      <span>{{ msg.role === 'user' ? 'Tu' : (msg.role === 'assistant' ? 'Grail' : 'Sistema') }}</span>
                      <span>{{ msg.timestampUtc | date: 'HH:mm:ss' : 'UTC' }}</span>
                    </div>
                    <div class="text-[var(--fg-primary)]">{{ msg.text }}</div>
                  </div>
                }
              }
            </div>

            <!-- Input invio chat -->
            <form class="flex gap-2" (ngSubmit)="sendChatMessage()">
              <input
                class="grail-input flex-1"
                type="text"
                name="pc2ChatInput"
                [ngModel]="chatInput()"
                (ngModelChange)="chatInput.set($event)"
                placeholder="Chiedi a Grail o dai un comando al PC..."
                [disabled]="chatBusy() || !session.isConfigured()"
                autocomplete="off"
              />
              <button
                class="grail-btn grail-btn-primary"
                type="submit"
                [disabled]="chatBusy() || !chatInput().trim() || !session.isConfigured()"
              >
                {{ chatBusy() ? 'Invio...' : 'Invia' }}
              </button>
            </form>
          </article>
        </div>

        <!-- 3. Timeline Azioni Remote -->
        <article class="grail-card p-4 sm:p-5">
          <div class="mb-3 flex flex-wrap items-center justify-between gap-2">
            <div>
              <h3 class="m-0 text-base font-semibold text-[var(--fg-primary)]">Timeline azioni e comandi</h3>
              <p class="m-0 mt-0.5 text-xs text-[var(--fg-secondary)]">
                Cronologia di tutto ciò che è stato chiesto a Grail da remoto, con livello di sicurezza ed esito.
              </p>
            </div>
            <span class="badge badge-neutral">
              {{ recentCommands().length }} azioni recenti
            </span>
          </div>

          @if (recentCommands().length > 0) {
            <div class="overflow-x-auto">
              <table>
                <thead>
                  <tr>
                    <th>Ora</th>
                    <th>Azione</th>
                    <th>Sicurezza</th>
                    <th>Esito</th>
                    <th>Risposta</th>
                  </tr>
                </thead>
                <tbody>
                  @for (cmd of recentCommands(); track cmd.id) {
                    <tr>
                      <td class="whitespace-nowrap text-xs">{{ cmd.created_utc | date: 'dd/MM HH:mm:ss' : 'UTC' }}</td>
                      <td class="text-xs font-medium">{{ formatToolLabel(cmd.tool_name) }}</td>
                      <td class="text-xs">{{ formatConfirmationTier(cmd.confirmation_tier) }}</td>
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
              Nessuna azione remota recente. Usa i pulsanti rapidi o scrivi nella chat qui sopra per iniziare.
            </p>
          }
        </article>

        <!-- 4. Stato Completo PC2: Salute, Osservatore, Percezione, Occhi, Tailscale, Report -->
        <div class="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
          <!-- Salute PC -->
          <article class="grail-card p-4">
            <div class="mb-2 flex items-center justify-between gap-2">
              <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Salute PC e Accensione</h3>
              <span
                class="badge"
                [class.badge-ok]="overview()?.device_status?.state === 'online'"
                [class.badge-warn]="overview()?.device_status?.state === 'standby' || overview()?.device_status?.state === 'hibernate'"
                [class.badge-neutral]="!overview()?.device_status || overview()?.device_status?.state === 'unknown'"
              >
                {{ formatDeviceState(overview()?.device_status?.state ?? 'unknown') }}
              </span>
            </div>
            @if (overview()?.device_status; as ds) {
              <p class="m-0 text-xs text-[var(--fg-secondary)]">
                Ultimo contatto: {{ ds.last_contact_utc | date: 'dd/MM HH:mm:ss' : 'UTC' }} UTC
              </p>
              @if (ds.last_power_event_title) {
                <p class="m-0 mt-1 text-xs text-[var(--fg-primary)]">{{ ds.last_power_event_title }}</p>
              }
            } @else {
              <p class="m-0 text-xs text-[var(--fg-secondary)]">In attesa del primo segnale dal PC.</p>
            }
          </article>

          <!-- Osservatore automatico -->
          <article class="grail-card p-4">
            <div class="mb-2 flex items-center justify-between gap-2">
              <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Osservatore automatico</h3>
              <span
                class="badge"
                [class.badge-ok]="overview()?.telemetry?.observer_enabled && (overview()?.telemetry?.observer_alerts_count ?? 0) === 0"
                [class.badge-warn]="(overview()?.telemetry?.observer_alerts_count ?? 0) > 0"
                [class.badge-neutral]="!overview()?.telemetry?.observer_enabled"
              >
                {{ overview()?.telemetry?.observer_enabled ? 'Attivo' : 'Spento' }}
              </span>
            </div>
            <p class="m-0 text-xs text-[var(--fg-secondary)]">
              {{ overview()?.telemetry?.observer_summary || 'Nessun dato ricevuto ancora dall’osservatore del PC.' }}
            </p>
          </article>

          <!-- Percezione e promemoria -->
          <article class="grail-card p-4">
            <div class="mb-2 flex items-center justify-between gap-2">
              <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Percezione e promemoria</h3>
              <span
                class="badge"
                [class.badge-ok]="overview()?.telemetry?.perception_enabled"
                [class.badge-neutral]="!overview()?.telemetry?.perception_enabled"
              >
                {{ overview()?.telemetry?.perception_enabled ? 'Attiva' : 'Spenta' }}
              </span>
            </div>
            <p class="m-0 text-xs text-[var(--fg-secondary)]">
              {{ overview()?.telemetry?.perception_summary || 'Nessun dato di percezione ricevuto ancora dal PC.' }}
            </p>
          </article>

          <!-- Occhi co-pilota e Privacy -->
          <article class="grail-card p-4">
            <div class="mb-2 flex items-center justify-between gap-2">
              <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Occhi e Privacy</h3>
              <span
                class="badge"
                [class.badge-ok]="overview()?.telemetry?.eyes_state === 'watching'"
                [class.badge-warn]="overview()?.telemetry?.eyes_state === 'paused_privacy'"
                [class.badge-danger]="overview()?.telemetry?.eyes_state === 'blocked_killswitch'"
                [class.badge-neutral]="!overview()?.telemetry || overview()?.telemetry?.eyes_state === 'off'"
              >
                {{ formatEyesState(overview()?.telemetry?.eyes_state) }}
              </span>
            </div>
            <p class="m-0 text-xs text-[var(--fg-secondary)]">
              {{ overview()?.telemetry?.eyes_privacy_reason || 'Protezione automatica attiva su password, carte e codici.' }}
            </p>
          </article>

          <!-- Rete privata Tailscale (stato onesto) -->
          <article class="grail-card p-4">
            <div class="mb-2 flex items-center justify-between gap-2">
              <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Rete privata Tailscale</h3>
              <span
                class="badge"
                [class.badge-ok]="overview()?.telemetry?.tailscale_connected"
                [class.badge-warn]="overview()?.telemetry?.tailscale_installed && !overview()?.telemetry?.tailscale_connected"
                [class.badge-neutral]="!overview()?.telemetry?.tailscale_installed"
              >
                {{ formatTailscaleBadge() }}
              </span>
            </div>
            <p class="m-0 text-xs text-[var(--fg-secondary)]">
              {{ overview()?.telemetry?.tailscale_summary || 'Stato Tailscale non ancora segnalato dal PC. Puoi installarlo in un clic da Grail su Windows.' }}
            </p>
          </article>

          <!-- Ultimo Report Cifrato & Collegamenti -->
          <article class="grail-card p-4">
            <div class="mb-2 flex items-center justify-between gap-2">
              <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Report cifrati e cronologia</h3>
              @if (overview()?.latest_report; as rep) {
                <span class="badge badge-ok">Report #{{ rep.sequence }}</span>
              } @else {
                <span class="badge badge-neutral">Nessun report</span>
              }
            </div>
            @if (overview()?.latest_report; as rep) {
              <p class="m-0 text-xs text-[var(--fg-secondary)]">
                Ultimo report ricevuto il {{ rep.captured_utc | date: 'dd/MM/yyyy HH:mm' : 'UTC' }} UTC.
              </p>
            } @else {
              <p class="m-0 text-xs text-[var(--fg-secondary)]">Nessun report cifrato caricato sul server.</p>
            }
            <div class="mt-2.5 flex flex-wrap gap-1.5">
              <a class="grail-btn px-2.5 py-1 text-xs no-underline" routerLink="/reports">Report</a>
              <a class="grail-btn px-2.5 py-1 text-xs no-underline" routerLink="/diff">Confronta</a>
              <a class="grail-btn px-2.5 py-1 text-xs no-underline" routerLink="/status">Dettaglio PC</a>
              <a class="grail-btn px-2.5 py-1 text-xs no-underline" routerLink="/audit">Registro accessi</a>
            </div>
          </article>
        </div>
      }
    </div>
  `,
})
export class Pc2Page implements OnInit, OnDestroy {
  readonly session = inject(SessionConfigService);
  private readonly api = inject(BackendApiService);
  private readonly screenCrypto = inject(ScreenCryptoService);

  readonly loading = signal(false);
  readonly error = signal<NormalizedApiError | null>(null);
  readonly actionBanner = signal<{ kind: 'ok' | 'warn' | 'danger'; text: string } | null>(null);
  readonly overview = signal<Pc2OverviewDto | null>(null);

  // Screen projection state (strictly in-memory; never saved)
  readonly screenWatching = signal(false);
  readonly screenBusy = signal(false);
  readonly screenPrivacyPaused = signal(false);
  readonly screenPrivacyReason = signal<string | null>(null);
  readonly screenKillSwitchActive = signal(false);
  readonly screenImageUrl = signal<string | null>(null);
  readonly screenWindowTitle = signal<string | null>(null);
  readonly screenLastUpdatedUtc = signal<string | null>(null);
  readonly screenError = signal<string | null>(null);
  private lastDecryptedSeq = -1;
  private screenPollTimer: ReturnType<typeof setInterval> | null = null;
  private screenLeaseTimer: ReturnType<typeof setInterval> | null = null;

  // Chat & remote commands state
  readonly chatInput = signal('');
  readonly chatBusy = signal(false);
  readonly commandBusy = signal(false);
  readonly chatMessages = signal<Pc2ChatMessageItem[]>([]);
  readonly pendingConfirmation = signal<PendingRiskyConfirmation | null>(null);

  // Kill switch state
  readonly killSwitchBusy = signal(false);
  readonly killSwitchTriggered = signal(false);

  readonly recentCommands = computed(() => this.overview()?.remote_status.recent_commands ?? []);

  readonly screenBadgeKind = computed<'ok' | 'warn' | 'danger' | 'neutral'>(() => {
    if (this.screenKillSwitchActive() || this.killSwitchTriggered()) return 'danger';
    if (this.screenPrivacyPaused()) return 'warn';
    if (this.screenWatching() && this.screenImageUrl()) return 'ok';
    return 'neutral';
  });

  readonly screenBadgeLabel = computed(() => {
    if (this.screenKillSwitchActive() || this.killSwitchTriggered()) return 'Stop emergenza';
    if (this.screenPrivacyPaused()) return 'Oscurato per privacy';
    if (this.screenWatching() && this.screenImageUrl()) return 'In diretta (cifrato)';
    if (this.screenWatching()) return 'In attesa dal PC';
    return 'Spento';
  });

  ngOnInit(): void {
    if (this.session.isConfigured()) {
      void this.refreshOverview();
    }
  }

  ngOnDestroy(): void {
    this.stopLocalScreenTimers(true);
    if (this.screenWatching() && this.session.isConfigured()) {
      void this.api.setPc2ScreenLease(false, 10).catch(() => {});
    }
  }

  async refreshOverview(): Promise<void> {
    if (!this.session.isConfigured()) return;
    this.loading.set(true);
    this.error.set(null);
    try {
      const ov = await this.api.getPc2Overview(20);
      this.overview.set(ov);
      if (ov.telemetry?.kill_switch_engaged) {
        this.killSwitchTriggered.set(true);
        this.screenKillSwitchActive.set(true);
        this.clearScreenImageMemory();
      }
    } catch (err) {
      this.error.set(this.api.normalizeError(err));
    } finally {
      this.loading.set(false);
    }
  }

  async startScreenProjection(): Promise<void> {
    if (!this.session.isConfigured()) return;
    this.screenBusy.set(true);
    this.screenError.set(null);
    this.screenKillSwitchActive.set(false);
    try {
      await this.api.setPc2ScreenLease(true, 45);
      this.screenWatching.set(true);
      this.lastDecryptedSeq = -1;
      await this.pollScreenFrameOnce();

      this.stopLocalScreenTimers(false);
      this.screenPollTimer = setInterval(() => {
        if (this.screenWatching() && this.session.isConfigured()) {
          void this.pollScreenFrameOnce();
        }
      }, 2500);
      this.screenLeaseTimer = setInterval(() => {
        if (this.screenWatching() && this.session.isConfigured()) {
          void this.api.setPc2ScreenLease(true, 45).catch(() => {});
        }
      }, 25000);
    } catch (err) {
      this.screenError.set(this.api.normalizeError(err).message);
      this.screenWatching.set(false);
    } finally {
      this.screenBusy.set(false);
    }
  }

  async stopScreenProjection(): Promise<void> {
    this.screenBusy.set(true);
    this.screenWatching.set(false);
    this.screenPrivacyPaused.set(false);
    this.screenPrivacyReason.set(null);
    this.stopLocalScreenTimers(true);
    try {
      if (this.session.isConfigured()) {
        await this.api.setPc2ScreenLease(false, 10);
      }
    } catch {
      // Best-effort lease revoke.
    } finally {
      this.screenBusy.set(false);
    }
  }

  async pollScreenFrameOnce(): Promise<void> {
    if (!this.session.isConfigured()) return;
    try {
      const res: Pc2ScreenFrameResponseDto = await this.api.getPc2ScreenFrame();
      if (res.kill_switch_engaged) {
        this.screenKillSwitchActive.set(true);
        this.killSwitchTriggered.set(true);
        this.screenWatching.set(false);
        this.stopLocalScreenTimers(true);
        return;
      }

      if (res.privacy_paused) {
        this.screenPrivacyPaused.set(true);
        this.screenPrivacyReason.set(res.privacy_reason);
        this.clearScreenImageMemory();
        return;
      }

      this.screenPrivacyPaused.set(false);
      this.screenPrivacyReason.set(null);

      if (!res.frame_available || !res.frame) {
        return;
      }

      if (res.frame.frame_seq === this.lastDecryptedSeq && this.screenImageUrl()) {
        return;
      }

      const decrypted = await this.screenCrypto.decryptFrame(res.frame, this.session.apiKey());
      if (!decrypted.ok || !decrypted.bytes) {
        this.screenError.set(decrypted.errorMessage ?? 'Errore durante la decifratura dello schermo.');
        return;
      }

      const blob = new Blob([decrypted.bytes.buffer as ArrayBuffer], {
        type: decrypted.contentType || 'image/png',
      });
      const nextUrl = URL.createObjectURL(blob);
      this.replaceScreenImageUrl(nextUrl);
      this.lastDecryptedSeq = res.frame.frame_seq;
      this.screenWindowTitle.set(res.frame.active_window_title);
      this.screenLastUpdatedUtc.set(res.frame.captured_utc);
      this.screenError.set(null);
    } catch (err) {
      this.screenError.set(this.api.normalizeError(err).message);
    }
  }

  async sendChatMessage(): Promise<void> {
    const text = this.chatInput().trim();
    if (!text || !this.session.isConfigured()) return;

    this.chatBusy.set(true);
    this.error.set(null);
    this.chatInput.set('');
    this.chatMessages.update((list) => [
      ...list,
      {
        id: `u-${Date.now()}`,
        role: 'user',
        text,
        timestampUtc: new Date().toISOString(),
      },
    ]);

    try {
      const cmd = await this.api.sendPc2Chat(text, 20);
      const reply =
        cmd.dashboard_detail ||
        cmd.whatsapp_summary ||
        (cmd.status === 'pending' || cmd.status === 'dispatched'
          ? 'Richiesta inviata al PC. Aggiorna la timeline tra qualche secondo se Grail sta ancora rispondendo.'
          : 'Comando completato.');

      this.chatMessages.update((list) => [
        ...list,
        {
          id: cmd.id,
          role: 'assistant',
          text: reply,
          status: cmd.status,
          timestampUtc: cmd.completed_utc || cmd.created_utc,
        },
      ]);
      void this.refreshOverview();
    } catch (err) {
      const normalized = this.api.normalizeError(err);
      this.error.set(normalized);
      this.chatMessages.update((list) => [
        ...list,
        {
          id: `e-${Date.now()}`,
          role: 'system',
          text: normalized.message,
          timestampUtc: new Date().toISOString(),
        },
      ]);
    } finally {
      this.chatBusy.set(false);
    }
  }

  async runQuickTool(
    toolName: string,
    args: Record<string, unknown>,
    label: string,
    confirmed = false,
  ): Promise<void> {
    if (!this.session.isConfigured()) return;
    this.commandBusy.set(true);
    this.error.set(null);
    this.actionBanner.set(null);

    try {
      const cmd = await this.api.sendPc2Command(toolName, args, confirmed, 15);
      this.handleCommandResult(cmd, toolName, args, label);
      void this.refreshOverview();
    } catch (err) {
      this.error.set(this.api.normalizeError(err));
    } finally {
      this.commandBusy.set(false);
    }
  }

  async confirmPendingRiskyAction(): Promise<void> {
    const conf = this.pendingConfirmation();
    if (!conf) return;
    this.pendingConfirmation.set(null);
    await this.runQuickTool(conf.toolName, conf.args, conf.label, true);
  }

  cancelPendingConfirmation(): void {
    this.pendingConfirmation.set(null);
    this.actionBanner.set({ kind: 'warn', text: 'Azione annullata.' });
  }

  async triggerKillSwitch(): Promise<void> {
    if (!this.session.isConfigured()) return;
    this.killSwitchBusy.set(true);
    this.error.set(null);
    this.screenWatching.set(false);
    this.stopLocalScreenTimers(true);

    try {
      const res = await this.api.engagePc2KillSwitch('Stop emergenza premuto dalla Dashboard PC2');
      this.killSwitchTriggered.set(res.kill_switch_requested);
      this.screenKillSwitchActive.set(true);
      this.actionBanner.set({ kind: 'danger', text: res.message });
      void this.refreshOverview();
    } catch (err) {
      this.error.set(this.api.normalizeError(err));
    } finally {
      this.killSwitchBusy.set(false);
    }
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
        return 'Non disponibile';
    }
  }

  formatEyesState(state: string | undefined): string {
    switch (state) {
      case 'watching':
        return 'Attivi';
      case 'paused_privacy':
        return 'Pausa privacy';
      case 'blocked_killswitch':
        return 'Stop emergenza';
      default:
        return 'Spenti';
    }
  }

  formatTailscaleBadge(): string {
    const tel = this.overview()?.telemetry;
    if (!tel) return 'Non verificato';
    if (tel.tailscale_connected) return 'Connessa';
    if (tel.tailscale_installed) return 'Installato (spento)';
    return 'Non installato';
  }

  formatToolLabel(toolName: string): string {
    switch (toolName) {
      case 'pc2_chat':
        return 'Chat Grail';
      case 'pc2_kill_switch':
        return 'Stop emergenza';
      case 'get_system_status':
        return 'Stato sistema';
      case 'list_processes':
        return 'Processi attivi';
      case 'list_services':
        return 'Servizi Windows';
      case 'os_media_control':
        return 'Controllo musica';
      case 'suspend_pc':
        return 'Alimentazione PC';
      default:
        return toolName;
    }
  }

  formatConfirmationTier(tier: string | null): string {
    switch (tier) {
      case 'SafeNoConfirmation':
        return 'Sicura (automatica)';
      case 'RiskyWhatsAppConfirmation':
        return 'Conferma remota';
      case 'IrreversibleLocalOnlyConfirmation':
        return 'Solo conferma sul PC';
      default:
        return 'In valutazione';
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
        return 'Attesa conferma';
      case 'denied':
        return 'Bloccato';
      case 'failed':
        return 'Errore';
      case 'expired':
        return 'Scaduto';
      default:
        return status;
    }
  }

  private handleCommandResult(
    cmd: RemoteCommandRecordDto,
    toolName: string,
    args: Record<string, unknown>,
    label: string,
  ): void {
    if (cmd.status === 'awaiting_whatsapp_confirmation') {
      this.pendingConfirmation.set({
        toolName,
        args,
        label,
        detail: cmd.dashboard_detail || cmd.whatsapp_summary || 'Questa azione modifica il PC e richiede conferma.',
      });
      return;
    }

    if (cmd.confirmation_tier === 'IrreversibleLocalOnlyConfirmation' && cmd.status === 'denied') {
      this.actionBanner.set({
        kind: 'warn',
        text: 'Azione irreversibile: per sicurezza può essere confermata solo fisicamente sul PC.',
      });
      return;
    }

    this.actionBanner.set({
      kind: cmd.status === 'completed' ? 'ok' : cmd.status === 'pending' || cmd.status === 'dispatched' ? 'warn' : 'danger',
      text: cmd.dashboard_detail || cmd.whatsapp_summary || `${label}: ${this.formatRemoteStatus(cmd.status)}.`,
    });
  }

  private replaceScreenImageUrl(nextUrl: string): void {
    const prev = this.screenImageUrl();
    if (prev && prev.startsWith('blob:')) {
      URL.revokeObjectURL(prev);
    }
    this.screenImageUrl.set(nextUrl);
  }

  private clearScreenImageMemory(): void {
    const prev = this.screenImageUrl();
    if (prev && prev.startsWith('blob:')) {
      URL.revokeObjectURL(prev);
    }
    this.screenImageUrl.set(null);
    this.screenWindowTitle.set(null);
    this.lastDecryptedSeq = -1;
  }

  private stopLocalScreenTimers(clearImage: boolean): void {
    if (this.screenPollTimer !== null) {
      clearInterval(this.screenPollTimer);
      this.screenPollTimer = null;
    }
    if (this.screenLeaseTimer !== null) {
      clearInterval(this.screenLeaseTimer);
      this.screenLeaseTimer = null;
    }
    if (clearImage) {
      this.clearScreenImageMemory();
    }
  }
}
