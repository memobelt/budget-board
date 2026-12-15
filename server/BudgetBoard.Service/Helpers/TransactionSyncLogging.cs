using Microsoft.Extensions.Logging;

namespace BudgetBoard.Service.Helpers;

/// <summary>
/// Writes transaction sync log entries tagged with the <see cref="PropertyName"/> property,
/// so the logging configuration can route them to a dedicated log file.
/// </summary>
public static class TransactionSyncLogging
{
    public const string PropertyName = "TransactionSync";

    /// <summary>
    /// Where the log files are written, relative to the working directory.
    /// Must match the transaction sync log path in appsettings.json. That log must also be "shared",
    /// so it continues at the new end of the file after <see cref="SyncLogService"/> shortens it.
    /// </summary>
    public const string LogDirectory = "Logs";
    public const string LogFilePrefix = "transaction-sync-";

    private static readonly Dictionary<string, object> Scope = new() { [PropertyName] = true };

    public static void LogTransactionSync(this ILogger logger, string message)
    {
        using (logger.BeginScope(Scope))
        {
            logger.LogInformation("{LogMessage}", message);
        }
    }
}
