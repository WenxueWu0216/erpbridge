export type Role = 'Admin' | 'Operator' | 'Viewer';
export type ExternalSystem = 'Store' | 'Shipping' | 'Accounting';
export type Direction = 'Inbound' | 'Outbound';
export type Outcome = 'Success' | 'Duplicate' | 'Retry' | 'Failed' | 'DeadLettered' | 'Recovered' | 'Skipped';
export type DeadLetterStatus = 'Open' | 'Replaying' | 'Recovered' | 'Resolved';
export type MismatchType = 'MissingInErp' | 'MissingInExternal' | 'Duplicate' | 'AmountMismatch';
export type RunStatus = 'Running' | 'Completed' | 'Failed';

export const SYSTEMS: ExternalSystem[] = ['Store', 'Shipping', 'Accounting'];
export const OUTCOMES: Outcome[] = ['Success', 'Recovered', 'Duplicate', 'Retry', 'Failed', 'DeadLettered'];
export const DEAD_LETTER_STATUSES: DeadLetterStatus[] = ['Open', 'Replaying', 'Recovered', 'Resolved'];
export const MISMATCH_TYPES: MismatchType[] = ['MissingInErp', 'MissingInExternal', 'Duplicate', 'AmountMismatch'];

export interface UserInfo { username: string; displayName: string; role: Role; }
export interface LoginResponse { token: string; expiresAt: string; user: UserInfo; }
export interface Paged<T> { items: T[]; total: number; page: number; pageSize: number; }

export interface SyncLogEntry {
  id: number; timestamp: string; direction: Direction; system: ExternalSystem; operation: string; entityKey: string;
  outcome: Outcome; attempt: number; durationMs: number; latencyMs: number | null; message: string | null; correlationId: string;
}

export interface SystemStats {
  system: ExternalSystem; direction: Direction; success: number; recovered: number; duplicates: number; retries: number;
  failed: number; deadLettered: number; attemptSuccessRate: number | null; deliverySuccessRate: number | null;
  p50LatencyMs: number | null; p95LatencyMs: number | null;
}

export interface ThroughputBucket { start: string; success: number; retries: number; failures: number; }
export interface ChannelState { channel: string; isPaused: boolean; updatedAt: string; updatedBy: string | null; }

export interface RunSummary {
  id: number; businessDate: string; startedAt: string; completedAt: string | null; status: RunStatus; triggeredBy: string;
  erpRecordsChecked: number; externalRecordsChecked: number; mismatchCount: number; error: string | null;
}

export interface DashboardSummary {
  windowHours: number; generatedAt: string; systems: SystemStats[];
  ordersImported: number; ordersCompleted: number; ordersOnHold: number; endToEndP50Ms: number | null; endToEndP95Ms: number | null;
  outboxPending: number; deadLettersOpen: number; deadLettersReplaying: number;
  lastReconciliation: RunSummary | null; throughput: ThroughputBucket[]; channels: ChannelState[];
}

export interface DeadLetterItem {
  id: number; direction: Direction; system: ExternalSystem; messageType: string; entityKey: string; reason: string; error: string;
  attempts: number; status: DeadLetterStatus; replayCount: number; createdAt: string; updatedAt: string;
  lastReplayedBy: string | null; lastReplayedAt: string | null;
}

export interface DeadLetter extends DeadLetterItem {
  payload: string; resolvedAt: string | null; resolvedBy: string | null; resolutionNote: string | null;
  outboxMessageId: string | null; correlationId: string;
}

export interface ReplayResult { requested: number; queued: number; skipped: number[]; }

export interface Mismatch {
  id: number; runId: number; system: ExternalSystem; entityType: string; entityKey: string; type: MismatchType;
  erpValue: string | null; externalValue: string | null; details: string;
}

export interface RunDetail { run: RunSummary; breakdown: { system: ExternalSystem; type: MismatchType; count: number }[]; }

export interface AuditEntry {
  id: number; timestamp: string; username: string; action: string; entityType: string; entityId: string | null;
  details: string | null; ipAddress: string | null;
}
