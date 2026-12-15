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
    INowProvider nowProvider,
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
        var isVisible = await GetAccountFilterAsync(userGuid);

        var logs = new List<ISyncLogResponse>();
        foreach (var id in GetLogIds())
        {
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

    /// <inheritdoc />
    public async Task DeleteSyncLogAsync(Guid userGuid, string syncLogId)
    {
        // Also makes sure the log exists, and that the user can see something in it.
        var log = await ReadSyncLogAsync(userGuid, syncLogId);

        await DeleteLogFileAsync(log.ID, log.Date, await GetAccountFilterAsync(userGuid));
    }

    /// <inheritdoc />
    public async Task DeleteSyncLogsAsync(Guid userGuid)
    {
        var isVisible = await GetAccountFilterAsync(userGuid);

        foreach (var id in GetLogIds())
        {
            if (TryParseLogDate(id, out var date))
            {
                await DeleteLogFileAsync(id, date, isVisible);
            }
        }
    }

    private List<string> GetLogIds() =>
        !Directory.Exists(logDirectory)
            ? []
            :
            [
                .. Directory
                    .EnumerateFiles(logDirectory, $"{TransactionSyncLogging.LogFilePrefix}*.txt")
                    .Select(path =>
                        Path.GetFileNameWithoutExtension(path)[
                            TransactionSyncLogging.LogFilePrefix.Length..
                        ]
                    ),
            ];

    private string GetLogPath(string id) =>
        Path.Combine(logDirectory, $"{TransactionSyncLogging.LogFilePrefix}{id}.txt");

    private static bool TryParseLogDate(string id, out DateOnly date)
    {
        date = default;
        var match = LogIdRegex().Match(id);
        return match.Success
            && DateOnly.TryParseExact(
                match.Groups["date"].Value,
                "yyyyMMdd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out date
            );
    }

    /// <summary>
    /// The log files are shared by all users and only identify accounts by name. With more than one
    /// user, only names that belong to this user and nobody else are safe to show.
    /// </summary>
    /// <returns>Whether an account name is visible, or null when everything is.</returns>
    private async Task<Func<string, bool>?> GetAccountFilterAsync(Guid userGuid)
    {
        if (!await userDataContext.ApplicationUsers.AnyAsync(u => u.Id != userGuid))
        {
            return null;
        }

        var accounts = await userDataContext
            .Accounts.Select(a => new { a.Name, a.UserID })
            .ToListAsync();
        var ownNames = accounts.Where(a => a.UserID == userGuid).Select(a => a.Name).ToHashSet();
        ownNames.ExceptWith(accounts.Where(a => a.UserID != userGuid).Select(a => a.Name));

        return ownNames.Contains;
    }

    /// <summary>
    /// Returns null when the log doesn't exist or has nothing the user can see.
    /// </summary>
    private async Task<SyncLogDetailsResponse?> ReadLogFileAsync(
        string id,
        Func<string, bool>? isVisible
    )
    {
        // The ID comes from the URL, so it must never be able to point at another file.
        if (!TryParseLogDate(id, out var date))
        {
            return null;
        }

        IReadOnlyList<SyncLogAccount> accounts;
        try
        {
            // Today's file is still open for writing, and old files can be deleted at any time.
            await using var stream = new FileStream(
                GetLogPath(id),
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete
            );
            using var reader = new StreamReader(stream);
            accounts =
            [
                .. (await TransactionSyncLogParser.ParseAsync(reader)).Where(a =>
                    isVisible == null || isVisible(a.Name)
                ),
            ];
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

    /// <summary>
    /// Removes the lines the user can see. Other users' lines stay in the file.
    /// </summary>
    private async Task DeleteLogFileAsync(string id, DateOnly date, Func<string, bool>? isVisible)
    {
        var path = GetLogPath(id);

        // Today's file is still open for writing. Deleting it would lose everything that is logged
        // until the server restarts or the next day starts, so it's emptied instead.
        var isInUse = date >= DateOnly.FromDateTime(nowProvider.Now);

        if (isVisible == null && !isInUse)
        {
            File.Delete(path);
            return;
        }

        var keptLines = new List<string>();
        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.ReadWrite | FileShare.Delete
            );

            if (isVisible != null)
            {
                using var reader = new StreamReader(stream, leaveOpen: true);
                while (await reader.ReadLineAsync() is { } line)
                {
                    if (
                        TransactionSyncLogParser.GetAccountName(line) is not { } name
                        || !isVisible(name)
                    )
                    {
                        keptLines.Add(line);
                    }
                }
            }

            stream.SetLength(0);
            stream.Position = 0;
            await using var writer = new StreamWriter(stream);
            foreach (var line in keptLines)
            {
                await writer.WriteLineAsync(line);
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }

        if (keptLines.Count == 0 && !isInUse)
        {
            File.Delete(path);
        }
    }
}
