import { provideHttpClient, withFetch } from '@angular/common/http';
import {
  ApplicationConfig,
  inject,
  provideAppInitializer,
  provideBrowserGlobalErrorListeners,
} from '@angular/core';
import { provideRouter } from '@angular/router';
import { routes } from './app.routes';
import { SessionConfigService } from './services/session-config.service';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideHttpClient(withFetch()),
    provideRouter(routes),
    provideAppInitializer(async () => {
      const session = inject(SessionConfigService);
      // Task 63: prima il prefill non segreto da "Apri dashboard", poi il
      // default runtime (che non sovrascrive un backend già compilato).
      session.applyLaunchPrefillFromUrl();
      await session.loadRuntimeConfig();
    }),
  ],
};
