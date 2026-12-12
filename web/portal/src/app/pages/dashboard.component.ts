import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiService } from '../core/api.service';
import { AuthService } from '../core/auth.service';
import { ChannelState, DashboardSummary } from '../core/models';
import { duration, errorMessage, outcomeClass, percent } from '../shared/format';

interface Bar { x: number; width: number; success: number; retries: number; failures: number; label: string; tip: string; }

@Component({
  selector: 'app-dashboard',
  imports: [DatePipe, DecimalPipe, RouterLink],
  template: `
    <div class="head">
      <div>
        <h1>Dashboard</h1>
        <p class="subtitle">Sync health across the store, carrier and accounting integrations.</p>
      </div>
      <div class="window">
        @for (h of windows; track h.hours) {
          <button type="button" [class.primary]="hours() === h.hours" (click)="setWindow(h.hours)">{{ h.label }}</button>
        }
      </div>
    </div>

    @if (error()) { <div class="error-banner">{{ error() }}</div> }

    @if (data(); as d) {
      <div class="kpis">
        <div class="kpi"><span>Orders imported</span><strong>{{ d.ordersImported | number }}</strong><small>{{ d.ordersOnHold | number }} on hold</small></div>
        <div class="kpi"><span>Orders fully synced</span><strong>{{ d.ordersCompleted | number }}</strong><small>shipment + invoice confirmed</small></div>
        <div class="kpi"><span>Delivery success</span><strong>{{ pct(overallDelivery()) }}</strong><small>delivered vs dead-lettered</small></div>
        <div class="kpi"><span>End-to-end latency</span><strong>{{ dur(d.endToEndP50Ms) }}</strong><small>p50 · p95 {{ dur(d.endToEndP95Ms) }}</small></div>
        <div class="kpi" [class.alert]="d.outboxPending > 500"><span>Outbox pending</span><strong>{{ d.outboxPending | number }}</strong><small>waiting or backing off</small></div>
        <a class="kpi link" [class.alert]="d.deadLettersOpen > 0" routerLink="/dead-letters"><span>Dead letters open</span><strong>{{ d.deadLettersOpen | number }}</strong><small>{{ d.deadLettersReplaying }} replaying</small></a>
      </div>

      <div class="card">
        <h2>By system</h2>
        <table>
          <thead>
            <tr>
              <th>System</th><th>Direction</th><th class="num">Success</th><th class="num">Recovered</th><th class="num">Duplicates blocked</th>
              <th class="num">Retries</th><th class="num">Failed</th><th class="num">Dead-lettered</th>
              <th class="num">Attempt success</th><th class="num">Delivery success</th><th class="num">p50</th><th class="num">p95</th>
            </tr>
          </thead>
          <tbody>
            @for (s of d.systems; track s.system + s.direction) {
              <tr>
                <td><strong>{{ s.system }}</strong></td><td>{{ s.direction }}</td>
                <td class="num">{{ s.success | number }}</td><td class="num">{{ s.recovered | number }}</td><td class="num">{{ s.duplicates | number }}</td>
                <td class="num">{{ s.retries | number }}</td><td class="num">{{ s.failed | number }}</td><td class="num">{{ s.deadLettered | number }}</td>
                <td class="num">{{ pct(s.attemptSuccessRate) }}</td>
                <td class="num"><span class="badge" [class]="rateClass(s.deliverySuccessRate)">{{ pct(s.deliverySuccessRate) }}</span></td>
                <td class="num">{{ dur(s.p50LatencyMs) }}</td><td class="num">{{ dur(s.p95LatencyMs) }}</td>
              </tr>
            } @empty {
              <tr><td colspan="12" class="empty">No sync activity in this window.</td></tr>
            }
          </tbody>
        </table>
      </div>

      <div class="grid">
        <div class="card">
          <h2>Throughput <small>(successes, retries, failures per {{ bucketLabel() }})</small></h2>
          @if (bars().length) {
            <svg viewBox="0 0 640 180" class="chart" role="img" aria-label="Sync throughput chart">
              <line x1="40" y1="150" x2="636" y2="150" stroke="#c5cfda" />
              <text x="36" y="18" text-anchor="end" class="axis">{{ maxValue() | number }}</text>
              <text x="36" y="150" text-anchor="end" class="axis">0</text>
              @for (b of bars(); track b.x) {
                <g>
                  <title>{{ b.tip }}</title>
                  <rect [attr.x]="b.x" [attr.width]="b.width" [attr.y]="150 - b.success" [attr.height]="b.success" fill="#4f8fc6" />
                  <rect [attr.x]="b.x" [attr.width]="b.width" [attr.y]="150 - b.success - b.retries" [attr.height]="b.retries" fill="#e0a43a" />
                  <rect [attr.x]="b.x" [attr.width]="b.width" [attr.y]="150 - b.success - b.retries - b.failures" [attr.height]="b.failures" fill="#c94a40" />
                </g>
              }
              @for (b of bars(); track b.x; let i = $index) {
                @if (i % labelEvery() === 0) {
                  <text [attr.x]="b.x + b.width / 2" y="166" text-anchor="middle" class="axis">{{ b.label }}</text>
                }
              }
            </svg>
            <div class="legend"><span class="sw s1"></span>Success <span class="sw s2"></span>Retry <span class="sw s3"></span>Failed / dead-lettered</div>
          } @else {
            <div class="empty">No data yet.</div>
          }
        </div>

        <div class="side">
          <div class="card">
            <h2>Sync channels</h2>
            @for (c of d.channels; track c.channel) {
              <div class="channel">
                <div>
                  <strong>{{ c.channel }}</strong>
                  <span class="badge" [class]="c.isPaused ? 'warn' : 'ok'">{{ c.isPaused ? 'Paused' : 'Running' }}</span>
                  <small>changed {{ c.updatedAt | date: 'MMM d, HH:mm' }} by {{ c.updatedBy }}</small>
                </div>
                @if (auth.isAdmin()) {
                  <button type="button" (click)="toggle(c)">{{ c.isPaused ? 'Resume' : 'Pause' }}</button>
                }
              </div>
            }
          </div>
          <div class="card">
            <h2>Last reconciliation</h2>
            @if (d.lastReconciliation; as r) {
              <p><a [routerLink]="['/reconciliation', r.id]">Run #{{ r.id }}</a> for {{ r.businessDate }}
                <span class="badge" [class]="cls(r.status)">{{ r.status }}</span></p>
              <p><strong>{{ r.mismatchCount | number }}</strong> mismatches across {{ r.erpRecordsChecked | number }} ERP and {{ r.externalRecordsChecked | number }} external records.</p>
              <small class="muted">Started {{ r.startedAt | date: 'MMM d, HH:mm:ss' }} by {{ r.triggeredBy }}</small>
            } @else {
              <p class="muted">No runs yet.</p>
            }
          </div>
        </div>
      </div>
      <p class="muted updated">Updated {{ d.generatedAt | date: 'HH:mm:ss' }} · refreshes every 10 s</p>
    }
  `,
  styles: [`
    .head { display: flex; justify-content: space-between; align-items: start; }
    .window { display: flex; gap: 6px; }
    .kpis { display: grid; grid-template-columns: repeat(6, minmax(0, 1fr)); gap: 12px; margin-bottom: 16px; }
    .kpi { background: #fff; border: 1px solid var(--line); border-radius: 8px; padding: 12px 14px; display: flex; flex-direction: column; text-decoration: none; color: inherit; }
    .kpi span { font-size: 12px; color: var(--muted); }
    .kpi strong { font-size: 24px; font-weight: 600; margin: 4px 0 2px; font-variant-numeric: tabular-nums; }
    .kpi small { font-size: 11.5px; color: var(--muted); }
    .kpi.alert { border-color: #f1c3be; background: #fffafa; }
    .kpi.alert strong { color: var(--bad); }
    .grid { display: grid; grid-template-columns: minmax(0, 2fr) minmax(0, 1fr); gap: 16px; }
    h2 small { font-weight: 400; color: var(--muted); font-size: 12px; }
    .chart { width: 100%; height: auto; }
    .axis { font-size: 10px; fill: #7b8896; }
    .legend { display: flex; gap: 6px; align-items: center; font-size: 12px; color: var(--muted); }
    .sw { width: 10px; height: 10px; display: inline-block; border-radius: 2px; margin-left: 10px; }
    .s1 { background: #4f8fc6; } .s2 { background: #e0a43a; } .s3 { background: #c94a40; }
    .channel { display: flex; justify-content: space-between; align-items: center; padding: 8px 0; border-bottom: 1px solid #eef1f4; }
    .channel small { display: block; color: var(--muted); font-size: 11.5px; margin-top: 2px; }
    .channel .badge { margin-left: 6px; }
    .muted { color: var(--muted); }
    .updated { font-size: 12px; text-align: right; }
    @media (max-width: 1300px) { .kpis { grid-template-columns: repeat(3, minmax(0, 1fr)); } .grid { grid-template-columns: 1fr; } }
  `]
})
export class DashboardComponent {
  private readonly api = inject(ApiService);
  readonly auth = inject(AuthService);

