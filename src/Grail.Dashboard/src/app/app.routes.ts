import { Routes } from '@angular/router';
import { Pc2Page } from './pages/pc2-page';

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'pc2' },
  { path: 'pc2', component: Pc2Page, title: 'PC2 Remoto — Grail' },
  {
    path: 'status',
    loadComponent: () => import('./pages/status-page').then((m) => m.StatusPage),
    title: 'Stato PC — Grail',
  },
  {
    path: 'reports',
    loadComponent: () => import('./pages/reports-page').then((m) => m.ReportsPage),
    title: 'Report Cifrati — Grail',
  },
  {
    path: 'diff',
    loadComponent: () => import('./pages/diff-page').then((m) => m.DiffPage),
    title: 'Confronto — Grail',
  },
  {
    path: 'audit',
    loadComponent: () => import('./pages/audit-page').then((m) => m.AuditPage),
    title: 'Registro attività — Grail',
  },
  { path: '**', redirectTo: 'pc2' },
];
