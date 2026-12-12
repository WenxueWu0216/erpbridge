import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { AuthService } from '../core/auth.service';
import { errorMessage } from '../shared/format';

@Component({
  selector: 'app-login',
  imports: [FormsModule],
  template: `
    <div class="wrap">
      <form class="panel" (ngSubmit)="submit()">
        <div class="brand"><span class="logo">EB</span><div><strong>ERPBridge</strong><small>Integration operations portal</small></div></div>
        @if (error()) { <div class="error-banner">{{ error() }}</div> }
        <label>Username <input name="username" autocomplete="username" [(ngModel)]="username" required /></label>
        <label>Password <input name="password" type="password" autocomplete="current-password" [(ngModel)]="password" required /></label>
        <button class="primary" type="submit" [disabled]="busy() || !username || !password">{{ busy() ? 'Signing in…' : 'Sign in' }}</button>
        <p class="hint">Demo accounts: <span class="mono">admin</span>, <span class="mono">operator</span>, <span class="mono">viewer</span> (passwords in the README).</p>
      </form>
    </div>
  `,
  styles: [`
    .wrap { min-height: 100vh; display: grid; place-items: center; background: linear-gradient(160deg, #14324f, #2a5b88); }
    .panel { width: 340px; background: #fff; border-radius: 10px; padding: 28px; display: flex; flex-direction: column; gap: 14px; box-shadow: 0 10px 30px rgba(0,0,0,.25); }
    .brand { display: flex; gap: 10px; align-items: center; margin-bottom: 6px; }
    .brand small { display: block; color: var(--muted); font-size: 12px; }
    .logo { width: 38px; height: 38px; border-radius: 8px; background: var(--navy-2); color: #fff; display: grid; place-items: center; font-weight: 700; }
    label { display: flex; flex-direction: column; gap: 4px; font-size: 13px; color: var(--muted); }
    button { padding: 9px; }
    .hint { color: var(--muted); font-size: 12px; margin: 0; }
  `]
})
export class LoginComponent {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);

  username = '';
  password = '';
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);

  submit(): void {
    this.busy.set(true);
    this.error.set(null);
    this.auth.login(this.username, this.password).subscribe({
      next: () => this.router.navigate(['/dashboard']),
      error: err => {
        this.busy.set(false);
        this.error.set(err?.status === 401 ? 'Invalid username or password.' : errorMessage(err));
      }
    });
  }
}
