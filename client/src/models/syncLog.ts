export const SyncLogEntryStatuses = {
  New: "New",
  LinkedToManual: "LinkedToManual",
  AlreadySynced: "AlreadySynced",
  Skipped: "Skipped",
  Unknown: "Unknown",
} as const;

export type SyncLogEntryStatus =
  (typeof SyncLogEntryStatuses)[keyof typeof SyncLogEntryStatuses];

export interface ISyncLogResponse {
  id: string;
  date: string;
  lastEntryAt: string;
  accountCount: number;
  newCount: number;
}

export interface ISyncLogEntry {
  syncID: string;
  status: SyncLogEntryStatus;
  date: string | null;
  description: string;
  receivedAmount: number | null;
  savedAmount: number | null;
  pending: boolean;
}

export interface ISyncLogAccountSync {
  time: string;
  isComplete: boolean;
  entries: ISyncLogEntry[];
}

export interface ISyncLogAccount {
  name: string;
  source: string;
  syncs: ISyncLogAccountSync[];
}

export interface ISyncLogDetailsResponse extends ISyncLogResponse {
  accounts: ISyncLogAccount[];
}
