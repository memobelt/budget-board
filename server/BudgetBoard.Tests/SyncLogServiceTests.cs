using System.Globalization;
using BudgetBoard.Database.Models;
using BudgetBoard.IntegrationTests.Fakers;
using BudgetBoard.Service;
using BudgetBoard.Service.Helpers;
using BudgetBoard.Service.Interfaces;
using BudgetBoard.Service.Models;
using BudgetBoard.Service.Resources;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;

namespace BudgetBoard.IntegrationTests;

[Collection("IntegrationTests")]
public sealed class SyncLogServiceTests : IDisposable
{
    private readonly TestHelper _helper = new();
    private readonly string _directory = Directory.CreateTempSubdirectory("sync-logs").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private SyncLogService CreateService(string? directory = null) =>
        new(
            Mock.Of<ILogger<ISyncLogService>>(),
            _helper.UserDataContext,
            TestHelper.CreateMockLocalizer<ResponseStrings>(),
            TestHelper.CreateMockLocalizer<LogStrings>(),
            directory ?? _directory
        );

    private void WriteLog(string id, params string[] lines) =>
        File.WriteAllLines(Path.Combine(_directory, $"transaction-sync-{id}.txt"), lines);

    private static string Entry(
        string time,
        string account,
        string status = "new",
        string date = "2026-12-14",
        string description = "Coffee",
        string amount = "'-5.25'",
        string saved = "-5.25",
        string pending = "False",
        string id = "TRN-1",
        string source = "SimpleFIN"
    ) =>
        $"2026-12-15 {time}.000 -05:00 [INF] {source} | {account} | {date} | {description} | amount from {source} {amount} | saved amount {saved} | pending {pending} | {status} | id {id}";

    private static string Summary(string time, string account, string source = "SimpleFIN") =>
        $"2026-12-15 {time}.000 -05:00 [INF] {source} transaction sync for account '{account}': 1 received, 1 created, 0 already existed, 0 skipped (before sync start date).";

    private void AddAccount(Guid userId, string name)
    {
        var account = new AccountFaker(userId).Generate();
        account.Name = name;
        _helper.UserDataContext.Accounts.Add(account);
        _helper.UserDataContext.SaveChanges();
    }

    [Fact]
    public async Task ReadSyncLogsAsync_WhenLogsExist_ShouldReturnSummariesNewestFirst()
    {
        WriteLog("20261214", Entry("08:00:00", "Checking"), Summary("08:00:01", "Checking"));
        WriteLog(
            "20261215",
            Entry("08:00:00", "Checking"),
            Entry("08:00:00", "Checking", "already synced"),
            Summary("08:00:01", "Checking"),
            Entry("16:00:00", "Savings"),
            Summary("16:00:02", "Savings")
        );
        WriteLog("20261215_001", Entry("17:00:00", "Checking"));
        File.WriteAllText(Path.Combine(_directory, "applog-20261215.txt"), "{}");
        File.WriteAllText(Path.Combine(_directory, "transaction-sync-notes.txt"), "notes");

        var logs = await CreateService().ReadSyncLogsAsync(_helper.demoUser.Id);

        logs.Select(l => l.ID).Should().Equal("20261215_001", "20261215", "20261214");
        logs[1].Date.Should().Be(new DateOnly(2026, 12, 15));
        logs[1].AccountCount.Should().Be(2);
        logs[1].NewCount.Should().Be(2);
        logs[1]
            .LastEntryAt.Should()
            .Be(new DateTime(2026, 12, 15, 21, 0, 2, DateTimeKind.Utc));
    }

    [Fact]
    public async Task ReadSyncLogsAsync_WhenDirectoryIsMissing_ShouldReturnEmpty()
    {
        var logs = await CreateService(Path.Combine(_directory, "missing"))
            .ReadSyncLogsAsync(_helper.demoUser.Id);

        logs.Should().BeEmpty();
    }

