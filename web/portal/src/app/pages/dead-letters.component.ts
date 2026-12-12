import { DatePipe } from '@angular/common';
import { Component, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService } from '../core/api.service';
import { AuthService } from '../core/auth.service';
import { DEAD_LETTER_STATUSES, DeadLetter, DeadLetterItem, ExternalSystem, Paged, SYSTEMS } from '../core/models';
import { errorMessage, outcomeClass } from '../shared/format';
import { PagerComponent } from '../shared/pager.component';

@Component({
  selector: 'app-dead-letters',
  imports: [DatePipe, FormsModule, PagerComponent],
  template: `
    <h1>Dead-letter queue</h1>
    <p class="subtitle">Records that could not be synced after retries, or were rejected as invalid. Replay sends them through the normal path again with the same idempotency key, so a replay can never create a duplicate.</p>
    @if (error()) { <div class="error-banner">{{ error() }}</div> }
    @if (notice()) { <div class="notice">{{ notice() }}</div> }

    <div class="layout" [class.with-detail]="detail()">
      <div class="card">
        <div class="toolbar">
          <label>Status
            <select [(ngModel)]="status" (ngModelChange)="search()">
              <option value="">All</option>
              @for (s of statuses; track s) { <option [value]="s">{{ s }}</option> }
            </select>
          </label>
          <label>System
            <select [(ngModel)]="system" (ngModelChange)="search()">
              <option value="">All</option>
              @for (s of systems; track s) { <option [value]="s">{{ s }}</option> }
            </select>
          </label>
          <label>Key <input [(ngModel)]="term" (keyup.enter)="search()" placeholder="order / shipment / invoice" /></label>
          <button type="button" (click)="search()">Search</button>
          <span class="spacer"></span>
          @if (auth.canOperate()) {
            <button type="button" [disabled]="!selectedIds().length || busy()" (click)="replaySelected()">Replay selected ({{ selectedIds().length }})</button>
            <button type="button" class="primary" [disabled]="busy()" (click)="replayAll()">Replay all open{{ system ? ' for ' + system : '' }}</button>
          }
        </div>

        <div class="table-scroll">
        <table [class.compact]="!!detail()">
          <thead>
            <tr>
              @if (auth.canOperate()) { <th><input type="checkbox" [checked]="allChecked()" (change)="toggleAll()" aria-label="Select all open" /></th> }
              <th>Id</th><th>System</th><th class="opt">Type</th><th>Key</th><th>Reason</th><th>Status</th><th class="num">Attempts</th><th class="num">Replays</th><th class="opt">Last change</th>
            </tr>
          </thead>
          <tbody>
            @for (d of result()?.items ?? []; track d.id) {
              <tr class="clickable" [class.selected]="detail()?.id === d.id" (click)="open(d)">
                @if (auth.canOperate()) {
                  <td (click)="$event.stopPropagation()">
                    <input type="checkbox" [disabled]="d.status !== 'Open'" [checked]="selected().has(d.id)" (change)="toggle(d.id)" [attr.aria-label]="'Select ' + d.id" />
                  </td>
                }
                <td class="mono">{{ d.id }}</td><td>{{ d.system }} <small class="muted">{{ d.direction }}</small></td><td class="opt">{{ d.messageType }}</td>
                <td class="mono">{{ d.entityKey }}</td><td>{{ d.reason }}</td>
                <td><span class="badge" [class]="cls(d.status)">{{ d.status }}</span></td>
                <td class="num">{{ d.attempts }}</td><td class="num">{{ d.replayCount }}</td>
                <td class="opt">{{ d.updatedAt | date: 'MMM d HH:mm:ss' }}</td>
              </tr>
            } @empty {
              <tr><td colspan="10" class="empty">The queue is empty for this filter.</td></tr>
            }
          </tbody>
        </table>
        </div>
        @if (result(); as r) { <app-pager [page]="r.page" [pageSize]="r.pageSize" [total]="r.total" (pageChange)="go($event)" /> }
      </div>

      @if (detail(); as d) {
        <div class="card detail">
          <div class="detail-head">
            <h2>Dead letter #{{ d.id }}</h2>
            <button type="button" (click)="detail.set(null)" aria-label="Close">✕</button>
          </div>
          <dl>
            <dt>Status</dt><dd><span class="badge" [class]="cls(d.status)">{{ d.status }}</span></dd>
            <dt>Record</dt><dd class="mono">{{ d.system }} · {{ d.messageType }} · {{ d.entityKey }}</dd>
            <dt>Reason</dt><dd>{{ d.reason }} after {{ d.attempts }} attempt(s)</dd>
            <dt>Error</dt><dd class="err">{{ d.error }}</dd>
            <dt>First failed</dt><dd>{{ d.createdAt | date: 'MMM d, y HH:mm:ss' }}</dd>
            <dt>Replays</dt><dd>{{ d.replayCount }}@if (d.lastReplayedBy) { — last by <strong>{{ d.lastReplayedBy }}</strong> at {{ d.lastReplayedAt | date: 'MMM d HH:mm:ss' }} }</dd>
            @if (d.resolvedBy) { <dt>Resolved</dt><dd>by <strong>{{ d.resolvedBy }}</strong>: {{ d.resolutionNote }}</dd> }
            <dt>Correlation</dt><dd class="mono">{{ d.correlationId }}</dd>
          </dl>
          <h2>Payload</h2>
          <pre class="payload">{{ pretty(d.payload) }}</pre>
          @if (auth.canOperate() && d.status === 'Open') {
            <div class="actions">
              <button type="button" class="primary" [disabled]="busy()" (click)="replayOne(d.id)">Replay</button>
            </div>
            <label class="note">Resolve without replay (for example, cancelled upstream). A note is required and is kept in the audit trail.
              <textarea [(ngModel)]="note" placeholder="Why is this being closed?"></textarea>
            </label>
            <button type="button" class="danger" [disabled]="!note.trim() || busy()" (click)="resolve(d.id)">Mark resolved</button>
          }
        </div>
      }
    </div>
  `,
  styles: [`
    .table-scroll { overflow-x: auto; }
    table.compact .opt { display: none; }
    .layout { display: grid; grid-template-columns: minmax(0, 1fr); gap: 16px; }
    .layout.with-detail { grid-template-columns: minmax(0, 1.6fr) minmax(320px, 1fr); }
    .muted { color: var(--muted); }
    .detail-head { display: flex; justify-content: space-between; align-items: center; }
    dl { display: grid; grid-template-columns: 110px 1fr; gap: 6px 10px; margin: 0 0 16px; }
    dt { color: var(--muted); font-size: 12.5px; }
    dd { margin: 0; word-break: break-word; }
    .err { color: var(--bad); }
    .actions { display: flex; gap: 8px; margin-bottom: 16px; }
    .note { display: flex; flex-direction: column; gap: 6px; font-size: 12.5px; color: var(--muted); margin-bottom: 8px; }
  `]
})
export class DeadLettersComponent {
  private readonly api = inject(ApiService);
  readonly auth = inject(AuthService);

