using System.Collections.Concurrent;

namespace BudgetBoard.Service.Helpers;

/// <summary>
/// A lock per widget. A widget's configuration is one JSON string that is rewritten as a whole, so
/// this makes edits to the same widget take turns. It only works within one server process.
/// Take the lock before loading the widget. Otherwise an edit that had to wait still has the old
/// configuration, and undoes the other edit when it saves.
/// </summary>
public static class NetWorthWidgetConfigurationLock
{
    internal sealed class LockEntry
    {
        public LockEntry(SemaphoreSlim semaphore)
        {
            Semaphore = semaphore;
        }

        public SemaphoreSlim Semaphore { get; }
        // How many callers hold or are waiting for the lock. At 0, it can be removed.
        public int ActiveCount;
    }

    private static readonly ConcurrentDictionary<Guid, LockEntry> Locks = new();

    public static async Task<DisposableLock> AcquireLockAsync(Guid widgetSettingsId)
    {
        var lockEntry = Locks.GetOrAdd(
            widgetSettingsId,
            _ => new LockEntry(new SemaphoreSlim(1, 1))
        );
        Interlocked.Increment(ref lockEntry.ActiveCount);

        try
        {
            await lockEntry.Semaphore.WaitAsync();
            return new DisposableLock(widgetSettingsId, lockEntry);
        }
        catch
        {
            if (Interlocked.Decrement(ref lockEntry.ActiveCount) == 0)
            {
                RemoveIfUnused(widgetSettingsId, lockEntry);
            }

            throw;
        }
    }

    private static void RemoveIfUnused(Guid widgetSettingsId, LockEntry lockEntry)
    {
        while (true)
        {
            if (lockEntry.ActiveCount != 0)
            {
                return;
            }

            // Another thread already removed this entry, or replaced it with a new one.
            if (
                !Locks.TryGetValue(widgetSettingsId, out var currentEntry)
                || !ReferenceEquals(currentEntry, lockEntry)
            )
            {
                return;
            }

            if (
                Locks.TryRemove(widgetSettingsId, out var removedEntry)
                && ReferenceEquals(removedEntry, lockEntry)
            )
            {
                lockEntry.Semaphore.Dispose();
                return;
            }
        }
    }

    public sealed class DisposableLock : IDisposable
    {
        private readonly Guid _widgetSettingsId;
        private readonly LockEntry _lockEntry;
        private bool _disposed;

        internal DisposableLock(Guid widgetSettingsId, LockEntry lockEntry)
        {
            _widgetSettingsId = widgetSettingsId;
            _lockEntry = lockEntry;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                _lockEntry.Semaphore.Release();
            }
            finally
            {
                if (Interlocked.Decrement(ref _lockEntry.ActiveCount) == 0)
                {
                    RemoveIfUnused(_widgetSettingsId, _lockEntry);
                }

                _disposed = true;
            }
        }
    }
}
