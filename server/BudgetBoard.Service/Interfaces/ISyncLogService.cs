using BudgetBoard.Service.Models;

namespace BudgetBoard.Service.Interfaces;

/// <summary>
/// Service for reading the transaction sync log files.
/// </summary>
public interface ISyncLogService
{
    /// <summary>
    /// Retrieves a summary of each log file that has entries for the user, newest first.
    /// </summary>
    /// <param name="userGuid">The unique identifier of the user.</param>
    /// <returns>A collection of sync log summaries.</returns>
    Task<IReadOnlyList<ISyncLogResponse>> ReadSyncLogsAsync(Guid userGuid);

    /// <summary>
    /// Retrieves the contents of a single log file, organized by account.
    /// </summary>
    /// <param name="userGuid">The unique identifier of the user.</param>
    /// <param name="syncLogId">The log's identifier, as returned by <see cref="ReadSyncLogsAsync"/>.</param>
    /// <returns>The sync log details.</returns>
    Task<ISyncLogDetailsResponse> ReadSyncLogAsync(Guid userGuid, string syncLogId);

    /// <summary>
    /// Permanently deletes everything the user can see in a single log.
    /// </summary>
    /// <param name="userGuid">The unique identifier of the user.</param>
    /// <param name="syncLogId">The log's identifier, as returned by <see cref="ReadSyncLogsAsync"/>.</param>
    Task DeleteSyncLogAsync(Guid userGuid, string syncLogId);

    /// <summary>
    /// Permanently deletes everything the user can see in all logs.
    /// </summary>
    /// <param name="userGuid">The unique identifier of the user.</param>
    Task DeleteSyncLogsAsync(Guid userGuid);
}
