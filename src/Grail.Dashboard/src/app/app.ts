import { Component, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { BackendApiService } from './services/backend-api.service';
import { SessionConfigService } from './services/session-config.service';

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [FormsModule, RouterLink, RouterLinkActive, RouterOutlet],
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App {
  readonly session = inject(SessionConfigService);
  private readonly api = inject(BackendApiService);

  readonly urlInput = signal(this.session.backendUrl());
  readonly apiKeyInput = signal(this.session.apiKey());
  readonly deviceIdInput = signal(this.session.deviceId());
  readonly persistSessionInput = signal(this.session.persistInSessionStorage());

  readonly connectionBanner = signal<{ kind: 'ok' | 'warn' | 'danger'; text: string } | null>(null);
  readonly checking = signal(false);

  constructor() {
    effect(() => {
      const configuredUrl = this.session.backendUrl();
      if (configuredUrl && !this.urlInput().trim()) {
        this.urlInput.set(configuredUrl);
      }
    });

    if (this.session.stripForbiddenUrlSecrets()) {
      this.connectionBanner.set({
        kind: 'warn',
        text: 'Parametri sensibili rimossi dall\'URL: la API key non va mai passata in GET o nell\'indirizzo, inseriscila solo nel campo qui sopra.',
      });
    }
  }

  async applyAndVerify(): Promise<void> {
    this.connectionBanner.set(null);
    const saved = this.session.configure({
      backendUrl: this.urlInput(),
      apiKey: this.apiKeyInput(),
      deviceId: this.deviceIdInput(),
      persistInSessionStorage: this.persistSessionInput(),
    });

    if (!saved.ok) {
      this.connectionBanner.set({ kind: 'danger', text: saved.error ?? 'Configurazione non valida.' });
      return;
    }

    this.checking.set(true);
    try {
      const health = await this.api.getHealth();
      if (!this.session.apiKey().trim()) {
        this.connectionBanner.set({
          kind: 'warn',
          text: `Backend raggiungibile (${health.status}, v${health.version}), ma manca la API key client per leggere report e audit.`,
        });
        return;
      }

      // Verify client key immediately with a lightweight authenticated call.
      await this.api.listReports(1);
      this.connectionBanner.set({
        kind: 'ok',
        text: `Connesso a ${health.service} v${health.version} (${health.status}). Chiave client ricordata solo in ${this.session.persistInSessionStorage() ? 'sessionStorage (sessione browser)' : 'memoria RAM'}.`,
      });
    } catch (err) {
      const normalized = this.api.normalizeError(err);
      this.connectionBanner.set({
        kind: normalized.kind === 'rate_limited' ? 'warn' : 'danger',
        text: `${normalized.errorCode}: ${normalized.message}`,
      });
    } finally {
      this.checking.set(false);
    }
  }

  disconnect(): void {
    this.session.clearAll();
    this.urlInput.set(this.session.backendUrl());
    this.apiKeyInput.set('');
    this.deviceIdInput.set('');
    this.persistSessionInput.set(this.session.persistInSessionStorage());
    this.connectionBanner.set({
      kind: 'ok',
      text: 'Sessione pulita: API key e passphrase rimosse da memoria e sessionStorage.',
    });
  }
}