    [Fact]
    public async Task ReadSyncLogAsync_WhenAccountSyncedSeveralTimes_ShouldSeparateEachSync()
    {
        WriteLog(
            "20261215",
            Entry("08:00:00", "Checking", id: "a"),
            Entry("08:00:00", "Checking", id: "b"),
            Summary("08:00:01", "Checking"),
            Entry("16:00:00", "Checking", "already synced", id: "a"),
            // The second sync stopped before its summary was written.
            Entry("16:00:00", "Card", id: "c")
        );

        var log = await CreateService().ReadSyncLogAsync(_helper.demoUser.Id, "20261215");

        log.Accounts.Select(a => a.Name).Should().Equal("Card", "Checking");
        var syncs = log.Accounts[1].Syncs;
        syncs.Should().HaveCount(2);
        syncs[0].IsComplete.Should().BeFalse();
        syncs[0].Entries.Select(e => e.SyncID).Should().Equal("a");
        syncs[1].IsComplete.Should().BeTrue();
        syncs[1].Entries.Select(e => e.SyncID).Should().Equal("a", "b");
    }

    [Theory]
    [InlineData("new", SyncLogEntryStatus.New)]
    [InlineData("linked to manual entry", SyncLogEntryStatus.LinkedToManual)]
    [InlineData("already synced", SyncLogEntryStatus.AlreadySynced)]
    [InlineData("skipped (before sync start date)", SyncLogEntryStatus.Skipped)]
    [InlineData("something else", SyncLogEntryStatus.Unknown)]
    public async Task ReadSyncLogAsync_WhenEntryHasStatus_ShouldReadIt(string text, string expected)
    {
        WriteLog("20261215", Entry("08:00:00", "Checking", text));

        var log = await CreateService().ReadSyncLogAsync(_helper.demoUser.Id, "20261215");

        log.Accounts.Single().Syncs.Single().Entries.Single().Status.Should().Be(expected);
    }

    [Fact]
    public async Task ReadSyncLogAsync_WhenLinesVary_ShouldReadEveryField()
    {
        WriteLog(
            "20261215",
            "not a log line",
            Entry(
                "08:00:00",
                "Mom's 'Joint' | Card",
                "skipped (before sync start date)",
                date: "12/01/2026",
                description: "SQ *CAFE | BAR 'N' GRILL",
                amount: "'-1,048.10'",
                saved: "-",
                pending: "True",
                id: "TRN-9"
            ),
            Entry(
                "08:00:00",
                "Lunch",
                amount: "-3.5",
                saved: "-4",
                pending: "unknown",
                source: "LunchFlow"
            )
        );

        var log = await CreateService().ReadSyncLogAsync(_helper.demoUser.Id, "20261215");

        var card = log.Accounts.Single(a => a.Name == "Mom's 'Joint' | Card");
        card.Source.Should().Be("SimpleFIN");
        card.Syncs.Single()
            .Entries.Single()
            .Should()
            .BeEquivalentTo(
                new SyncLogEntry
                {
                    SyncID = "TRN-9",
                    Status = SyncLogEntryStatus.Skipped,
                    Date = new DateOnly(2026, 12, 1),
                    Description = "SQ *CAFE | BAR 'N' GRILL",
                    ReceivedAmount = -1048.10m,
                    SavedAmount = null,
                    Pending = true,
                }
            );

        var lunch = log.Accounts.Single(a => a.Name == "Lunch").Syncs.Single().Entries.Single();
        lunch.ReceivedAmount.Should().Be(-3.5m);
        lunch.SavedAmount.Should().Be(-4m);
        lunch.Pending.Should().BeFalse();
    }

    [Fact]
    public async Task ReadSyncLogAsync_WhenFileIsOpenForWriting_ShouldStillReadIt()
    {
        WriteLog("20261215", Entry("08:00:00", "Checking"));
        await using var writer = new FileStream(
            Path.Combine(_directory, "transaction-sync-20261215.txt"),
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read
        );

        var log = await CreateService().ReadSyncLogAsync(_helper.demoUser.Id, "20261215");

        log.Accounts.Should().ContainSingle();
    }