  readonly statuses = DEAD_LETTER_STATUSES;
  readonly systems = SYSTEMS;
  readonly cls = outcomeClass;

  status = 'Open';
  system = '';
  term = '';
  note = '';
  page = 1;

  readonly result = signal<Paged<DeadLetterItem> | null>(null);
  readonly detail = signal<DeadLetter | null>(null);
  readonly selected = signal(new Set<number>());
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);

  readonly selectedIds = computed(() => [...this.selected()]);
  readonly openOnPage = computed(() => (this.result()?.items ?? []).filter(d => d.status === 'Open').map(d => d.id));
  readonly allChecked = computed(() => this.openOnPage().length > 0 && this.openOnPage().every(id => this.selected().has(id)));

  constructor() { this.load(); }

  search(): void { this.page = 1; this.selected.set(new Set()); this.load(); }

  go(page: number): void { this.page = page; this.load(); }

  toggle(id: number): void {
    const next = new Set(this.selected());
    if (next.has(id)) next.delete(id); else next.add(id);
    this.selected.set(next);
  }

  toggleAll(): void {
    this.selected.set(this.allChecked() ? new Set() : new Set(this.openOnPage()));
  }

  open(d: DeadLetterItem): void {
    this.note = '';
    this.api.deadLetter(d.id).subscribe({ next: full => this.detail.set(full), error: e => this.error.set(errorMessage(e)) });
  }

  pretty(payload: string): string {
    try { return JSON.stringify(JSON.parse(payload), null, 2); } catch { return payload; }
  }

  replayOne(id: number): void { this.run(this.api.replay([id]), `Dead letter #${id} queued for replay.`); }

  replaySelected(): void {
    const ids = this.selectedIds();
    this.run(this.api.replay(ids), `${ids.length} dead letter(s) queued for replay.`);
  }

  replayAll(): void {
    const scope = this.system ? `all open ${this.system} dead letters` : 'ALL open dead letters';
    if (!confirm(`Replay ${scope}? Each replay is recorded in the audit trail under your name.`)) return;
    this.run(this.api.replayAllOpen((this.system || null) as ExternalSystem | null), 'Open dead letters queued for replay.');
  }

  resolve(id: number): void {
    this.busy.set(true);
    this.api.resolve(id, this.note.trim()).subscribe({
      next: () => { this.busy.set(false); this.notice.set(`Dead letter #${id} marked resolved.`); this.detail.set(null); this.load(); },
      error: e => { this.busy.set(false); this.error.set(errorMessage(e)); }
    });
  }

  private run(call: ReturnType<ApiService['replay']>, message: string): void {
    this.busy.set(true);
    this.error.set(null);
    call.subscribe({
      next: r => {
        this.busy.set(false);
        this.notice.set(`${message} (${r.queued} queued${r.skipped.length ? `, ${r.skipped.length} skipped because they were no longer open` : ''}). Watch the status change to Recovered.`);
        this.selected.set(new Set());
        this.detail.set(null);
        this.load();
      },
      error: e => { this.busy.set(false); this.error.set(errorMessage(e)); }
    });
  }

  private load(): void {
    this.api.deadLetters({ status: this.status, system: this.system, search: this.term.trim(), page: this.page, pageSize: 25 })
      .subscribe({ next: r => this.result.set(r), error: e => this.error.set(errorMessage(e)) });
  }
}
