import { HttpClient, HttpParams, HttpResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import {
  AuditEntry, ChannelState, DashboardSummary, DeadLetter, DeadLetterItem, ExternalSystem, Mismatch, Paged, ReplayResult, RunDetail,
  RunSummary, SyncLogEntry
} from './models';

type Query = Record<string, string | number | boolean | null | undefined>;

function params(query: Query): HttpParams {
  let p = new HttpParams();
  for (const [key, value] of Object.entries(query)) {
    if (value !== null && value !== undefined && value !== '') p = p.set(key, String(value));
  }
  return p;
}

@Injectable({ providedIn: 'root' })
export class ApiService {
  private readonly http = inject(HttpClient);

  dashboard(hours: number): Observable<DashboardSummary> {
    return this.http.get<DashboardSummary>('/api/dashboard/summary', { params: params({ hours }) });
  }

  syncLogs(query: Query): Observable<Paged<SyncLogEntry>> {
    return this.http.get<Paged<SyncLogEntry>>('/api/sync-logs', { params: params(query) });
  }

  deadLetters(query: Query): Observable<Paged<DeadLetterItem>> {
    return this.http.get<Paged<DeadLetterItem>>('/api/dead-letters', { params: params(query) });
  }

  deadLetter(id: number): Observable<DeadLetter> {
    return this.http.get<DeadLetter>(`/api/dead-letters/${id}`);
  }

  replay(ids: number[]): Observable<ReplayResult> {
    return this.http.post<ReplayResult>('/api/dead-letters/replay', { ids });
  }

  replayAllOpen(system: ExternalSystem | null): Observable<ReplayResult> {
    return this.http.post<ReplayResult>('/api/dead-letters/replay', { allOpen: true, system });
  }

  resolve(id: number, note: string): Observable<void> {
    return this.http.post<void>(`/api/dead-letters/${id}/resolve`, { note });
  }

  runs(page: number): Observable<Paged<RunSummary>> {
    return this.http.get<Paged<RunSummary>>('/api/reconciliation/runs', { params: params({ page }) });
  }

  run(id: number): Observable<RunDetail> {
    return this.http.get<RunDetail>(`/api/reconciliation/runs/${id}`);
  }

  mismatches(id: number, query: Query): Observable<Paged<Mismatch>> {
    return this.http.get<Paged<Mismatch>>(`/api/reconciliation/runs/${id}/mismatches`, { params: params(query) });
  }

  startRun(businessDate: string | null): Observable<RunSummary> {
    return this.http.post<RunSummary>('/api/reconciliation/runs', { businessDate });
  }

  reportCsv(id: number): Observable<HttpResponse<Blob>> {
    return this.http.get(`/api/reconciliation/runs/${id}/report.csv`, { responseType: 'blob', observe: 'response' });
  }

  audit(query: Query): Observable<Paged<AuditEntry>> {
    return this.http.get<Paged<AuditEntry>>('/api/audit', { params: params(query) });
  }

  setChannel(channel: string, paused: boolean, reason: string | null): Observable<ChannelState> {
    return this.http.put<ChannelState>(`/api/channels/${channel}`, { paused, reason });
  }
}
