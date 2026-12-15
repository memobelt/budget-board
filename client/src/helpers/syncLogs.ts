import {
  ISyncLogAccountSync,
  ISyncLogEntry,
  SyncLogEntryStatuses,
} from "~/models/syncLog";

/** Whether the sync added the transaction, or linked it to one the user had entered. */
export const isSyncLogEntryChange = (entry: ISyncLogEntry): boolean =>
  entry.status === SyncLogEntryStatuses.New ||
  entry.status === SyncLogEntryStatuses.LinkedToManual;

/** Whether a sync is worth showing without being asked to. */
export const isSyncNotable = (sync: ISyncLogAccountSync): boolean =>
  !sync.isComplete || sync.entries.some(isSyncLogEntryChange);

export const getNewEntryCount = (syncs: ISyncLogAccountSync[]): number =>
  syncs
    .flatMap((sync) => sync.entries)
    .filter((entry) => entry.status === SyncLogEntryStatuses.New).length;
