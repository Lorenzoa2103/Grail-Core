import { Component, computed, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { NgIcon, provideIcons } from '@ng-icons/core';
import {
  lucideActivity,
  lucideChevronDown,
  lucideChevronUp,
  lucideFileText,
  lucideGitCompareArrows,
  lucideKeyRound,
  lucideLogOut,
  lucideMonitor,
  lucideMoon,
  lucideScrollText,
  lucideSettings,
  lucideShieldCheck,
  lucideSun,
  lucideX,
} from '@ng-icons/lucide';
import { BrnSeparatorImports } from '@spartan-ng/brain/separator';
import { BackendApiService } from './services/backend-api.service';
import { SessionConfigService } from './services/session-config.service';
import { ThemeService } from './services/theme.service';
import { GrailOrbComponent, GrailOrbState } from './ui/grail-orb.component';
import { SquashToggleComponent } from './ui/squash-toggle.component';

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [
    FormsModule,
    RouterLink,
    RouterLinkActive,
    RouterOutlet,
    NgIcon,
    BrnSeparatorImports,
    GrailOrbComponent,
    SquashToggleComponent,
  ],
  viewProviders: [
    provideIcons({
      lucideActivity,
      lucideChevronDown,
      lucideChevronUp,
      lucideFileText,
      lucideGitCompareArrows,
      lucideKeyRound,
      lucideLogOut,
      lucideMonitor,
      lucideMoon,
      lucideScrollText,
      lucideSettings,
      lucideShieldCheck,
      lucideSun,
      lucideX,
    }),
  ],
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App {
  readonly session = inject(SessionConfigService);
  readonly theme = inject(ThemeService);
  private readonly api = inject(BackendApiService);

  readonly urlInput = signal(this.session.backendUrl());
  readonly directUrlInput = signal(this.session.directBackendUrl());
  readonly apiKeyInput = signal(this.session.apiKey());
  readonly deviceIdInput = signal(this.session.deviceId());
  readonly persistSessionInput = signal(this.session.persistInSessionStorage());

  readonly connectionBanner = signal<{ kind: 'ok' | 'warn' | 'danger'; text: string } | null>(null);
  readonly checking = signal(false);
  readonly settingsMenuOpen = signal(false);
  readonly connectionPanelOpen = signal(!this.session.isConfigured());

  readonly headerOrbState = computed<GrailOrbState>(() => {
    if (this.checking()) return 'busy';
    if (this.session.isConfigured()) return 'online';
    return 'idle';
  });

  constructor() {
    effect(() => {
      const configuredUrl = this.session.backendUrl();
      if (configuredUrl && !this.urlInput().trim()) {
        this.urlInput.set(configuredUrl);
      }
    });

    const prefill = this.session.launchPrefill();
    if (prefill) {
      this.urlInput.set(this.session.backendUrl());
      this.directUrlInput.set(this.session.directBackendUrl());
      this.deviceIdInput.set(this.session.deviceId());
      const parts: string[] = [];
      if (prefill.applied.length > 0) {
        parts.push(`Campi già compilati da Grail: ${prefill.applied.join(', ')}. Inserisci la chiave e premi Connetti.`);
      }
      if (prefill.keptExisting.length > 0) {
        parts.push(
          `Valori già salvati mantenuti senza sovrascriverli: ${prefill.keptExisting.join(', ')}. Correggili nel form se non sono più giusti.`,
        );
      }
      parts.push(...prefill.warnings.map((w) => `Attenzione: ${w}.`));
      if (parts.length > 0) {
        this.connectionPanelOpen.set(true);
        this.connectionBanner.set({
          kind: prefill.warnings.length > 0 || prefill.keptExisting.length > 0 ? 'warn' : 'ok',
          text: parts.join(' '),
        });
      }
    }

    if (this.session.stripForbiddenUrlSecrets()) {
      this.connectionPanelOpen.set(true);
      this.connectionBanner.set({
        kind: 'warn',
        text: "Per sicurezza abbiamo rimosso i dati riservati dall'indirizzo web: inserisci la chiave solo nel campo qui sopra.",
      });
    }
  }

  toggleSettingsMenu(): void {
    this.settingsMenuOpen.update((v) => !v);
  }

  closeSettingsMenu(): void {
    this.settingsMenuOpen.set(false);
  }

  toggleConnectionPanel(): void {
    this.connectionPanelOpen.update((v) => !v);
  }

  toggleQuickTheme(): void {
    this.theme.setMode(this.theme.isDark() ? 'light' : 'dark');
  }

  async applyAndVerify(): Promise<void> {
    this.connectionBanner.set(null);
    const saved = this.session.configure({
      backendUrl: this.urlInput(),
      directBackendUrl: this.directUrlInput(),
      apiKey: this.apiKeyInput(),
      deviceId: this.deviceIdInput(),
      persistInSessionStorage: this.persistSessionInput(),
    });

    if (!saved.ok) {
      this.connectionBanner.set({ kind: 'danger', text: saved.error ?? 'Impostazioni non valide.' });
      return;
    }

    this.checking.set(true);
    try {
      const health = await this.api.getHealth();
      if (!this.session.apiKey().trim()) {
        this.connectionBanner.set({
          kind: 'warn',
          text: `Server raggiungibile (v${health.version}), ma serve la chiave di accesso per vedere report e cronologia.`,
        });
        return;
      }

      // Verifica immediata della chiave con una chiamata leggera.
      await this.api.listReports(1);
      this.connectionPanelOpen.set(false);
      this.connectionBanner.set({
        kind: 'ok',
        text: `Collegato a ${health.service} (v${health.version}). Chiave ricordata ${this.session.persistInSessionStorage() ? 'solo finché resta aperta questa scheda del browser' : 'solo fino al ricaricamento della pagina'}.`,
      });
    } catch (err) {
      const normalized = this.api.normalizeError(err);
      this.connectionPanelOpen.set(true);
      this.connectionBanner.set({
        kind: normalized.kind === 'rate_limited' ? 'warn' : 'danger',
        text: `${normalized.message}`,
      });
    } finally {
      this.checking.set(false);
    }
  }

  disconnect(): void {
    if (this.session.isConfigured() && this.session.hasDirectBackendUrl()) {
      void this.api.setPc2ScreenLease(false, 10).catch(() => {});
    }
    this.session.clearAll();
    this.urlInput.set(this.session.backendUrl());
    this.directUrlInput.set('');
    this.apiKeyInput.set('');
    this.deviceIdInput.set('');
    this.persistSessionInput.set(this.session.persistInSessionStorage());
    this.connectionPanelOpen.set(true);
    this.connectionBanner.set({
      kind: 'ok',
      text: 'Disconnesso subito: chiave di accesso, frase segreta e proiezione schermo rimosse.',
    });
  }
}
