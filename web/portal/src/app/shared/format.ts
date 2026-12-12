/** Formats milliseconds as "850 ms", "4.2 s" or "3.1 min". */
export function duration(ms: number | null | undefined): string {
  if (ms === null || ms === undefined) return '—';
  if (ms < 1000) return `${Math.round(ms)} ms`;
  if (ms < 60_000) return `${(ms / 1000).toFixed(1)} s`;
  return `${(ms / 60_000).toFixed(1)} min`;
}

export function percent(value: number | null | undefined): string {
  return value === null || value === undefined ? '—' : `${(value * 100).toFixed(1)}%`;
}

export function outcomeClass(outcome: string): string {
  switch (outcome) {
    case 'Success': case 'Recovered': case 'Completed': return 'ok';
    case 'Retry': case 'Duplicate': case 'Replaying': case 'Running': return 'warn';
    case 'Failed': case 'DeadLettered': case 'Open': return 'bad';
    case 'Resolved': return 'neutral';
    default: return 'info';
  }
}

export function errorMessage(err: unknown): string {
  const e = err as { error?: { error?: string; title?: string }; message?: string; status?: number };
  if (e?.status === 403) return 'Your role does not allow this action.';
  return e?.error?.error ?? e?.error?.title ?? e?.message ?? 'Something went wrong.';
}
