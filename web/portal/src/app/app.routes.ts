import { Routes } from '@angular/router';
import { adminGuard, authGuard } from './core/guards';

export const routes: Routes = [
  { path: 'login', loadComponent: () => import('./pages/login.component').then(m => m.LoginComponent) },
  {
    path: '',
    canActivate: [authGuard],
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'dashboard' },
      { path: 'dashboard', title: 'Dashboard', loadComponent: () => import('./pages/dashboard.component').then(m => m.DashboardComponent) },
      { path: 'sync-log', title: 'Sync log', loadComponent: () => import('./pages/sync-log.component').then(m => m.SyncLogComponent) },
      { path: 'dead-letters', title: 'Dead letters', loadComponent: () => import('./pages/dead-letters.component').then(m => m.DeadLettersComponent) },
      { path: 'reconciliation', title: 'Reconciliation', loadComponent: () => import('./pages/reconciliation-list.component').then(m => m.ReconciliationListComponent) },
      { path: 'reconciliation/:id', title: 'Reconciliation run', loadComponent: () => import('./pages/reconciliation-detail.component').then(m => m.ReconciliationDetailComponent) },
      { path: 'audit', title: 'Audit trail', canActivate: [adminGuard], loadComponent: () => import('./pages/audit.component').then(m => m.AuditComponent) }
    ]
  },
  { path: '**', redirectTo: '' }
];
