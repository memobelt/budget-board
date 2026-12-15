using System.Globalization;
using System.Text.RegularExpressions;
using BudgetBoard.Service.Models;

namespace BudgetBoard.Service.Helpers;

/// <summary>
/// Reads back the lines written by <see cref="TransactionSyncLogging"/>.
/// The formats are the Transaction(Synced|SyncSummary)Log strings in LogStrings.resx.
/// </summary>
public static partial class TransactionSyncLogParser
{
    private const string TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff zzz";

    [GeneratedRegex(
        @"^(?<time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2}) \[\w+\] (?<message>.*)$"
    )]
    private static partial Regex LineRegex();

    // Descriptions come from the bank and can contain the separator, so everything after
    // the description is matched by its label.
    [GeneratedRegex(
        @"^(?<source>\w+) \| (?<account>.*?) \| (?<date>\d[\d./-]*) \| (?<description>.*) \| amount from \w+ '?(?<amount>[^'|]*?)'? \| saved amount (?<saved>\S+) \| pending (?<pending>\w+) \| (?<status>[^|]+) \| id (?<id>.*)$"
    )]
    private static partial Regex EntryRegex();

    [GeneratedRegex(
        @"^(?<source>\w+) transaction sync for account '(?<account>.*)': \d+ received, "
    )]
    private static partial Regex SummaryRegex();

    /// <summary>
    /// Groups the lines of a log file by account, and by sync within each account.
    /// Lines that aren't recognized are ignored.
    /// </summary>
    public static async Task<IReadOnlyList<SyncLogAccount>> ParseAsync(TextReader reader)
    {
        var accounts = new Dictionary<(string Source, string Name), SyncLogAccount>();

        SyncLogAccountSync GetCurrentSync(Match match, DateTime time)
        {
            var source = match.Groups["source"].Value;
            var name = match.Groups["account"].Value;
            if (!accounts.TryGetValue((source, name), out var account))
            {
                account = new SyncLogAccount { Source = source, Name = name };
                accounts.Add((source, name), account);
            }

            // Each sync of an account ends with its summary line.
            if (account.Syncs.LastOrDefault() is not { IsComplete: false } sync)
            {
                sync = new SyncLogAccountSync();
                account.Syncs.Add(sync);
            }

            sync.Time = time;
            return sync;
        }

        while (await reader.ReadLineAsync() is { } line)
        {
            var lineMatch = LineRegex().Match(line);
            if (
                !lineMatch.Success
                || !DateTimeOffset.TryParseExact(
                    lineMatch.Groups["time"].Value,
                    TimestampFormat,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var time
                )
            )
            {
                continue;
            }

            var message = lineMatch.Groups["message"].Value;

            var entryMatch = EntryRegex().Match(message);
            if (entryMatch.Success)
            {
                GetCurrentSync(entryMatch, time.UtcDateTime).Entries.Add(CreateEntry(entryMatch));
                continue;
            }

            var summaryMatch = SummaryRegex().Match(message);
            if (summaryMatch.Success)
            {
                GetCurrentSync(summaryMatch, time.UtcDateTime).IsComplete = true;
            }
        }

        foreach (var account in accounts.Values)
        {
            account.Syncs.Reverse();
        }

        return [.. accounts.Values.OrderBy(a => a.Name).ThenBy(a => a.Source)];
    }

    /// <summary>
    /// Returns the account a line is about, or null when the line isn't recognized.
    /// </summary>
    public static string? GetAccountName(string line)
    {
        var lineMatch = LineRegex().Match(line);
        if (!lineMatch.Success)
        {
            return null;
        }

        var message = lineMatch.Groups["message"].Value;
        var match = EntryRegex().Match(message);
        if (!match.Success)
        {
            match = SummaryRegex().Match(message);
        }

        return match.Success ? match.Groups["account"].Value : null;
    }

    private static SyncLogEntry CreateEntry(Match match) =>
        new()
        {
            SyncID = match.Groups["id"].Value,
            Status = ParseStatus(match.Groups["status"].Value),
            Date = ParseDate(match.Groups["date"].Value),
            Description = match.Groups["description"].Value,
            ReceivedAmount = ParseAmount(match.Groups["amount"].Value),
            SavedAmount = ParseAmount(match.Groups["saved"].Value),
            Pending = bool.TryParse(match.Groups["pending"].Value, out var pending) && pending,
        };

    private static string ParseStatus(string status) =>
        status switch
        {
            "new" => SyncLogEntryStatus.New,
            "linked to manual entry" => SyncLogEntryStatus.LinkedToManual,
            "already synced" => SyncLogEntryStatus.AlreadySynced,
            _ when status.StartsWith("skipped", StringComparison.Ordinal) =>
                SyncLogEntryStatus.Skipped,
            _ => SyncLogEntryStatus.Unknown,
        };

    // Older logs have dates such as 12/15/2026, which the invariant culture also reads.
    private static DateOnly? ParseDate(string date) =>
        DateOnly.TryParse(date, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    private static decimal? ParseAmount(string amount) =>
        decimal.TryParse(
            amount,
            NumberStyles.Number,
            CultureInfo.InvariantCulture,
            out var parsed
        )
            ? parsed
            : null;
}
