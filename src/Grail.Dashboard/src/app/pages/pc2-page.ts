import { DatePipe } from '@angular/common';
import { Component, OnDestroy, computed, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { NgIcon, provideIcons } from '@ng-icons/core';
import {
  lucideActivity,
  lucideBell,
  lucideCamera,
  lucideCpu,
  lucideExternalLink,
  lucideEye,
  lucideEyeOff,
  lucideFileLock2,
  lucideHelpCircle,
  lucideListChecks,
  lucideLock,
  lucideMessageSquare,
  lucideMic,
  lucideMonitor,
  lucideMoonStar,
  lucideNetwork,
  lucidePlay,
  lucideRefreshCw,
  lucideSend,
  lucideShieldAlert,
  lucideShieldCheck,
  lucideSkipForward,
  lucideSmartphone,
  lucideSquare,
} from '@ng-icons/lucide';
import {
  NormalizedApiError,
  Pc2ChatMessageItem,
  Pc2OverviewDto,
  Pc2ScreenFrameResponseDto,
  RemoteCommandRecordDto,
} from '../models/backend.models';
import { BackendApiService } from '../services/backend-api.service';
import { GeminiLiveService, formatElapsed } from '../services/gemini-live.service';
import { ScreenCryptoService } from '../services/screen-crypto.service';
import { SessionConfigService } from '../services/session-config.service';
import { GrailOrbComponent, GrailOrbState } from '../ui/grail-orb.component';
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
  imports: [DatePipe, FormsModule, RouterLink, NgIcon, GrailOrbComponent, SkeletonCardComponent],
  viewProviders: [
    provideIcons({
      lucideActivity,
      lucideBell,
      lucideCamera,
      lucideCpu,
      lucideExternalLink,
      lucideEye,
      lucideEyeOff,
      lucideFileLock2,
      lucideHelpCircle,
      lucideListChecks,
      lucideLock,
      lucideMessageSquare,
      lucideMic,
      lucideMonitor,
      lucideMoonStar,
      lucideNetwork,
      lucidePlay,
      lucideRefreshCw,
      lucideSend,
      lucideShieldAlert,
      lucideShieldCheck,
      lucideSkipForward,
      lucideSmartphone,
      lucideSquare,
    }),
  ],
  template: `
    <div class="page-enter space-y-4">
      <!-- Barra stato PC2 + Stop emergenza sempre visibile -->
      <section class="grail-card-hero flex flex-col gap-3.5 p-4 sm:p-5 md:flex-row md:items-center md:justify-between">
        <div class="flex items-start gap-3.5">
          <app-grail-orb size="md" [state]="heroOrbState()" />
          <div class="min-w-0">
            <div class="flex flex-wrap items-center gap-2">
              <h2 class="m-0 text-xl font-bold tracking-tight text-[var(--fg-primary)]">PC2 Remoto</h2>
              @if (overview(); as ov) {
                <span class="badge" [class.badge-ok]="ov.remote_status.connected" [class.badge-neutral]="!ov.remote_status.connected">
                  <span class="grail-dot" aria-hidden="true"></span>
                  {{ ov.remote_status.connected ? 'PC collegato in diretta' : 'PC offline' }}
                </span>
                @if (ov.telemetry?.eyes_state === 'paused_privacy' || screenPrivacyPaused()) {
                  <span class="badge badge-warn">
                    <ng-icon name="lucideEyeOff" size="13" aria-hidden="true" />
                    Pausa privacy attiva
                  </span>
                }
                @if (ov.telemetry?.kill_switch_engaged || killSwitchTriggered()) {
                  <span class="badge badge-danger">
                    <ng-icon name="lucideShieldAlert" size="13" aria-hidden="true" />
                    Stop emergenza attivo
                  </span>
                }
              }
            </div>
            <p class="m-0 mt-1 text-sm text-[var(--fg-secondary)]">
              Il tuo PC da telefono o browser: schermo protetto con pausa privacy, Grail Chat, comandi rapidi e cronologia.
            </p>
          </div>
        </div>

        <div class="flex flex-wrap items-center gap-2 md:shrink-0">
          <button
            class="grail-btn flex-1 sm:flex-none"
            type="button"
            (click)="refreshOverview()"
            [disabled]="loading() || !session.isConfigured()"
          >
            <ng-icon name="lucideRefreshCw" size="15" [class.animate-spin]="loading()" aria-hidden="true" />
            <span>{{ loading() ? 'Aggiornamento...' : 'Aggiorna tutto' }}</span>
          </button>
          <button
            class="grail-btn grail-emergency-btn flex-1 sm:flex-none"
            type="button"
            [disabled]="killSwitchBusy() || !session.isConfigured()"
            (click)="triggerKillSwitch()"
          >
            <ng-icon name="lucideShieldAlert" size="16" aria-hidden="true" />
            <span>{{ killSwitchBusy() ? 'Blocco in corso...' : 'STOP EMERGENZA' }}</span>
          </button>
        </div>
      </section>

      @if (!session.isConfigured()) {
        <div class="alert alert-warn flex items-center gap-2.5" role="status">
          <ng-icon name="lucideLock" size="16" class="shrink-0" aria-hidden="true" />
          <span>Inserisci l'indirizzo del server e la tua chiave di accesso qui sopra per collegarti al tuo PC2 remoto.</span>
        </div>
      }

      @if (error(); as err) {
        <div class="alert" role="alert" [class.alert-warn]="err.kind === 'rate_limited'" [class.alert-danger]="err.kind !== 'rate_limited'">
          {{ err.message }}
        </div>
      }

      @if (actionBanner(); as banner) {
        <div
          class="alert"
          role="status"
          [class.alert-ok]="banner.kind === 'ok'"
          [class.alert-warn]="banner.kind === 'warn'"
          [class.alert-danger]="banner.kind === 'danger'"
        >
          {{ banner.text }}
        </div>
      }

      @if (loading() && !overview()) {
        <div class="grid gap-4 xl:grid-cols-[1.25fr_1fr]">
          <app-skeleton-card caption="Caricamento proiezione schermo PC2..." [rows]="4" />
          <app-skeleton-card caption="Caricamento Grail Chat e timeline azioni..." [rows]="4" />
        </div>
      } @else {
        <!-- Griglia principale responsive: Schermo PC + Grail Chat & Comandi -->
        <div class="grid gap-4 xl:grid-cols-[1.25fr_1fr]">
          <!-- 1. Proiezione Schermo PC: solo Tailscale diretto, pausa privacy -->
          <article class="grail-card flex flex-col gap-3.5 p-4 sm:p-5">
            <div class="flex flex-col gap-2.5">
              <div class="flex w-full min-w-0 items-start gap-2.5">
                <span
                  class="grail-icon-pill mt-0.5"
                  [class.grail-icon-pill-warn]="screenPrivacyPaused()"
                  [class.grail-icon-pill-danger]="screenKillSwitchActive() || killSwitchTriggered()"
                >
                  <ng-icon [name]="screenPrivacyPaused() ? 'lucideEyeOff' : 'lucideMonitor'" size="16" aria-hidden="true" />
                </span>
                <div class="min-w-0">
                  <h3 class="m-0 text-base font-semibold text-[var(--fg-primary)]">Schermo del PC</h3>
                  <p class="m-0 mt-0.5 text-xs text-[var(--fg-secondary)]">
                    Cifrato sul PC e aperto solo qui in memoria. Nessuno screenshot viene salvato.
                  </p>
                  @if (!session.hasDirectBackendUrl()) {
                    <p class="m-0 mt-1 text-xs text-[var(--warn)]">
                      Proiezione solo via Tailscale diretto: senza indirizzo Tailscale non parte e non c'è strada di riserva. Attiva Tailscale nel blocco in fondo alla scheda Dashboard di Grail sul PC, oppure controlla il PC da telefono con RustDesk.
                    </p>
                  }
                </div>
              </div>
              <p class="m-0 text-xs text-[var(--fg-secondary)]">{{ routeStatusLabel() }}</p>
              <span
                class="badge self-start"
                [class.badge-ok]="screenBadgeKind() === 'ok'"
                [class.badge-warn]="screenBadgeKind() === 'warn'"
                [class.badge-danger]="screenBadgeKind() === 'danger'"
                [class.badge-neutral]="screenBadgeKind() === 'neutral'"
              >
                @if (screenBadgeKind() === 'ok') {
                  <span class="grail-dot" aria-hidden="true"></span>
                }
                {{ screenBadgeLabel() }}
              </span>
            </div>

            <div class="flex flex-wrap items-center gap-2">
              @if (!screenWatching()) {
                <button
                  class="grail-btn grail-btn-primary"
                  type="button"
                  [disabled]="!session.isConfigured() || !session.hasDirectBackendUrl() || screenBusy() || killSwitchTriggered()"
                  (click)="startScreenProjection()"
                >
                  <ng-icon name="lucidePlay" size="15" aria-hidden="true" />
                  <span>Avvia proiezione schermo</span>
                </button>
              } @else {
                <button
                  class="grail-btn border-[var(--warn-border)] text-[var(--warn)]"
                  type="button"
                  [disabled]="screenBusy()"
                  (click)="stopScreenProjection()"
                >
                  <ng-icon name="lucideSquare" size="14" aria-hidden="true" />
                  <span>Ferma proiezione</span>
                </button>
                <button
                  class="grail-btn"
                  type="button"
                  [disabled]="screenBusy()"
                  (click)="pollScreenFrameOnce()"
                >
                  <ng-icon name="lucideRefreshCw" size="14" aria-hidden="true" />
                  <span>Aggiorna ora</span>
                </button>
              }
            </div>

            <!-- Area visualizzazione schermo -->
            <div
              class="grail-screen-frame flex-1 p-3"
              [class.grail-screen-frame-live]="screenWatching() && !!screenImageUrl() && !screenPrivacyPaused()"
              [class.grail-screen-frame-privacy]="screenPrivacyPaused()"
              [class.grail-screen-frame-danger]="screenKillSwitchActive()"
            >
              @if (screenKillSwitchActive()) {
                <div class="flex max-w-sm flex-col items-center gap-2 py-8">
                  <app-grail-orb size="lg" state="danger" />
                  <span class="badge badge-danger mt-1">Stop emergenza attivo</span>
                  <p class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Proiezione bloccata</p>
                  <p class="m-0 text-xs text-[var(--fg-secondary)]">
                    Lo Stop emergenza ha fermato subito la proiezione schermo. Per riattivarla sblocca Grail direttamente sul PC.
                  </p>
                </div>
              } @else if (screenPrivacyPaused()) {
                <div class="flex max-w-sm flex-col items-center gap-2 py-8" role="status">
                  <app-grail-orb size="lg" state="privacy" />
                  <span class="badge badge-warn mt-1">
                    <ng-icon name="lucideEyeOff" size="13" aria-hidden="true" />
                    Pausa privacy automatica
                  </span>
                  <p class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Schermo oscurato per proteggere i tuoi dati</p>
                  <p class="m-0 text-xs text-[var(--fg-secondary)]">
                    {{ screenPrivacyReason() || 'Rilevato un campo password, carta di pagamento o codice di sicurezza.' }}
                    Appena esci dalla schermata sensibile, la vista riprende da sola.
                  </p>
                </div>
              } @else if (screenImageUrl(); as imgUrl) {
                <div class="flex w-full flex-col gap-2">
                  <img
                    [src]="imgUrl"
                    alt="Proiezione schermo del PC via Tailscale"
                    draggable="false"
                    class="mx-auto max-h-[420px] w-full rounded-xl border border-[var(--border)] object-contain select-none"
                  />
                  <div class="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-[var(--border)] bg-[var(--surface-solid)] px-3 py-1.5 text-left text-xs text-[var(--fg-secondary)]">
                    <span class="truncate">
                      @if (screenWindowTitle()) {
                        Finestra: <strong class="text-[var(--fg-primary)]">{{ screenWindowTitle() }}</strong>
                      } @else {
                        Schermo protetto in memoria
                      }
                    </span>
                    @if (screenLastUpdatedUtc(); as ts) {
                      <span class="whitespace-nowrap">Aggiornato {{ ts | date: 'HH:mm:ss' : 'UTC' }} UTC</span>
                    }
                  </div>
                </div>
              } @else if (screenWatching()) {
                <div class="flex max-w-sm flex-col items-center gap-2.5 py-8">
                  <app-grail-orb size="lg" state="busy" />
                  <p class="m-0 text-sm font-semibold text-[var(--fg-primary)]">In attesa del primo fotogramma dal PC...</p>
                  <p class="m-0 text-xs text-[var(--fg-secondary)]">
                    Assicurati che in Grail sul PC, scheda Dashboard, il blocco Tailscale in fondo risulti pronto e la proiezione schermo sia attiva.
                  </p>
                </div>
              } @else {
                <div class="flex max-w-sm flex-col items-center gap-2.5 py-8">
                  <app-grail-orb size="lg" state="idle" />
                  <p class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Proiezione schermo spenta</p>
                  <p class="m-0 text-xs text-[var(--fg-secondary)]">
                    Premi <em>Avvia proiezione schermo</em> quando vuoi vedere cosa succede sul tuo PC. Nessuna immagine resta salvata.
                  </p>
                </div>
              }
            </div>

            @if (screenError(); as serr) {
              <div class="alert alert-danger" role="alert">{{ serr }}</div>
            }
          </article>

          <!-- 2. Grail Chat & Comandi Remoti -->
          <article class="grail-card flex flex-col gap-3.5 p-4 sm:p-5">
            <div class="flex items-start gap-2.5">
              <span class="grail-icon-pill mt-0.5">
                <ng-icon name="lucideMessageSquare" size="16" aria-hidden="true" />
              </span>
              <div>
                <h3 class="m-0 text-base font-semibold text-[var(--fg-primary)]">Grail Chat</h3>
                <p class="m-0 mt-0.5 text-xs text-[var(--fg-secondary)]">
                  Scrivi o usa un comando rapido. Le azioni sicure partono subito; quelle rischiose chiedono conferma; quelle irreversibili solo sul PC.
                </p>
              </div>
            </div>

            <!-- Voce Gemini Live in dashboard (Task 65): microfono unico
                 verde acceso / rosso spento, come nell'app. Audio in
                 streaming a Google solo a microfono verde; nessuna
                 registrazione salvata; comandi sulla stessa policy del PC. -->
            <div class="flex flex-col gap-2 rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3">
              <div class="flex flex-wrap items-center gap-2.5">
                <button
                  class="grail-btn min-h-11 px-4"
                  type="button"
                  [disabled]="!session.isConfigured() || voice.status() === 'connecting'"
                  [style.background]="voice.status() === 'live' || voice.status() === 'connecting' ? 'var(--ok)' : 'var(--danger-solid)'"
                  [style.border-color]="voice.status() === 'live' || voice.status() === 'connecting' ? 'var(--ok-border)' : 'var(--danger-border)'"
                  style="color: #fff"
                  [attr.aria-pressed]="voice.status() === 'live'"
                  [attr.aria-label]="voice.status() === 'live' ? 'Spegni microfono Gemini Live' : 'Accendi microfono Gemini Live'"
                  (click)="toggleVoice()"
                >
                  <ng-icon name="lucideMic" size="18" aria-hidden="true" />
                  <span>
                    {{
                      voice.status() === 'live'
                        ? 'Microfono acceso — parla pure'
                        : voice.status() === 'connecting'
                          ? 'Connessione voce...'
                          : 'Parla con Grail (Gemini Live)'
                    }}
                  </span>
                </button>
                @if (voice.status() === 'live') {
                  <span class="badge badge-ok" role="status">
                    <span class="grail-dot" aria-hidden="true"></span>
                    In ascolto {{ formatVoiceElapsed(voice.elapsedSeconds()) }} / tetto
                    {{ formatVoiceElapsed(voice.maxSessionSeconds()) }}
                  </span>
                }
                @if (voice.totalVoiceSeconds() > 0) {
                  <span class="text-xs text-[var(--fg-secondary)]">
                    Voce usata in questa apertura: {{ formatVoiceElapsed(voice.totalVoiceSeconds()) }} minuti
                    (a carico della tua chiave Gemini)
                  </span>
                }
              </div>
              <p class="m-0 text-xs text-[var(--fg-secondary)]">
                Con cuffiette puoi parlare ovunque: l'audio va a Google solo a microfono verde,
                nessuna registrazione viene salvata e il rosso chiude subito. I comandi vocali
                passano dalla stessa policy del PC. Senza chiave Gemini sul backend, quota o rete
                la voce non parte e il motivo viene dichiarato qui; la chat testuale resta.
              </p>
              @if (voice.errorMessage(); as voiceError) {
                <div class="alert alert-danger" role="alert">{{ voiceError }}</div>
              }
              @if (voice.transcript().length > 0) {
                <div class="flex max-h-40 flex-col gap-1.5 overflow-y-auto" aria-live="polite" aria-label="Trascrizione voce">
                  @for (line of voice.transcript(); track line.id) {
                    <p class="m-0 text-xs leading-relaxed text-[var(--fg-secondary)]">
                      <strong class="text-[var(--fg-primary)]">
                        {{ line.role === 'user' ? 'Tu:' : line.role === 'assistant' ? 'Grail:' : 'Avviso:' }}
                      </strong>
                      {{ line.text }}
                    </p>
                  }
                </div>
              }
            </div>

            <!-- Comandi rapidi sicuri (Task 43) -->
            <div class="flex flex-wrap gap-1.5" role="group" aria-label="Comandi rapidi">
              <button
                class="grail-chip"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured()"
                (click)="runQuickTool('get_system_status', {}, 'Controlla stato PC')"
              >
                <ng-icon name="lucideCpu" size="13" aria-hidden="true" />
                <span>Stato sistema</span>
              </button>
              <button
                class="grail-chip"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured()"
                (click)="runQuickTool('list_processes', { limit: 10 }, 'Processi attivi')"
              >
                <ng-icon name="lucideListChecks" size="13" aria-hidden="true" />
                <span>Processi attivi</span>
              </button>
              <button
                class="grail-chip"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured()"
                (click)="runQuickTool('os_media_control', { action: 'play_pause' }, 'Play/Pausa musica')"
              >
                <ng-icon name="lucidePlay" size="13" aria-hidden="true" />
                <span>Play / Pausa</span>
              </button>
              <button
                class="grail-chip"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured()"
                (click)="runQuickTool('os_media_control', { action: 'next' }, 'Brano successivo')"
              >
                <ng-icon name="lucideSkipForward" size="13" aria-hidden="true" />
                <span>Prossima canzone</span>
              </button>
              <button
                class="grail-chip"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured()"
                (click)="runQuickTool('suspend_pc', { action: 'lock' }, 'Blocca schermo')"
              >
                <ng-icon name="lucideLock" size="13" aria-hidden="true" />
                <span>Blocca schermo</span>
              </button>
              <button
                class="grail-chip"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured()"
                (click)="runQuickTool('suspend_pc', { action: 'suspend' }, 'Metti PC in standby')"
              >
                <ng-icon name="lucideMoonStar" size="13" aria-hidden="true" />
                <span>Sospendi PC</span>
              </button>
              <button
                class="grail-chip"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured()"
                (click)="runQuickTool('os_open_app', { app_name: 'fotocamera' }, 'Apri Fotocamera')"
              >
                <ng-icon name="lucideCamera" size="13" aria-hidden="true" />
                <span>Apri Fotocamera</span>
              </button>
              <button
                class="grail-chip"
                type="button"
                [disabled]="commandBusy() || !session.isConfigured() || !cameraRunning()"
                [title]="cameraRunning() ? 'Chiudi Fotocamera' : 'Fotocamera non attiva sul PC'"
                (click)="runQuickTool('os_close_camera', {}, 'Chiudi Fotocamera')"
              >
                <ng-icon name="lucideCamera" size="13" aria-hidden="true" />
                <span>Chiudi Fotocamera</span>
              </button>
              <span class="badge" [class.badge-ok]="cameraRunning()" [class.badge-neutral]="!cameraRunning()">
                {{ cameraRunning() ? 'Fotocamera attiva' : 'Fotocamera non attiva' }}
              </span>
            </div>

            <!-- Conferma inline per azioni rischiose (Tier 2) -->
            @if (pendingConfirmation(); as conf) {
              <div class="alert alert-warn space-y-2.5" role="alertdialog" aria-label="Conferma azione richiesta">
                <div class="flex items-center gap-2 text-sm font-semibold">
                  <ng-icon name="lucideShieldAlert" size="16" aria-hidden="true" />
                  <span>Conferma richiesta: {{ conf.label }}</span>
                </div>
                <p class="m-0 text-xs">{{ conf.detail }}</p>
                <div class="flex flex-wrap gap-2">
                  <button
                    class="grail-btn grail-btn-primary min-h-8 px-3 py-1 text-xs"
                    type="button"
                    [disabled]="commandBusy()"
                    (click)="confirmPendingRiskyAction()"
                  >Conferma ed esegui</button>
                  <button
                    class="grail-btn min-h-8 px-3 py-1 text-xs"
                    type="button"
                    (click)="cancelPendingConfirmation()"
                  >Annulla</button>
                </div>
              </div>
            }

            <!-- Area messaggi chat -->
            <div
              class="flex max-h-[300px] min-h-[190px] flex-1 flex-col gap-2.5 overflow-y-auto rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3"
              aria-live="polite"
            >
              @if (chatMessages().length === 0) {
                <div class="m-auto max-w-xs space-y-1 text-center">
                  <p class="m-0 text-xs font-medium text-[var(--fg-primary)]">Pronto a ricevere comandi</p>
                  <p class="m-0 text-xs text-[var(--fg-secondary)]">
                    Prova a scrivere <em>"Quanto spazio libero ho su C?"</em> oppure <em>"Metti in pausa la musica"</em>.
                  </p>
                </div>
              } @else {
                @for (msg of chatMessages(); track msg.id) {
                  <div
                    class="px-3.5 py-2.5 text-xs leading-relaxed whitespace-pre-wrap"
                    [class.grail-bubble-user]="msg.role === 'user'"
                    [class.grail-bubble-assistant]="msg.role === 'assistant'"
                    [class.grail-bubble-system]="msg.role === 'system'"
                  >
                    <div class="mb-1 flex items-center justify-between gap-3 text-[10px] font-semibold uppercase tracking-wider text-[var(--fg-secondary)]">
                      <span>{{ msg.role === 'user' ? 'Tu' : (msg.role === 'assistant' ? 'Grail' : 'Avviso') }}</span>
                      <span>{{ msg.timestampUtc | date: 'HH:mm:ss' : 'UTC' }}</span>
                    </div>
                    <div>{{ msg.text }}</div>
                  </div>
                }
              }

              @if (chatBusy()) {
                <div class="grail-bubble-assistant flex items-center gap-2 px-3 py-2 text-xs text-[var(--fg-secondary)]">
                  <ng-icon name="lucideRefreshCw" size="13" class="animate-spin text-[var(--accent)]" aria-hidden="true" />
                  <span>Grail sta elaborando la risposta...</span>
                </div>
              }
            </div>

            <!-- Input invio chat -->
            <form class="flex gap-2" (ngSubmit)="sendChatMessage()">
              <input
                class="grail-input flex-1"
                type="text"
                name="pc2ChatInput"
                aria-label="Messaggio per Grail"
                [ngModel]="chatInput()"
                (ngModelChange)="chatInput.set($event)"
                placeholder="Chiedi a Grail o dai un comando al PC..."
                [disabled]="chatBusy() || !session.isConfigured()"
                autocomplete="off"
              />
              <button
                class="grail-btn grail-btn-primary px-4"
                type="submit"
                [disabled]="chatBusy() || !chatInput().trim() || !session.isConfigured()"
              >
                <ng-icon name="lucideSend" size="15" aria-hidden="true" />
                <span class="hidden sm:inline">{{ chatBusy() ? 'Invio...' : 'Invia' }}</span>
              </button>
            </form>
          </article>
        </div>

        <!-- 3. Timeline Azioni Remote -->
        <article class="grail-card p-4 sm:p-5">
          <div class="mb-3.5 flex flex-wrap items-center justify-between gap-2">
            <div class="flex items-start gap-2.5">
              <span class="grail-icon-pill mt-0.5">
                <ng-icon name="lucideActivity" size="16" aria-hidden="true" />
              </span>
              <div>
                <h3 class="m-0 text-base font-semibold text-[var(--fg-primary)]">Timeline azioni e comandi</h3>
                <p class="m-0 mt-0.5 text-xs text-[var(--fg-secondary)]">
                  Cronologia delle richieste inviate a Grail da remoto, con livello di sicurezza ed esito.
                </p>
              </div>
            </div>
            <span class="badge badge-accent">
              {{ recentCommands().length }} azioni recenti
            </span>
          </div>

          @if (recentCommands().length > 0) {
            <!-- Vista a card compatte su telefono -->
            <div class="space-y-2.5 sm:hidden">
              @for (cmd of recentCommands(); track cmd.id) {
                <div class="rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3 text-xs">
                  <div class="flex items-center justify-between gap-2">
                    <span class="font-semibold text-[var(--fg-primary)]">{{ formatToolLabel(cmd.tool_name) }}</span>
                    <span
                      class="badge"
                      [class.badge-ok]="cmd.status === 'completed'"
                      [class.badge-warn]="cmd.status === 'pending' || cmd.status === 'dispatched' || cmd.status === 'awaiting_whatsapp_confirmation'"
                      [class.badge-danger]="cmd.status === 'failed' || cmd.status === 'denied' || cmd.status === 'expired'"
                    >
                      {{ formatRemoteStatus(cmd.status) }}
                    </span>
                  </div>
                  <div class="mt-1 flex flex-wrap items-center gap-2 text-[11px] text-[var(--fg-secondary)]">
                    <span>{{ cmd.created_utc | date: 'dd/MM HH:mm:ss' : 'UTC' }} UTC</span>
                    <span>·</span>
                    <span>{{ formatConfirmationTier(cmd.confirmation_tier) }}</span>
                  </div>
                  <p class="m-0 mt-1.5 whitespace-pre-wrap text-[var(--fg-primary)]">
                    {{ cmd.dashboard_detail || cmd.whatsapp_summary || 'In elaborazione...' }}
                  </p>
                </div>
              }
            </div>

            <!-- Vista tabella su tablet/desktop -->
            <div class="hidden overflow-x-auto rounded-xl border border-[var(--border)] sm:block">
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
                      <td class="whitespace-nowrap text-xs text-[var(--fg-secondary)]">{{ cmd.created_utc | date: 'dd/MM HH:mm:ss' : 'UTC' }}</td>
                      <td class="text-xs font-semibold text-[var(--fg-primary)]">{{ formatToolLabel(cmd.tool_name) }}</td>
                      <td class="text-xs text-[var(--fg-secondary)]">{{ formatConfirmationTier(cmd.confirmation_tier) }}</td>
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
                      <td class="max-w-md whitespace-pre-wrap text-xs text-[var(--fg-primary)]">
                        {{ cmd.dashboard_detail || cmd.whatsapp_summary || 'In elaborazione...' }}
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          } @else {
            <p class="m-0 rounded-xl border border-dashed border-[var(--border)] bg-[var(--surface-alt)] px-4 py-5 text-center text-sm text-[var(--fg-secondary)]">
              Nessuna azione remota recente. Usa i pulsanti rapidi o scrivi nella chat qui sopra per iniziare.
            </p>
          }
        </article>

        <!-- 4. Stato Completo PC2: Salute, Osservatore, Percezione, Occhi, Tailscale, Report -->
        <div class="grid gap-3.5 sm:grid-cols-2 lg:grid-cols-3">
          <!-- Salute PC -->
          <article class="grail-card p-4">
            <div class="mb-2.5 flex items-center justify-between gap-2">
              <div class="flex items-center gap-2">
                <span
                  class="grail-icon-pill"
                  [class.grail-icon-pill-ok]="overview()?.device_status?.state === 'online'"
                  [class.grail-icon-pill-warn]="overview()?.device_status?.state === 'standby' || overview()?.device_status?.state === 'hibernate'"
                  [class.grail-icon-pill-neutral]="!overview()?.device_status || overview()?.device_status?.state === 'unknown'"
                >
                  <ng-icon name="lucideCpu" size="15" aria-hidden="true" />
                </span>
                <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Salute PC</h3>
              </div>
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
                <p class="m-0 mt-1 text-xs font-medium text-[var(--fg-primary)]">{{ ds.last_power_event_title }}</p>
              }
            } @else {
              <p class="m-0 text-xs text-[var(--fg-secondary)]">In attesa del primo segnale dal PC.</p>
            }
          </article>

          <!-- Osservatore automatico -->
          <article class="grail-card p-4">
            <div class="mb-2.5 flex items-center justify-between gap-2">
              <div class="flex items-center gap-2">
                <span
                  class="grail-icon-pill"
                  [class.grail-icon-pill-ok]="overview()?.telemetry?.observer_enabled && (overview()?.telemetry?.observer_alerts_count ?? 0) === 0"
                  [class.grail-icon-pill-warn]="(overview()?.telemetry?.observer_alerts_count ?? 0) > 0"
                  [class.grail-icon-pill-neutral]="!overview()?.telemetry?.observer_enabled"
                >
                  <ng-icon name="lucideShieldCheck" size="15" aria-hidden="true" />
                </span>
                <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Osservatore</h3>
              </div>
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
            <div class="mb-2.5 flex items-center justify-between gap-2">
              <div class="flex items-center gap-2">
                <span
                  class="grail-icon-pill"
                  [class.grail-icon-pill-ok]="overview()?.telemetry?.perception_enabled"
                  [class.grail-icon-pill-neutral]="!overview()?.telemetry?.perception_enabled"
                >
                  <ng-icon name="lucideBell" size="15" aria-hidden="true" />
                </span>
                <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Promemoria</h3>
              </div>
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
          <article
            class="grail-card p-4"
            [class.border-[var(--warn-border)]]="overview()?.telemetry?.eyes_state === 'paused_privacy'"
          >
            <div class="mb-2.5 flex items-center justify-between gap-2">
              <div class="flex items-center gap-2">
                <span
                  class="grail-icon-pill"
                  [class.grail-icon-pill-ok]="overview()?.telemetry?.eyes_state === 'watching'"
                  [class.grail-icon-pill-warn]="overview()?.telemetry?.eyes_state === 'paused_privacy'"
                  [class.grail-icon-pill-danger]="overview()?.telemetry?.eyes_state === 'blocked_killswitch'"
                  [class.grail-icon-pill-neutral]="!overview()?.telemetry || overview()?.telemetry?.eyes_state === 'off'"
                >
                  <ng-icon [name]="overview()?.telemetry?.eyes_state === 'paused_privacy' ? 'lucideEyeOff' : 'lucideEye'" size="15" aria-hidden="true" />
                </span>
                <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Occhi e Privacy</h3>
              </div>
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
            <div class="mb-2.5 flex items-center justify-between gap-2">
              <div class="flex items-center gap-2">
                <span
                  class="grail-icon-pill"
                  [class.grail-icon-pill-ok]="overview()?.telemetry?.tailscale_connected"
                  [class.grail-icon-pill-warn]="overview()?.telemetry?.tailscale_installed && !overview()?.telemetry?.tailscale_connected"
                  [class.grail-icon-pill-neutral]="!overview()?.telemetry?.tailscale_installed"
                >
                  <ng-icon name="lucideNetwork" size="15" aria-hidden="true" />
                </span>
                <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Rete privata</h3>
              </div>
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
            <p class="m-0 mt-1.5 text-xs font-medium text-[var(--fg-primary)]">
              Strada attiva: {{ formatActiveRouteLabel() }}
            </p>
          </article>

          <!-- Controllo remoto vero (RustDesk) -->
          <article class="grail-card p-4">
            <div class="mb-2.5 flex items-center justify-between gap-2">
              <div class="flex items-center gap-2">
                <span
                  class="grail-icon-pill"
                  [class.grail-icon-pill-ok]="overview()?.telemetry?.rustdesk_running"
                  [class.grail-icon-pill-warn]="overview()?.telemetry?.rustdesk_installed && !overview()?.telemetry?.rustdesk_running"
                  [class.grail-icon-pill-neutral]="!overview()?.telemetry?.rustdesk_installed"
                >
                  <ng-icon name="lucideMonitor" size="15" aria-hidden="true" />
                </span>
                <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Controllo desktop (RustDesk)</h3>
              </div>
              <span
                class="badge"
                [class.badge-ok]="overview()?.telemetry?.rustdesk_running"
                [class.badge-warn]="overview()?.telemetry?.rustdesk_installed && !overview()?.telemetry?.rustdesk_running"
                [class.badge-neutral]="!overview()?.telemetry?.rustdesk_installed"
              >
                {{ formatRustDeskBadge() }}
              </span>
            </div>
            @if (overview()?.telemetry?.rustdesk_id) {
              <div class="mb-2 flex items-center justify-between gap-2 rounded-lg border border-[var(--border-subtle)] bg-[var(--bg-subtle)] px-2.5 py-1.5">
                <span class="font-mono text-sm font-semibold text-[var(--fg-primary)]">
                  ID: {{ overview()?.telemetry?.rustdesk_id }}
                </span>
                <button
                  type="button"
                  class="grail-btn grail-btn-secondary !px-2 !py-1 !text-xs"
                  (click)="copyRustDeskId()"
                >
                  {{ rustDeskIdCopied() ? 'Copiato' : 'Copia ID' }}
                </button>
              </div>
            }
            <p class="m-0 text-xs text-[var(--fg-secondary)]">
              {{ overview()?.telemetry?.rustdesk_summary || 'RustDesk è lo strumento gratuito per controllare mouse e tastiera del PC dall\'app sul telefono. La password permanente resta protetta solo sul PC.' }}
            </p>
            @if (overview()?.telemetry?.rustdesk_server_mode) {
              <p class="m-0 mt-1 text-[11px] text-[var(--fg-secondary)]">
                Server: {{ overview()?.telemetry?.rustdesk_server_mode === 'custom' ? 'Server proprio configurato' : 'Server pubblici gratuiti RustDesk' }}
              </p>
            }
            <div class="mt-2.5 flex flex-wrap items-center gap-1.5">
              <a
                class="grail-btn grail-btn-primary !min-h-8 !px-2.5 !py-1 !text-xs no-underline"
                [href]="rustDeskLaunchUri()"
                (click)="onOpenRustDeskClick()"
              >
                <ng-icon name="lucideExternalLink" size="13" aria-hidden="true" />
                <span>Apri RustDesk</span>
              </a>
              <button
                type="button"
                class="grail-btn !min-h-8 !px-2.5 !py-1 !text-xs"
                [attr.aria-expanded]="rustDeskGuideOpen()"
                (click)="toggleRustDeskGuide()"
              >
                <ng-icon name="lucideHelpCircle" size="13" aria-hidden="true" />
                <span>{{ rustDeskGuideOpen() ? 'Chiudi guida' : '? Guida' }}</span>
              </button>
            </div>
            @if (rustDeskLaunchHint()) {
              <p class="m-0 mt-2 text-[11px] text-[var(--fg-secondary)]">
                Se l'app RustDesk non si è aperta sul telefono, installala prima dai link ufficiali qui sotto.
              </p>
            }
            @if (rustDeskGuideOpen()) {
              <div class="mt-2.5 space-y-2 rounded-xl border border-[var(--border)] bg-[var(--surface-alt)] p-3 text-xs">
                <div class="flex items-center gap-1.5 font-semibold text-[var(--fg-primary)]">
                  <ng-icon name="lucideSmartphone" size="14" aria-hidden="true" />
                  <span>Guida rapida RustDesk da telefono</span>
                </div>
                <ol class="m-0 list-decimal space-y-1 pl-4 text-[var(--fg-secondary)]">
                  <li>Installa l'app ufficiale RustDesk sul telefono dai link qui sotto.</li>
                  <li>Copia l'ID del tuo PC qui sopra (o apri RustDesk sul PC) e incollalo nell'app sul telefono.</li>
                  <li>Inserisci la tua password permanente (salvata solo sul PC) oppure conferma sullo schermo.</li>
                </ol>
                <div class="alert alert-warn !p-2 text-[11px]">
                  <strong>Nota Play Store assente:</strong> RustDesk non è disponibile su Google Play Store. Su Android scarica sempre l'APK ufficiale <code>aarch64</code> solo dalla pagina ufficiale GitHub Releases.
                </div>
                <div class="flex flex-wrap gap-1.5">
                  <a
                    class="grail-chip no-underline"
                    [href]="rustDeskAndroidApkUrl"
                    target="_blank"
                    rel="noopener noreferrer"
                  >Android APK ufficiale (GitHub aarch64)</a>
                  <a
                    class="grail-chip no-underline"
                    [href]="rustDeskIosAppStoreUrl"
                    target="_blank"
                    rel="noopener noreferrer"
                  >App Store iOS (iPhone / iPad)</a>
                </div>
              </div>
            }
          </article>

          <!-- Ultimo Report Cifrato & Collegamenti -->
          <article class="grail-card p-4">
            <div class="mb-2.5 flex items-center justify-between gap-2">
              <div class="flex items-center gap-2">
                <span class="grail-icon-pill">
                  <ng-icon name="lucideFileLock2" size="15" aria-hidden="true" />
                </span>
                <h3 class="m-0 text-sm font-semibold text-[var(--fg-primary)]">Report protetti</h3>
              </div>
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
              <p class="m-0 text-xs text-[var(--fg-secondary)]">Nessun report protetto caricato sul server.</p>
            }
            <div class="mt-3 flex flex-wrap gap-1.5">
              <a class="grail-chip no-underline" routerLink="/reports">Report</a>
              <a class="grail-chip no-underline" routerLink="/diff">Confronta</a>
              <a class="grail-chip no-underline" routerLink="/status">Dettaglio PC</a>
              <a class="grail-chip no-underline" routerLink="/audit">Registro accessi</a>
            </div>
          </article>
        </div>
      }
    </div>
  `,
})
export class Pc2Page implements OnDestroy {
  readonly session = inject(SessionConfigService);
  private readonly api = inject(BackendApiService);
  readonly voice = inject(GeminiLiveService);
  readonly formatVoiceElapsed = formatElapsed;
  private readonly screenCrypto = inject(ScreenCryptoService);

