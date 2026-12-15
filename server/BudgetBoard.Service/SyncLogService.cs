using System.Globalization;
using System.Text.RegularExpressions;
using BudgetBoard.Database.Data;
using BudgetBoard.Service.Helpers;
using BudgetBoard.Service.Interfaces;
using BudgetBoard.Service.Models;
using BudgetBoard.Service.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;

namespace BudgetBoard.Service;

/// <inheritdoc />
public partial class SyncLogService(
    ILogger<ISyncLogService> logger,
    UserDataContext userDataContext,
    IStringLocalizer<ResponseStrings> responseLocalizer,
    IStringLocalizer<LogStrings> logLocalizer,
    string logDirectory = TransactionSyncLogging.LogDirectory
) : ISyncLogService
{
    // The date, plus a sequence number when a day's log was split because of its size.
    [GeneratedRegex(@"^(?<date>\d{8})(_\d{3,})?\z", RegexOptions.ECMAScript)]
    private static partial Regex LogIdRegex();

    /// <inheritdoc />
    public async Task<IReadOnlyList<ISyncLogResponse>> ReadSyncLogsAsync(Guid userGuid)
    {
        if (!Directory.Exists(logDirectory))
        {
            return [];
        }

        var isVisible = await GetAccountFilterAsync(userGuid);

        var logs = new List<ISyncLogResponse>();
        foreach (
            var path in Directory.EnumerateFiles(
                logDirectory,
                $"{TransactionSyncLogging.LogFilePrefix}*.txt"
            )
        )
        {
            var id = Path.GetFileNameWithoutExtension(path)[
                TransactionSyncLogging.LogFilePrefix.Length..
            ];
            if (await ReadLogFileAsync(id, isVisible) is { } log)
            {
                logs.Add(
                    new SyncLogResponse
                    {
                        ID = log.ID,
                        Date = log.Date,
                        LastEntryAt = log.LastEntryAt,
                        AccountCount = log.AccountCount,
                        NewCount = log.NewCount,
                    }
                );
            }
        }

        return [.. logs.OrderByDescending(l => l.ID, StringComparer.Ordinal)];
    }

    /// <inheritdoc />
    public async Task<ISyncLogDetailsResponse> ReadSyncLogAsync(Guid userGuid, string syncLogId)
    {
        var log = await ReadLogFileAsync(syncLogId, await GetAccountFilterAsync(userGuid));
        if (log == null)
        {
            logger.LogError("{LogMessage}", logLocalizer["SyncLogNotFoundLog"]);
            throw new BudgetBoardServiceException(responseLocalizer["SyncLogNotFoundError"]);
        }

        return log;
    }

    /// <summary>
    /// The log files are shared by all users and only identify accounts by name. With more than one
    /// user, only names that belong to this user and nobody else are safe to show.
    /// </summary>
    private async Task<Func<SyncLogAccount, bool>> GetAccountFilterAsync(Guid userGuid)
    {
        if (!await userDataContext.ApplicationUsers.AnyAsync(u => u.Id != userGuid))
        {
            return _ => true;
        }

        var accounts = await userDataContext
            .Accounts.Select(a => new { a.Name, a.UserID })
            .ToListAsync();
        var ownNames = accounts.Where(a => a.UserID == userGuid).Select(a => a.Name).ToHashSet();
        ownNames.ExceptWith(accounts.Where(a => a.UserID != userGuid).Select(a => a.Name));

        return account => ownNames.Contains(account.Name);
    }

    /// <summary>
    /// Returns null when the log doesn't exist or has nothing the user can see.
    /// </summary>
    private async Task<SyncLogDetailsResponse?> ReadLogFileAsync(
        string id,
        Func<SyncLogAccount, bool> isVisible
    )
    {
        // The ID comes from the URL, so it must never be able to point at another file.
        var match = LogIdRegex().Match(id);
        if (
            !match.Success
            || !DateOnly.TryParseExact(
                match.Groups["date"].Value,
                "yyyyMMdd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date
            )
        )
        {
            return null;
        }

        var path = Path.Combine(logDirectory, $"{TransactionSyncLogging.LogFilePrefix}{id}.txt");
        IReadOnlyList<SyncLogAccount> accounts;
        try
        {
            // Today's file is still open for writing, and old files can be deleted at any time.
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete
            );
            using var reader = new StreamReader(stream);
            accounts = [.. (await TransactionSyncLogParser.ParseAsync(reader)).Where(isVisible)];
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        if (accounts.Count == 0)
        {
            return null;
        }

        return new SyncLogDetailsResponse
        {
            ID = id,
            Date = date,
            LastEntryAt = accounts.SelectMany(a => a.Syncs).Max(s => s.Time),
            AccountCount = accounts.Count,
            NewCount = accounts
                .SelectMany(a => a.Syncs)
                .SelectMany(s => s.Entries)
                .Count(e => e.Status == SyncLogEntryStatus.New),
            Accounts = accounts,
        };
    }
}
