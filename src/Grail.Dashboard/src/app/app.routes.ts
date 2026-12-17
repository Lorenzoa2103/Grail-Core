import { Routes } from '@angular/router';
import { AuditPage } from './pages/audit-page';
import { DiffPage } from './pages/diff-page';
import { Pc2Page } from './pages/pc2-page';
import { ReportsPage } from './pages/reports-page';
import { StatusPage } from './pages/status-page';

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'pc2' },
  { path: 'pc2', component: Pc2Page, title: 'PC2 Remoto — Grail' },
  { path: 'status', component: StatusPage, title: 'Stato PC — Grail' },
  { path: 'reports', component: ReportsPage, title: 'Report Cifrati — Grail' },
  { path: 'diff', component: DiffPage, title: 'Diff Snapshot — Grail' },
  { path: 'audit', component: AuditPage, title: 'Audit Log — Grail' },
  { path: '**', redirectTo: 'pc2' },
];