  readonly rustDeskAndroidApkUrl = 'https://github.com/rustdesk/rustdesk/releases/latest';
  readonly rustDeskIosAppStoreUrl = 'https://apps.apple.com/app/rustdesk-remote-desktop/id1588020488';

  readonly loading = signal(false);
  readonly error = signal<NormalizedApiError | null>(null);
  readonly actionBanner = signal<{ kind: 'ok' | 'warn' | 'danger'; text: string } | null>(null);
  readonly overview = signal<Pc2OverviewDto | null>(null);
  private lastLoadedContext = '';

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
  readonly cameraRunning = computed(() => this.overview()?.telemetry?.camera_running === true);

  readonly heroOrbState = computed<GrailOrbState>(() => {
    if (this.killSwitchTriggered() || this.screenKillSwitchActive() || this.overview()?.telemetry?.kill_switch_engaged) {
      return 'danger';
    }
    if (this.screenPrivacyPaused() || this.overview()?.telemetry?.eyes_state === 'paused_privacy') {
      return 'privacy';
    }
    if (this.loading() || this.chatBusy() || this.commandBusy() || this.screenBusy()) {
      return 'busy';
    }
    if (this.overview()?.remote_status.connected) {
      return 'online';
    }
    return 'idle';
  });

  readonly screenBadgeKind = computed<'ok' | 'warn' | 'danger' | 'neutral'>(() => {
    if (this.screenKillSwitchActive() || this.killSwitchTriggered()) return 'danger';
    if (this.screenPrivacyPaused()) return 'warn';
    if (this.screenWatching() && this.screenImageUrl()) return 'ok';
    return 'neutral';
  });

