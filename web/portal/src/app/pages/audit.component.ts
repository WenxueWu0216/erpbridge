import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../core/api.service';
import { AuditEntry, Paged } from '../core/models';
import { errorMessage } from '../shared/format';
import { PagerComponent } from '../shared/pager.component';

@Component({
  selector: 'app-audit',
  imports: [DatePipe, FormsModule, PagerComponent],
  styles: [`td.details { max-width: 340px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }`],
  template: `
    <h1>Audit trail</h1>
    <p class="subtitle">Who did what, and when. Entries are append-only: the application has no way to edit or delete them.</p>
    @if (error()) { <div class="error-banner">{{ error() }}</div> }
    <div class="card">
      <div class="toolbar">
        <label>User <input [(ngModel)]="username" (keyup.enter)="search()" placeholder="e.g. operator" /></label>
        <label>Action
          <select [(ngModel)]="action" (ngModelChange)="search()">
            <option value="">All</option>
            @for (a of actions; track a) { <option [value]="a">{{ a }}</option> }
          </select>
        </label>
        <button type="button" (click)="search()">Search</button>
      </div>
      <table>
        <thead><tr><th>Time</th><th>User</th><th>Action</th><th>Entity</th><th>Details</th><th>IP</th></tr></thead>
        <tbody>
          @for (a of result()?.items ?? []; track a.id) {
            <tr>
              <td class="mono">{{ a.timestamp | date: 'MMM d, y HH:mm:ss' }}</td>
              <td><strong>{{ a.username }}</strong></td>
              <td><span class="badge" [class]="a.action.includes('Failed') ? 'bad' : a.action.startsWith('Login') ? 'neutral' : 'info'">{{ a.action }}</span></td>
              <td class="mono">{{ a.entityType }}{{ a.entityId ? ' #' + a.entityId : '' }}</td>
              <td class="details mono" [title]="a.details ?? ''">{{ a.details }}</td>
              <td class="mono">{{ a.ipAddress }}</td>
            </tr>
          } @empty {
            <tr><td colspan="6" class="empty">No audit entries.</td></tr>
          }
        </tbody>
      </table>
      @if (result(); as r) { <app-pager [page]="r.page" [pageSize]="r.pageSize" [total]="r.total" (pageChange)="go($event)" /> }
    </div>
  `
})
export class AuditComponent {
  private readonly api = inject(ApiService);

  readonly actions = ['Login', 'DeadLetter.Replay', 'DeadLetter.Resolve', 'Reconciliation.Run', 'Reconciliation.Export', 'SyncChannel', 'User.RoleChange'];
  username = '';
  action = '';
  page = 1;
  readonly result = signal<Paged<AuditEntry> | null>(null);
  readonly error = signal<string | null>(null);

  constructor() { this.load(); }

  search(): void { this.page = 1; this.load(); }

  go(page: number): void { this.page = page; this.load(); }

  private load(): void {
    this.api.audit({ username: this.username.trim(), action: this.action, page: this.page, pageSize: 50 })
      .subscribe({ next: r => this.result.set(r), error: e => this.error.set(errorMessage(e)) });
  }
}
