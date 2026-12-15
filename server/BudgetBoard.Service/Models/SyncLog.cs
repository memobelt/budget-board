namespace BudgetBoard.Service.Models;

public interface ISyncLogResponse
{
    /// <summary>
    /// The part of the file name that identifies the log, for example 20261215.
    /// </summary>
    string ID { get; }
    DateOnly Date { get; }
    DateTime LastEntryAt { get; }
    int AccountCount { get; }
    int NewCount { get; }
}

public class SyncLogResponse : ISyncLogResponse
{
    public required string ID { get; set; }
    public required DateOnly Date { get; set; }
    public required DateTime LastEntryAt { get; set; }
    public required int AccountCount { get; set; }
    public required int NewCount { get; set; }
}

public interface ISyncLogDetailsResponse : ISyncLogResponse
{
    IReadOnlyList<SyncLogAccount> Accounts { get; }
}

public class SyncLogDetailsResponse : SyncLogResponse, ISyncLogDetailsResponse
{
    public required IReadOnlyList<SyncLogAccount> Accounts { get; set; }
}

/// <summary>
/// Everything a log file holds about one account.
/// </summary>
public class SyncLogAccount
{
    public required string Name { get; set; }

    /// <summary>
    /// The sync provider, for example SimpleFIN.
    /// </summary>
    public required string Source { get; set; }

    /// <summary>
    /// The account's syncs, newest first.
    /// </summary>
    public List<SyncLogAccountSync> Syncs { get; set; } = [];
}

/// <summary>
/// One sync of one account.
/// </summary>
public class SyncLogAccountSync
{
    /// <summary>
    /// When (UTC) the last line of this sync was written.
    /// </summary>
    public DateTime Time { get; set; }

    /// <summary>
    /// False when the closing summary line is missing, because the sync failed or is still running.
    /// </summary>
    public bool IsComplete { get; set; } = false;

    public List<SyncLogEntry> Entries { get; set; } = [];
}

/// <summary>
/// What a sync did with a transaction it received.
/// </summary>
public static class SyncLogEntryStatus
{
    public const string New = "New";
    public const string LinkedToManual = "LinkedToManual";
    public const string AlreadySynced = "AlreadySynced";
    public const string Skipped = "Skipped";
    public const string Unknown = "Unknown";
}

/// <summary>
/// One transaction received during a sync.
/// </summary>
public class SyncLogEntry
{
    /// <summary>
    /// The provider's identifier for the transaction.
    /// </summary>
    public required string SyncID { get; set; }

    /// <summary>
    /// See <see cref="SyncLogEntryStatus"/>.
    /// </summary>
    public required string Status { get; set; }

    /// <summary>
    /// The transaction date, or null when it couldn't be read.
    /// </summary>
    public DateOnly? Date { get; set; }
    public required string Description { get; set; }

    /// <summary>
    /// The amount sent by the provider, or null when it couldn't be read.
    /// </summary>
    public decimal? ReceivedAmount { get; set; }

    /// <summary>
    /// The amount stored on the transaction, or null when nothing was stored.
    /// </summary>
    public decimal? SavedAmount { get; set; }
    public bool Pending { get; set; }
}