  readonly windows = [{ hours: 1, label: '1 h' }, { hours: 24, label: '24 h' }, { hours: 168, label: '7 d' }];
  readonly hours = signal(24);
  readonly data = signal<DashboardSummary | null>(null);
  readonly error = signal<string | null>(null);

  readonly dur = duration;
  readonly pct = percent;
  readonly cls = outcomeClass;

  readonly overallDelivery = computed(() => {
    const systems = this.data()?.systems ?? [];
    const ok = systems.reduce((n, s) => n + s.success + s.recovered, 0);
    const dead = systems.reduce((n, s) => n + s.deadLettered, 0);
    return ok + dead === 0 ? null : ok / (ok + dead);
  });

  readonly bucketLabel = computed(() => (this.hours() <= 2 ? '5 min' : this.hours() <= 24 ? 'hour' : 'day'));

  readonly maxValue = computed(() => Math.max(1, ...(this.data()?.throughput ?? []).map(b => b.success + b.retries + b.failures)));

  readonly bars = computed<Bar[]>(() => {
    const buckets = this.data()?.throughput ?? [];
    if (!buckets.length) return [];
    const scale = 140 / this.maxValue();
    const slot = 596 / buckets.length;
    const width = Math.max(2, slot * 0.7);
    return buckets.map((b, i) => {
      const date = new Date(b.start);
      const label = this.hours() > 24 ? `${date.getMonth() + 1}/${date.getDate()}` : `${String(date.getHours()).padStart(2, '0')}:${String(date.getMinutes()).padStart(2, '0')}`;
      return {
        x: 40 + i * slot + (slot - width) / 2, width,
        success: b.success * scale, retries: b.retries * scale, failures: b.failures * scale, label,
        tip: `${label}: ${b.success} ok, ${b.retries} retries, ${b.failures} failed`
      };
    });
  });

  readonly labelEvery = computed(() => Math.max(1, Math.ceil(this.bars().length / 8)));

  constructor() {
    this.load();
    const timer = setInterval(() => this.load(), 10_000);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }

  setWindow(hours: number): void {
    this.hours.set(hours);
    this.load();
  }

  rateClass(rate: number | null): string {
    if (rate === null) return 'neutral';
    return rate >= 0.995 ? 'ok' : rate >= 0.97 ? 'warn' : 'bad';
  }

  toggle(c: ChannelState): void {
    const reason = c.isPaused ? null : prompt(`Why are you pausing ${c.channel}? (recorded in the audit trail)`);
    if (!c.isPaused && !reason) return;
    this.api.setChannel(c.channel, !c.isPaused, reason).subscribe({ next: () => this.load(), error: e => this.error.set(errorMessage(e)) });
  }

  private load(): void {
    this.api.dashboard(this.hours()).subscribe({
      next: d => { this.data.set(d); this.error.set(null); },
      error: e => this.error.set(errorMessage(e))
    });
  }
}