  readonly screenBadgeLabel = computed(() => {
    if (this.screenKillSwitchActive() || this.killSwitchTriggered()) return 'Stop emergenza';
    if (this.screenPrivacyPaused()) return 'Oscurato per privacy';
    if (this.screenWatching() && this.screenImageUrl()) {
      return 'In diretta (Tailscale)';
    }
    if (this.screenWatching()) return 'In attesa dal PC';
    return 'Spento';
  });

  constructor() {
    effect(() => {
      const configured = this.session.isConfigured();
      const contextKey = `${this.session.backendUrl()}|${this.session.directBackendUrl()}|${this.session.deviceId()}`;
      if (!configured) {
        this.lastLoadedContext = '';
        this.overview.set(null);
        return;
      }

      if (contextKey !== this.lastLoadedContext) {
        this.lastLoadedContext = contextKey;
        void this.refreshOverview();
      }
    });
  }

  ngOnDestroy(): void {
    // Lasciando la pagina il microfono si spegne subito (rosso).
    if (this.voice.isActive) {
      this.voice.stop();
    }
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
      // Se il PC segnala l'indirizzo HTTPS Tailscale pronto (tailscale serve
      // automatico), usalo senza far copiare porte a mano.
      this.session.adoptDirectBackendUrl(ov.telemetry?.tailscale_direct_url ?? '');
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

      this.armScreenPollTimer();
      if (this.screenLeaseTimer !== null) {
        clearInterval(this.screenLeaseTimer);
      }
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
      // Strada cambiata a proiezione avviata (es. fallback o diretto tornato):
      // riarma il timer con l'intervallo della strada reale.
      this.armScreenPollTimer();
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

  async toggleVoice(): Promise<void> {
    if (!this.session.isConfigured() && !this.voice.isActive) return;
    await this.voice.toggle();
    if (this.voice.status() === 'live' || this.voice.status() === 'off') {
      void this.refreshOverview();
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
      if (toolName === 'os_close_camera' || toolName === 'os_open_app') {
        // Stato Fotocamera aggiornato senza refresh manuale (il processo
        // UWP può metterci qualche secondo a uscire/avviarsi).
        setTimeout(() => void this.refreshOverview(), 2500);
      }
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
    if (this.voice.isActive) {
      this.voice.stop('Stop emergenza: microfono spento subito.');
    }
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

  routeStatusLabel(): string {
    if (!this.session.hasDirectBackendUrl()) {
      return 'Schermo: serve indirizzo Tailscale diretto. Dati e comandi possono usare Render; lo schermo no.';
    }
    if (this.session.activeRoute() === 'direct') {
      return 'Schermo: Tailscale diretto.';
    }
    if (this.session.directRouteError()) {
      return `Schermo fermo: Tailscale non ha risposto (${this.session.directRouteError()}). Controlla il blocco Tailscale in fondo alla scheda Dashboard di Grail sul PC, oppure usa RustDesk da telefono.`;
    }
    return 'Schermo: solo Tailscale diretto, nessuna strada di riserva.';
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
      case 'paused_auto':
        return 'Attivi (pausa automatica)';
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

  readonly rustDeskIdCopied = signal(false);
  readonly rustDeskGuideOpen = signal(false);
  readonly rustDeskLaunchHint = signal(false);

  readonly rustDeskLaunchUri = computed(() => {
    const rawId = this.overview()?.telemetry?.rustdesk_id?.trim() ?? '';
    const compact = rawId.replace(/\s+/g, '');
    if (compact && /^[A-Za-z0-9-]{6,32}$/.test(compact)) {
      return `rustdesk://${compact}`;
    }
    return 'rustdesk://';
  });

  toggleRustDeskGuide(): void {
    this.rustDeskGuideOpen.update((v) => !v);
  }

  onOpenRustDeskClick(): void {
    this.rustDeskLaunchHint.set(true);
  }

  formatRustDeskBadge(): string {
    const tel = this.overview()?.telemetry;
    if (!tel) return 'Non verificato';
    if (tel.rustdesk_running) return 'Attivo';
    if (tel.rustdesk_installed) return 'Fermo (0 RAM)';
    return 'Non installato';
  }

  formatActiveRouteLabel(): string {
    const route = this.session.activeRoute();
    if (route === 'direct') return 'Diretta privata Tailscale';
    if (this.session.routeFallbackUsed()) return 'Dati/comandi via Render (Tailscale non ha risposto)';
    const pcRoute = this.overview()?.telemetry?.remote_route_active;
    if (pcRoute === 'tailscale_direct') return 'Cloud Render (PC pronto su Tailscale)';
    return 'Dati/comandi via Render';
  }

  async copyRustDeskId(): Promise<void> {
    const id = this.overview()?.telemetry?.rustdesk_id?.trim();
    if (!id || typeof navigator === 'undefined' || !navigator.clipboard) {
      return;
    }
    try {
      await navigator.clipboard.writeText(id);
      this.rustDeskIdCopied.set(true);
      setTimeout(() => this.rustDeskIdCopied.set(false), 2000);
    } catch {
      // Ignore clipboard permission errors.
    }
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
      case 'os_open_app':
        return 'Apri app';
      case 'os_close_camera':
        return 'Chiudi Fotocamera';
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

  /** Fotogrammi solo via Tailscale diretto. */
  screenPollIntervalMs(): number {
    return 700;
  }

  private armScreenPollTimer(): void {
    if (this.screenPollTimer !== null) {
      clearInterval(this.screenPollTimer);
      this.screenPollTimer = null;
    }
    this.screenPollTimer = setInterval(() => {
      if (this.screenWatching() && this.session.isConfigured()) {
        void this.pollScreenFrameOnce();
      }
    }, this.screenPollIntervalMs());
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
