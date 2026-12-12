import { Component, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AuthService } from './core/auth.service';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  template: `
    @if (auth.user(); as user) {
      <div class="shell">
        <nav class="sidebar">
          <div class="brand">
            <span class="logo">EB</span>
            <div><strong>ERPBridge</strong><small>Integration operations</small></div>
          </div>
          <a routerLink="/dashboard" routerLinkActive="active">Dashboard</a>
          <a routerLink="/sync-log" routerLinkActive="active">Sync log</a>
          <a routerLink="/dead-letters" routerLinkActive="active">Dead letters</a>
          <a routerLink="/reconciliation" routerLinkActive="active">Reconciliation</a>
          @if (auth.isAdmin()) {
            <a routerLink="/audit" routerLinkActive="active">Audit trail</a>
          }
          <div class="who">
            <div class="name">{{ user.displayName }}</div>
            <div class="role">{{ user.username }} &middot; {{ user.role }}</div>
            <button type="button" (click)="auth.logout()">Sign out</button>
          </div>
        </nav>
        <main class="content"><router-outlet /></main>
      </div>
    } @else {
      <router-outlet />
    }
  `,
  styles: [`
    .shell { display: flex; min-height: 100vh; }
    .sidebar { width: 220px; background: var(--navy); color: #cfdbe7; display: flex; flex-direction: column; padding: 16px 12px; position: sticky; top: 0; height: 100vh; }
    .brand { display: flex; gap: 10px; align-items: center; margin: 0 4px 24px; color: #fff; }
    .brand small { display: block; color: #9fb4c9; font-size: 11px; }
    .logo { width: 34px; height: 34px; border-radius: 8px; background: #2f6ea6; display: grid; place-items: center; font-weight: 700; font-size: 13px; }
    .sidebar a { color: #cfdbe7; text-decoration: none; padding: 8px 10px; border-radius: 6px; margin-bottom: 2px; }
    .sidebar a:hover { background: #1c4266; color: #fff; }
    .sidebar a.active { background: #2a5b88; color: #fff; font-weight: 600; }
    .who { margin-top: auto; border-top: 1px solid #2a4a69; padding-top: 12px; font-size: 12px; }
    .who .name { color: #fff; font-weight: 600; font-size: 13px; }
    .who .role { color: #9fb4c9; margin-bottom: 8px; }
    .who button { width: 100%; background: transparent; color: #cfdbe7; border-color: #3c5f80; }
    .who button:hover { background: #1c4266; }
    .content { flex: 1; padding: 24px 28px; min-width: 0; }
  `]
})
export class AppComponent {
  readonly auth = inject(AuthService);
}
