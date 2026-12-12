import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, computed, effect, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ApiService } from '../core/api.service';
import { MISMATCH_TYPES, Mismatch, MismatchType, Paged, RunDetail, SYSTEMS } from '../core/models';
import { errorMessage, outcomeClass } from '../shared/format';
import { PagerComponent } from '../shared/pager.component';

const TYPE_LABELS: Record<MismatchType, string> = {
  MissingInErp: 'Missing in ERP',
  MissingInExternal: 'Missing in external system',
  Duplicate: 'Duplicate',
  AmountMismatch: 'Amount mismatch'
};

@Component({
  selector: 'app-reconciliation-detail',
  imports: [DatePipe, DecimalPipe, FormsModule, RouterLink, PagerComponent],
  template: `
    <p><a routerLink="/reconciliation">← All runs</a></p>
    @if (error()) { <div class="error-banner">{{ error() }}</div> }
    @if (detail(); as d) {
      <div class="head">
        <div>
          <h1>Reconciliation run #{{ d.run.id }} — {{ d.run.businessDate }}</h1>
          <p class="subtitle">
            <span class="badge" [class]="cls(d.run.status)">{{ d.run.status }}</span>
            {{ d.run.erpRecordsChecked | number }} ERP records vs {{ d.run.externalRecordsChecked | number }} external records ·
            started {{ d.run.startedAt | date: 'MMM d, y HH:mm:ss' }} by {{ d.run.triggeredBy }}
          </p>
        </div>
        <button type="button" class="primary" [disabled]="downloading()" (click)="download()">Download CSV</button>
      </div>
      @if (d.run.error) { <div class="error-banner">{{ d.run.error }}</div> }

      <div class="tiles">
        @for (t of tiles(); track t.type) {
          <button type="button" class="tile" [class.active]="type === t.type" (click)="filterType(t.type)">
            <span>{{ label(t.type) }}</span><strong>{{ t.count | number }}</strong>
            <small>{{ t.bySystem }}</small>
          </button>
        }
      </div>

      <div class="card">
        <div class="toolbar">
          <label>Type
            <select [(ngModel)]="type" (ngModelChange)="search()">
              <option value="">All</option>
              @for (t of types; track t) { <option [value]="t">{{ label(t) }}</option> }
            </select>
          </label>
          <label>System
            <select [(ngModel)]="system" (ngModelChange)="search()">
              <option value="">All</option>
              @for (s of systems; track s) { <option [value]="s">{{ s }}</option> }
            </select>
          </label>
        </div>
        <table>
          <thead><tr><th>System</th><th>Entity</th><th>Key</th><th>Type</th><th class="num">ERP value</th><th class="num">External value</th><th>Details</th></tr></thead>
          <tbody>
            @for (m of mismatches()?.items ?? []; track m.id) {
              <tr>
                <td>{{ m.system }}</td><td>{{ m.entityType }}</td><td class="mono">{{ m.entityKey }}</td>
                <td><span class="badge" [class]="typeClass(m.type)">{{ label(m.type) }}</span></td>
                <td class="num mono">{{ m.erpValue ?? '—' }}</td><td class="num mono">{{ m.externalValue ?? '—' }}</td>
                <td class="wrap">{{ m.details }}</td>
              </tr>
            } @empty {
              <tr><td colspan="7" class="empty">No mismatches for this filter. The systems agree.</td></tr>
            }
          </tbody>
        </table>
        @if (mismatches(); as r) { <app-pager [page]="r.page" [pageSize]="r.pageSize" [total]="r.total" (pageChange)="go($event)" /> }
      </div>
    }
  `,
  styles: [`
    .head { display: flex; justify-content: space-between; align-items: start; gap: 12px; }
    .tiles { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 12px; margin-bottom: 16px; }
    .tile { text-align: left; background: #fff; border: 1px solid var(--line); border-radius: 8px; padding: 12px 14px; display: flex; flex-direction: column; }
    .tile span { font-size: 12px; color: var(--muted); }
    .tile strong { font-size: 24px; font-weight: 600; margin: 4px 0; }
    .tile small { color: var(--muted); font-size: 11.5px; }
    .tile.active { border-color: var(--navy-2); box-shadow: 0 0 0 2px #cfe0f2; }
  `]
})
export class ReconciliationDetailComponent {
  private readonly api = inject(ApiService);
  readonly id = input.required<string>();

  readonly types = MISMATCH_TYPES;
  readonly systems = SYSTEMS;
  readonly cls = outcomeClass;

  type = '';
  system = '';
  page = 1;
  readonly detail = signal<RunDetail | null>(null);
  readonly mismatches = signal<Paged<Mismatch> | null>(null);
  readonly downloading = signal(false);
  readonly error = signal<string | null>(null);

  readonly tiles = computed(() => MISMATCH_TYPES.map(type => {
    const rows = (this.detail()?.breakdown ?? []).filter(b => b.type === type);
    return {
      type,
      count: rows.reduce((n, r) => n + r.count, 0),
      bySystem: rows.length ? rows.map(r => `${r.system} ${r.count}`).join(' · ') : 'none'
    };
  }));

  constructor() {
    effect(() => {
      const id = Number(this.id());
      this.api.run(id).subscribe({ next: d => this.detail.set(d), error: e => this.error.set(errorMessage(e)) });
      this.page = 1;
      this.loadMismatches(id);
    });
  }

  label(t: MismatchType): string { return TYPE_LABELS[t]; }

  typeClass(t: MismatchType): string { return t === 'AmountMismatch' ? 'warn' : t === 'Duplicate' ? 'info' : 'bad'; }

  filterType(t: MismatchType): void { this.type = this.type === t ? '' : t; this.search(); }

  search(): void { this.page = 1; this.loadMismatches(Number(this.id())); }

  go(page: number): void { this.page = page; this.loadMismatches(Number(this.id())); }

  download(): void {
    this.downloading.set(true);
    this.api.reportCsv(Number(this.id())).subscribe({
      next: res => {
        this.downloading.set(false);
        const name = /filename="?([^";]+)"?/.exec(res.headers.get('Content-Disposition') ?? '')?.[1] ?? `reconciliation-${this.id()}.csv`;
        const url = URL.createObjectURL(res.body!);
        const a = document.createElement('a');
        a.href = url;
        a.download = name;
        a.click();
        URL.revokeObjectURL(url);
      },
      error: e => { this.downloading.set(false); this.error.set(errorMessage(e)); }
    });
  }

  private loadMismatches(id: number): void {
    this.api.mismatches(id, { type: this.type, system: this.system, page: this.page, pageSize: 50 })
      .subscribe({ next: r => this.mismatches.set(r), error: e => this.error.set(errorMessage(e)) });
  }
}
