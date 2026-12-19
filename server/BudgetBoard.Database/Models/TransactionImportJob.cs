namespace BudgetBoard.Database.Models;

public static class TransactionImportJobStatuses
{
    public const string Pending = "Pending";
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string CompletedWithErrors = "CompletedWithErrors";
    public const string Failed = "Failed";
    public const string Cancelled = "Cancelled";
}

/// <summary>
/// A transaction import that is waiting for, or being run by, the background worker.
/// </summary>
public class TransactionImportJob
{
    public const int MaxIdempotencyKeyLength = 200;

    public Guid ID { get; set; } = Guid.NewGuid();

    public required Guid UserID { get; set; }

    public ApplicationUser? User { get; set; }

    public required string Status { get; set; } = TransactionImportJobStatuses.Pending;

    /// <summary>
    /// The import request as JSON, kept so the job can still run after a server restart.
    /// </summary>
    public required string Payload { get; set; }

    /// <summary>
    /// Identifies one import, so that sending the same request twice doesn't import it twice.
    /// </summary>
    public string? IdempotencyKey { get; set; }

    public int TotalCount { get; set; }

    /// <summary>
    /// How many rows have been handled so far, whether they succeeded or failed.
    /// </summary>
    public int ProcessedCount { get; set; }

    public int SucceededCount { get; set; }

    public int FailedCount { get; set; }

    /// <summary>
    /// How many times the job was started. More than once means an earlier run stopped halfway.
    /// </summary>
    public int AttemptCount { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? StartedAt { get; set; }

    public DateTime? CompletedAt { get; set; }

    /// <summary>
    /// When the worker last reported progress. Null when the job isn't running.
    /// </summary>
    public DateTime? LastHeartbeatAt { get; set; }

    /// <summary>
    /// After this time, a running job's worker is assumed to have stopped and the job is queued
    /// again. Null when the job isn't running.
    /// </summary>
    public DateTime? LeaseExpiresAt { get; set; }

    /// <summary>
    /// When the user asked to stop the job. A running job only stops after its current batch.
    /// </summary>
    public DateTime? CancellationRequestedAt { get; set; }

    public string? ErrorMessage { get; set; }
}
