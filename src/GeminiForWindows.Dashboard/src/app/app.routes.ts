import { Routes } from '@angular/router';
import { AuditPage } from './pages/audit-page';
import { DiffPage } from './pages/diff-page';
import { ReportsPage } from './pages/reports-page';
import { StatusPage } from './pages/status-page';

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'status' },
  { path: 'status', component: StatusPage, title: 'Stato PC — GeminiForWindows' },
  { path: 'reports', component: ReportsPage, title: 'Report Cifrati — GeminiForWindows' },
  { path: 'diff', component: DiffPage, title: 'Diff Snapshot — GeminiForWindows' },
  { path: 'audit', component: AuditPage, title: 'Audit Log — GeminiForWindows' },
  { path: '**', redirectTo: 'status' },
];