    [Theory]
    [InlineData("20261216")]
    [InlineData("99999999")]
    [InlineData("")]
    [InlineData("../secret")]
    [InlineData("20261215/../../secret")]
    [InlineData("20261215\n")]
    public async Task ReadSyncLogAsync_WhenIdIsNotALog_ShouldThrow(string id)
    {
        WriteLog("20261215", Entry("08:00:00", "Checking"));

        var act = () => CreateService().ReadSyncLogAsync(_helper.demoUser.Id, id);

        await act.Should()
            .ThrowAsync<BudgetBoardServiceException>()
            .WithMessage("SyncLogNotFoundError");
    }

    [Fact]
    public async Task ReadSyncLogs_WhenThereAreOtherUsers_ShouldOnlyShowAccountsThatAreCertainlyTheirs()
    {
        var otherUser = new ApplicationUserFaker().Generate();
        _helper.UserDataContext.Users.Add(otherUser);
        _helper.UserDataContext.SaveChanges();
        AddAccount(_helper.demoUser.Id, "Mine");
        AddAccount(_helper.demoUser.Id, "Shared Name");
        AddAccount(otherUser.Id, "Shared Name");
        AddAccount(otherUser.Id, "Theirs");

        WriteLog("20261214", Entry("08:00:00", "Theirs"));
        WriteLog(
            "20261215",
            Entry("08:00:00", "Mine"),
            Entry("08:00:00", "Shared Name"),
            Entry("08:00:00", "Theirs"),
            Entry("08:00:00", "Renamed Since")
        );

        var service = CreateService();

        (await service.ReadSyncLogsAsync(_helper.demoUser.Id))
            .Should()
            .ContainSingle()
            .Which.AccountCount.Should()
            .Be(1);
        (await service.ReadSyncLogAsync(_helper.demoUser.Id, "20261215"))
            .Accounts.Select(a => a.Name)
            .Should()
            .Equal("Mine");
    }

    [Fact]
    public void LogStrings_ShouldStillMatchWhatTheParserReads()
    {
        // The parser depends on the wording in LogStrings.resx, so this catches a change to it.
        var resources = new System.Resources.ResourceManager(typeof(LogStrings));
        var lines = new List<string>();
        foreach (var source in new[] { AccountSource.SimpleFIN, AccountSource.LunchFlow })
        {
            var key = source == AccountSource.SimpleFIN ? "SimpleFin" : "LunchFlow";
            foreach (
                var message in new[]
                {
                    string.Format(
                        CultureInfo.InvariantCulture,
                        resources.GetString($"{key}TransactionSyncedLog")!,
                        "new",
                        "Checking",
                        "2026-12-14",
                        "Coffee",
                        "-5.25",
                        "-5.25",
                        false,
                        "TRN-1"
                    ),
                    string.Format(
                        CultureInfo.InvariantCulture,
                        resources.GetString($"{key}TransactionSyncSummaryLog")!,
                        "Checking",
                        1,
                        1,
                        0,
                        0
                    ),
                }
            )
            {
                lines.Add($"2026-12-15 08:00:00.000 -05:00 [INF] {message}");
            }
        }

        var accounts = TransactionSyncLogParser
            .ParseAsync(new StringReader(string.Join('\n', lines)))
            .Result;

        accounts.Should().HaveCount(2);
        accounts
            .SelectMany(a => a.Syncs)
            .Should()
            .OnlyContain(s =>
                s.IsComplete
                && s.Entries.Count == 1
                && s.Entries[0].Status == SyncLogEntryStatus.New
                && s.Entries[0].ReceivedAmount == -5.25m
                && s.Entries[0].SyncID == "TRN-1"
            );
    }
}
