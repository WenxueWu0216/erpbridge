import { DatePipe } from '@angular/common';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../core/api.service';
import { OUTCOMES, Paged, SYSTEMS, SyncLogEntry } from '../core/models';
import { duration, errorMessage, outcomeClass } from '../shared/format';
import { PagerComponent } from '../shared/pager.component';

@Component({
  selector: 'app-sync-log',
  imports: [DatePipe, FormsModule, PagerComponent],
  template: `
    <h1>Sync log</h1>
    <p class="subtitle">Every attempt to move a record, newest first. Search by order, shipment or invoice number, or by correlation id.</p>
    @if (error()) { <div class="error-banner">{{ error() }}</div> }

    <div class="card">
      <div class="toolbar">
        <label>System
          <select [(ngModel)]="system" (ngModelChange)="search()">
            <option value="">All</option>
            @for (s of systems; track s) { <option [value]="s">{{ s }}</option> }
          </select>
        </label>
        <label>Direction
          <select [(ngModel)]="direction" (ngModelChange)="search()">
            <option value="">All</option><option value="Inbound">Inbound</option><option value="Outbound">Outbound</option>
          </select>
        </label>
        <label>Outcome
          <select [(ngModel)]="outcome" (ngModelChange)="search()">
            <option value="">All</option>
            @for (o of outcomes; track o) { <option [value]="o">{{ o }}</option> }
          </select>
        </label>
        <label>From <input type="datetime-local" [(ngModel)]="from" (change)="search()" /></label>
        <label>To <input type="datetime-local" [(ngModel)]="to" (change)="search()" /></label>
        <label>Key or correlation id <input [(ngModel)]="term" (keyup.enter)="search()" placeholder="e.g. SO-298817…" /></label>
        <button type="button" class="primary" (click)="search()">Search</button>
        <span class="spacer"></span>
        <label class="auto"><span><input type="checkbox" [(ngModel)]="autoRefresh" /> Auto-refresh</span></label>
      </div>

      <table>
        <thead>
          <tr><th>Time</th><th>System</th><th>Dir.</th><th>Operation</th><th>Key</th><th>Outcome</th><th class="num">Attempt</th>
            <th class="num">Took</th><th class="num">Latency</th><th>Message</th><th>Correlation</th></tr>
        </thead>
        <tbody>
          @for (l of result()?.items ?? []; track l.id) {
            <tr>
              <td class="mono">{{ l.timestamp | date: 'MMM d HH:mm:ss.SSS' }}</td>
              <td>{{ l.system }}</td><td>{{ l.direction === 'Inbound' ? 'In' : 'Out' }}</td><td>{{ l.operation }}</td>
              <td class="mono">{{ l.entityKey }}</td>
              <td><span class="badge" [class]="cls(l.outcome)">{{ l.outcome }}</span></td>
              <td class="num">{{ l.attempt }}</td><td class="num">{{ dur(l.durationMs) }}</td><td class="num">{{ dur(l.latencyMs) }}</td>
              <td class="wrap msg">{{ l.message }}</td>
              <td class="mono"><a href="" [title]="l.correlationId" (click)="$event.preventDefault(); filterCorrelation(l.correlationId)">{{ l.correlationId.slice(0, 8) }}</a></td>
            </tr>
          } @empty {
            <tr><td colspan="11" class="empty">No matching entries.</td></tr>
          }
        </tbody>
      </table>
      @if (result(); as r) { <app-pager [page]="r.page" [pageSize]="r.pageSize" [total]="r.total" (pageChange)="go($event)" /> }
    </div>
  `,
  styles: [`td.msg { min-width: 240px; } .auto span { display: flex; align-items: center; gap: 6px; color: var(--ink); font-size: 13px; } .auto input { min-width: 0; }`]
})
export class SyncLogComponent {
  private readonly api = inject(ApiService);

  readonly systems = SYSTEMS;
  readonly outcomes = OUTCOMES;
  readonly dur = duration;
  readonly cls = outcomeClass;

  system = '';
  direction = '';
  outcome = '';
  term = '';
  from = '';
  to = '';
  autoRefresh = true;
  page = 1;

  readonly result = signal<Paged<SyncLogEntry> | null>(null);
  readonly error = signal<string | null>(null);

  constructor() {
    this.load();
    const timer = setInterval(() => { if (this.autoRefresh && this.page === 1) this.load(); }, 5000);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }

  search(): void { this.page = 1; this.load(); }

  go(page: number): void { this.page = page; this.load(); }

  filterCorrelation(id: string): void { this.term = id; this.search(); }

  private load(): void {
    this.api.syncLogs({
      system: this.system, direction: this.direction, outcome: this.outcome, search: this.term.trim(),
      from: this.from ? new Date(this.from).toISOString() : null, to: this.to ? new Date(this.to).toISOString() : null,
      page: this.page, pageSize: 50
    }).subscribe({ next: r => { this.result.set(r); this.error.set(null); }, error: e => this.error.set(errorMessage(e)) });
  }
}
