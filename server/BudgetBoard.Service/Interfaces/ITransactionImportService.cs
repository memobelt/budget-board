using BudgetBoard.Service.Models;

namespace BudgetBoard.Service.Interfaces;

/// <summary>
/// Service for importing transactions in the background.
/// </summary>
public interface ITransactionImportService
{
    /// <summary>
    /// Saves an import as a job for the background worker and returns without waiting for it.
    /// </summary>
    /// <param name="userGuid">The unique identifier of the user.</param>
    /// <param name="request">The transactions to import.</param>
    /// <param name="idempotencyKey">
    /// Optional. Identifies this import; sending the same key again returns the existing job.
    /// </param>
    Task<TransactionImportJobResponse> EnqueueAsync(
        Guid userGuid,
        ITransactionImportRequest request,
        string? idempotencyKey = null
    );

    /// <summary>
    /// Retrieves a job's progress, or null when the user has no such job.
    /// </summary>
    Task<TransactionImportJobResponse?> ReadStatusAsync(Guid userGuid, Guid jobId);

    /// <summary>
    /// Asks a job to stop. Transactions that were already imported are kept.
    /// </summary>
    Task<TransactionImportJobResponse?> RequestCancellationAsync(Guid userGuid, Guid jobId);

    /// <summary>
    /// Runs the next waiting job, if any. Called by the background worker.
    /// </summary>
    /// <returns>False when there was nothing to do.</returns>
    Task<bool> ProcessNextAsync(CancellationToken cancellationToken);
}
