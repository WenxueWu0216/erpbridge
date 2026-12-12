import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ApiService } from '../core/api.service';
import { AuthService } from '../core/auth.service';
import { Paged, RunSummary } from '../core/models';
import { errorMessage, outcomeClass } from '../shared/format';
import { PagerComponent } from '../shared/pager.component';

@Component({
  selector: 'app-reconciliation-list',
  imports: [DatePipe, DecimalPipe, FormsModule, RouterLink, PagerComponent],
  template: `
    <h1>Reconciliation</h1>
    <p class="subtitle">Daily comparison of ERP orders, shipments and invoices against the store, carrier and accounting systems. Runs automatically at 02:00 UTC for the previous day.</p>
    @if (error()) { <div class="error-banner">{{ error() }}</div> }

    @if (auth.canOperate()) {
      <div class="card">
        <div class="toolbar">
          <label>Business date (UTC) <input type="date" [(ngModel)]="date" /></label>
          <button type="button" class="primary" [disabled]="busy()" (click)="start()">{{ busy() ? 'Running…' : 'Run reconciliation now' }}</button>
        </div>
      </div>
    }

    <div class="card">
      <table>
        <thead>
          <tr><th>Run</th><th>Business date</th><th>Status</th><th class="num">ERP records</th><th class="num">External records</th>
            <th class="num">Mismatches</th><th>Started</th><th>Duration</th><th>Triggered by</th></tr>
        </thead>
        <tbody>
          @for (r of result()?.items ?? []; track r.id) {
            <tr class="clickable" [routerLink]="['/reconciliation', r.id]">
              <td><a [routerLink]="['/reconciliation', r.id]">#{{ r.id }}</a></td>
              <td>{{ r.businessDate }}</td>
              <td><span class="badge" [class]="cls(r.status)">{{ r.status }}</span></td>
              <td class="num">{{ r.erpRecordsChecked | number }}</td><td class="num">{{ r.externalRecordsChecked | number }}</td>
              <td class="num"><strong>{{ r.mismatchCount | number }}</strong></td>
              <td>{{ r.startedAt | date: 'MMM d, HH:mm:ss' }}</td>
              <td>{{ seconds(r) }}</td>
              <td>{{ r.triggeredBy }}</td>
            </tr>
          } @empty {
            <tr><td colspan="9" class="empty">No reconciliation runs yet.</td></tr>
          }
        </tbody>
      </table>
      @if (result(); as r) { <app-pager [page]="r.page" [pageSize]="r.pageSize" [total]="r.total" (pageChange)="go($event)" /> }
    </div>
  `
})
export class ReconciliationListComponent {
  private readonly api = inject(ApiService);
  private readonly router = inject(Router);
  readonly auth = inject(AuthService);
  readonly cls = outcomeClass;

  date = new Date().toISOString().slice(0, 10);
  page = 1;
  readonly result = signal<Paged<RunSummary> | null>(null);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);

  constructor() { this.load(); }

  go(page: number): void { this.page = page; this.load(); }

  seconds(r: RunSummary): string {
    if (!r.completedAt) return '—';
    return `${((new Date(r.completedAt).getTime() - new Date(r.startedAt).getTime()) / 1000).toFixed(1)} s`;
  }

  start(): void {
    this.busy.set(true);
    this.error.set(null);
    this.api.startRun(this.date || null).subscribe({
      next: run => { this.busy.set(false); this.router.navigate(['/reconciliation', run.id]); },
      error: e => { this.busy.set(false); this.error.set(errorMessage(e)); }
    });
  }

  private load(): void {
    this.api.runs(this.page).subscribe({ next: r => this.result.set(r), error: e => this.error.set(errorMessage(e)) });
  }
}
