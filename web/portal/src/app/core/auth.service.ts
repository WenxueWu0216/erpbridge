import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { Observable, map } from 'rxjs';
import { LoginResponse, Role, UserInfo } from './models';

const STORAGE_KEY = 'erpbridge.session';

interface Session { token: string; expiresAt: string; user: UserInfo; }

/** Holds the signed-in user. The token lives in sessionStorage, so closing the tab signs out. */
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly session = signal<Session | null>(AuthService.restore());

  readonly user = computed(() => this.session()?.user ?? null);
  readonly role = computed<Role | null>(() => this.user()?.role ?? null);
  readonly canOperate = computed(() => this.role() === 'Admin' || this.role() === 'Operator');
  readonly isAdmin = computed(() => this.role() === 'Admin');

  token(): string | null {
    const s = this.session();
    if (!s) return null;
    if (new Date(s.expiresAt).getTime() <= Date.now()) {
      this.clear();
      return null;
    }
    return s.token;
  }

  login(username: string, password: string): Observable<void> {
    return this.http.post<LoginResponse>('/api/auth/login', { username, password }).pipe(
      map(res => {
        const s: Session = { token: res.token, expiresAt: res.expiresAt, user: res.user };
        sessionStorage.setItem(STORAGE_KEY, JSON.stringify(s));
        this.session.set(s);
      })
    );
  }

  logout(): void {
    this.clear();
    this.router.navigate(['/login']);
  }

  private clear(): void {
    sessionStorage.removeItem(STORAGE_KEY);
    this.session.set(null);
  }

  private static restore(): Session | null {
    try {
      const raw = sessionStorage.getItem(STORAGE_KEY);
      if (!raw) return null;
      const s = JSON.parse(raw) as Session;
      return new Date(s.expiresAt).getTime() > Date.now() ? s : null;
    } catch {
      return null;
    }
  }
}
