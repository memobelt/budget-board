using System.Linq.Expressions;
using BudgetBoard.Database.Data;
using BudgetBoard.Database.Models;
using BudgetBoard.Service.Helpers;
using BudgetBoard.Service.Interfaces;
using BudgetBoard.Service.Models;
using BudgetBoard.Service.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;

namespace BudgetBoard.Service;

public class RecurringRuleService(
    ILogger<IRecurringRuleService> logger,
    UserDataContext userDataContext,
    INowProvider nowProvider,
    IStringLocalizer<ResponseStrings> responseLocalizer,
    IStringLocalizer<LogStrings> logLocalizer
) : IRecurringRuleService
{
    // How far an amount may be from the expected one to still count as close: 20%.
    private static readonly decimal MatchAmountTolerance = 0.2M;
    // Shorter names, e.g. "BP", would be found inside too many unrelated ones.
    private const int MinimumContainedNameLength = 3;

    public async Task CreateRecurringRuleAsync(
        Guid userGuid,
        IRecurringRuleRequest request,
        IEnumerable<Guid>? transactionIDs = null
    )
    {
        ValidateRequest(request);
        var ids = (transactionIDs ?? []).Distinct().ToList();
        var userData = await GetCurrentUserAsync(userGuid, t => ids.Contains(t.ID));
        var foundAccount =
            userData.Accounts.FirstOrDefault(a => a.ID == request.AccountID)
            ?? throw new BudgetBoardServiceException(
                responseLocalizer["RecurringRuleAccountNotFoundError"]
            );

        var transactions = ids.Select(transactionID => GetTransactionById(userData, transactionID))
            .ToList();
        foreach (var transaction in transactions)
        {
            if (transaction.AccountID != request.AccountID)
            {
                throw new BudgetBoardServiceException(
                    responseLocalizer["RecurringRuleAccountMismatchError"]
                );
            }
            if (transaction.RecurringRuleID.HasValue)
            {
                throw new BudgetBoardServiceException(
                    responseLocalizer["TransactionAlreadyRecurringError"]
                );
            }
        }

        var rule = new RecurringRule
        {
            UserID = userGuid,
            AccountID = request.AccountID,
            Account = foundAccount,
            MerchantName = request.MerchantName,
            Category = request.Category,
            Subcategory = request.Subcategory,
            Cadence = RecurringCadenceSerializer.Serialize(request.Cadence, responseLocalizer),
            StartDate = request.StartDate,
            EndDate = request.EndDate,
            IsActive = request.IsActive,
            AmountMode = ParseAmountMode(request.AmountMode),
            Amount = request.Amount,
        };

        foreach (var transaction in transactions)
        {
            rule.Transactions.Add(transaction);
            transaction.RecurringRule = rule;
        }

        userDataContext.RecurringRules.Add(rule);
        await userDataContext.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<IRecurringRuleResponse>> ReadRecurringRulesAsync(Guid userGuid)
    {
        var userData = await GetCurrentUserAsync(userGuid);
        return
        [
            .. userData
                .RecurringRules.OrderBy(rule => rule.StartDate)
                .ThenBy(rule => rule.MerchantName)
                .Select(rule =>
                    (IRecurringRuleResponse)
                        new RecurringRuleResponse(rule, nowProvider.Today, responseLocalizer)
                ),
        ];
    }

    public async Task UpdateRecurringRuleAsync(Guid userGuid, IRecurringRuleUpdateRequest request)
    {
        var userData = await GetCurrentUserAsync(userGuid);
        var rule = GetRecurringRuleById(userData, request.ID);
        var account = GetAccountById(userData, request.AccountID);

        ValidateRequest(request);

        if (rule.AccountID != request.AccountID)
        {
            // A rule's transactions must be in its own account, so moving the rule unlinks them.
            foreach (var transaction in rule.Transactions.ToList())
            {
                transaction.RecurringRuleID = null;
                transaction.RecurringRule = null;
            }
        }

        rule.AccountID = request.AccountID;
        rule.Account = account;
        rule.MerchantName = request.MerchantName;
        rule.Category = request.Category;
        rule.Subcategory = request.Subcategory;
        rule.Cadence = RecurringCadenceSerializer.Serialize(request.Cadence, responseLocalizer);
        rule.StartDate = request.StartDate;
        rule.EndDate = request.EndDate;
        rule.IsActive = request.IsActive;
        rule.AmountMode = ParseAmountMode(request.AmountMode);
        rule.Amount = request.Amount;

        await userDataContext.SaveChangesAsync();
    }

    public async Task DeleteRecurringRuleAsync(Guid userGuid, Guid recurringRuleID)
    {
        var userData = await GetCurrentUserAsync(userGuid);
        var rule = GetRecurringRuleById(userData, recurringRuleID);

        userDataContext.RecurringRules.Remove(rule);
        await userDataContext.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<RecurringForecastOccurrenceResponse>> ReadForecastAsync(
        Guid userGuid,
        DateOnly month
    )
    {
        var monthStart = new DateOnly(month.Year, month.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var today = nowProvider.Today;

        // The month is over, so nothing is expected in it anymore.
        if (monthEnd < today)
        {
            return [];
        }

        // Every charge due this month stays forecast, even once its due date has passed, until a
        // matching transaction pays it.
        var rangeStart = monthStart;

        var userData = await GetCurrentUserAsync(
            userGuid,
            t => t.Date >= monthStart && t.Date <= monthEnd
        );
        var rules = userData
            .RecurringRules.Where(rule =>
                rule.IsActive
                && rule.StartDate <= monthEnd
                && (rule.EndDate is null || rule.EndDate.Value >= rangeStart)
                && rule.Account!.HideTransactions == false
            )
            .ToList();
        var filteredRules = rules.Where(rule => !IsExcludedBudgetCategory(rule.Category)).ToList();

        var dueDates = filteredRules.ToDictionary(
            rule => rule,
            rule =>
                RecurringRuleOccurrenceCalculator.GetOccurrences(
                    rule,
                    rangeStart,
                    monthEnd,
                    responseLocalizer
                )
        );
        var unlinkedPayments = AssignUnlinkedPayments(dueDates, monthStart, monthEnd);

        var forecast = new List<RecurringForecastOccurrenceResponse>();
        foreach (var (rule, dates) in dueDates)
        {
            var amount = GetForecastAmount(rule);

            // A charge counts as paid by a transaction in the same month on the rule's account
            // with the same category and subcategory and either the same name (any amount) or
            // the exact same amount (any name, since banks relabel charges): either linked to
            // the rule, or not linked to any rule. Each pays its nearest due date.
            var pairedOccurrences = PairTransactionsWithOccurrences(
                rule,
                responseLocalizer,
                [.. GetLinkedPayments(rule, monthStart, monthEnd), .. unlinkedPayments[rule]],
                monthStart,
                monthEnd
            );
            foreach (var date in dates)
            {
                if (pairedOccurrences.Values.Contains(date))
                {
                    continue;
                }

                forecast.Add(
                    new RecurringForecastOccurrenceResponse
                    {
                        RuleID = rule.ID,
                        Date = date,
                        Amount = amount,
                        MerchantName = rule.MerchantName,
                        AccountID = rule.AccountID,
                        AccountName = rule.Account!.Name ?? string.Empty,
                        Category = rule.Category,
                        Subcategory = rule.Subcategory,
                    }
                );
            }
        }

        return
        [
            .. forecast
                .OrderBy(occurrence => occurrence.Date)
                .ThenBy(occurrence => occurrence.MerchantName),
        ];
    }

    public async Task MatchTransactionAsync(Guid userGuid, Transaction transaction)
    {
        if (
            transaction.RecurringRuleID.HasValue
            || transaction.Deleted.HasValue
            || IsExcludedBudgetCategory(transaction.Category)
            || transaction.SourceTransactionLink is not null
            || transaction.TargetTransactionLink is not null
        )
        {
            return;
        }

        // This runs for every transaction that is added or edited, so it only loads the payments of
        // the few rules in the same category.
        var rules = (
            await userDataContext
                .RecurringRules.Where(rule =>
                    rule.UserID == userGuid
                    && rule.IsActive
                    && rule.AccountID == transaction.AccountID
                )
                .ToListAsync()
        )
            .Where(rule =>
                !IsExcludedBudgetCategory(rule.Category) && HasSameCategory(rule, transaction)
            )
            .ToList();
        if (rules.Count == 0)
        {
            return;
        }

        var ruleIDs = rules.Select(rule => (Guid?)rule.ID).ToList();
        await userDataContext
            .Transactions.Where(t => ruleIDs.Contains(t.RecurringRuleID))
            .LoadAsync();

        // A rule on the same account with the same category and subcategory matches when the
        // name matches or the amount is exactly the same. When several do, the same name wins,
        // then a name the transaction's contains, then the amount picks between them.
        var matchingRules = rules
            .Where(rule => IsTransactionMatch(rule, transaction, responseLocalizer))
            .ToList();
        if (matchingRules.Count > 1)
        {
            matchingRules = NarrowMatches(
                matchingRules,
                rule => AreEqual(rule.MerchantName, transaction.MerchantName)
            );
        }
        if (matchingRules.Count > 1)
        {
            matchingRules = NarrowMatches(
                matchingRules,
                rule => IsNameMatch(rule.MerchantName, transaction.MerchantName)
            );
        }
        if (matchingRules.Count > 1)
        {
            matchingRules = NarrowMatches(
                matchingRules,
                rule => IsAmountWithinTolerance(GetForecastAmount(rule), transaction.Amount)
            );
        }
        if (matchingRules.Count != 1)
        {
            if (matchingRules.Count > 1)
            {
                logger.LogWarning(
                    "{LogMessage}",
                    logLocalizer["RecurringRuleAmbiguousMatchLog", transaction.ID]
                );
            }
            return;
        }

        var matchingRule = matchingRules[0];
        transaction.RecurringRuleID = matchingRule.ID;
        transaction.RecurringRule = matchingRule;
        // The next transaction in the same batch has to see that this due date is taken.
        matchingRule.Transactions.Add(transaction);
    }

    public async Task AssignTransactionsAsync(
        Guid userGuid,
        Guid recurringRuleID,
        IEnumerable<Guid> transactionIDs
    )
    {
        var ids = transactionIDs.Distinct().ToList();
        var userData = await GetCurrentUserAsync(userGuid, t => ids.Contains(t.ID));
        var rule = GetRecurringRuleById(userData, recurringRuleID);

        var transactions = ids.Select(transactionID => GetTransactionById(userData, transactionID))
            .ToList();

        foreach (var transaction in transactions)
        {
            if (transaction.AccountID != rule.AccountID)
            {
                throw new BudgetBoardServiceException(
                    responseLocalizer["RecurringRuleAccountMismatchError"]
                );
            }
            if (transaction.RecurringRuleID is Guid assignedRuleID && assignedRuleID != rule.ID)
            {
                throw new BudgetBoardServiceException(
                    responseLocalizer["TransactionAlreadyRecurringError"]
                );
            }
        }

        foreach (var transaction in transactions)
        {
            transaction.RecurringRuleID = rule.ID;
            transaction.RecurringRule = rule;
        }

        await userDataContext.SaveChangesAsync();
    }

    public async Task UnassignTransactionAsync(Guid userGuid, Guid transactionID)
    {
        var userData = await GetCurrentUserAsync(userGuid, t => t.ID == transactionID);
        var transaction = GetTransactionById(userData, transactionID);

        transaction.RecurringRuleID = null;
        transaction.RecurringRule = null;

        await userDataContext.SaveChangesAsync();
    }

    /// <summary>
    /// Loads the user's accounts, and their recurring rules with the transactions linked to them.
    /// </summary>
    /// <param name="otherTransactions">
    /// Which transactions to load besides the linked ones; none by default.
    /// </param>
    private async Task<ApplicationUser> GetCurrentUserAsync(
        Guid id,
        Expression<Func<Transaction, bool>>? otherTransactions = null
    )
    {
        otherTransactions ??= _ => false;
        return await UserDataServiceHelper.GetCurrentUserAsync(
            userDataContext,
            logger,
            logLocalizer,
            responseLocalizer,
            id,
            users =>
                users
                    .Include(u => u.RecurringRules)
                    .ThenInclude(r => r.Account)
                    .Include(u => u.RecurringRules)
                    .ThenInclude(r => r.Transactions)
                    .Include(u => u.Accounts)
                    .ThenInclude(a => a.Transactions.AsQueryable().Where(otherTransactions))
        );
    }

    private RecurringRule GetRecurringRuleById(ApplicationUser user, Guid recurringRuleID)
    {
        return user.RecurringRules.FirstOrDefault(r => r.ID == recurringRuleID)
            ?? throw new BudgetBoardServiceException(
                responseLocalizer["RecurringRuleNotFoundError"]
            );
    }

    private Account GetAccountById(ApplicationUser user, Guid accountID)
    {
        return user.Accounts.FirstOrDefault(a => a.ID == accountID)
            ?? throw new BudgetBoardServiceException(
                responseLocalizer["RecurringRuleAccountNotFoundError"]
            );
    }

    private Transaction GetTransactionById(ApplicationUser user, Guid transactionID)
    {
        return user.Accounts.SelectMany(a => a.Transactions)
                .FirstOrDefault(t => t.ID == transactionID)
            ?? throw new BudgetBoardServiceException(responseLocalizer["TransactionNotFoundError"]);
    }

    private static IEnumerable<Transaction> GetLinkedPayments(
        RecurringRule rule,
        DateOnly monthStart,
        DateOnly monthEnd
    ) =>
        rule.Transactions.Where(transaction =>
            transaction.Deleted is null && IsWithinRange(transaction.Date, monthStart, monthEnd)
        );

    /// <summary>
    /// Gives each of the month's transactions that isn't linked to a rule to the one rule it most
    /// likely pays, so a single payment never covers the charges of two rules. The best matches go
    /// first: the same name, then a name the transaction's contains, then the closest amount, then
    /// the nearest due date. A rule never takes more payments than it has charges left to pay.
    /// </summary>
    private static ILookup<RecurringRule, Transaction> AssignUnlinkedPayments(
        IReadOnlyDictionary<RecurringRule, IReadOnlyList<DateOnly>> dueDates,
        DateOnly monthStart,
        DateOnly monthEnd
    )
    {
        var candidates = dueDates
            .Where(entry => entry.Value.Count > 0)
            .SelectMany(entry =>
            {
                var (rule, dates) = entry;
                var amount = GetForecastAmount(rule);

                return (rule.Account?.Transactions ?? [])
                    .Where(transaction =>
                        transaction.RecurringRuleID is null
                        && transaction.Deleted is null
                        && IsSameCharge(rule, transaction)
                        && IsWithinRange(transaction.Date, monthStart, monthEnd)
                    )
                    .Select(transaction =>
                        (
                            Rule: rule,
                            Transaction: transaction,
                            HasSameName: AreEqual(rule.MerchantName, transaction.MerchantName),
                            HasNameMatch: IsNameMatch(rule.MerchantName, transaction.MerchantName),
                            AmountDifference: Math.Abs(amount - transaction.Amount),
                            DaysFromDueDate: dates.Min(date =>
                                Math.Abs(date.DayNumber - transaction.Date.DayNumber)
                            )
                        )
                    );
            })
            .OrderByDescending(candidate => candidate.HasSameName)
            .ThenByDescending(candidate => candidate.HasNameMatch)
            .ThenBy(candidate => candidate.AmountDifference)
            .ThenBy(candidate => candidate.DaysFromDueDate)
            // Equally good matches still have to come out the same way every time.
            .ThenBy(candidate => candidate.Transaction.Date)
            .ThenBy(candidate => candidate.Transaction.ID)
            .ThenBy(candidate => candidate.Rule.ID);

        var chargesLeft = dueDates.ToDictionary(
            entry => entry.Key,
            entry => entry.Value.Count - GetLinkedPayments(entry.Key, monthStart, monthEnd).Count()
        );
        var assignedRules = new Dictionary<Transaction, RecurringRule>();
        foreach (var candidate in candidates)
        {
            if (
                chargesLeft[candidate.Rule] > 0
                && assignedRules.TryAdd(candidate.Transaction, candidate.Rule)
            )
            {
                chargesLeft[candidate.Rule]--;
            }
        }

        return assignedRules.ToLookup(entry => entry.Value, entry => entry.Key);
    }

    private static bool IsTransactionMatch(
        RecurringRule rule,
        Transaction transaction,
        IStringLocalizer<ResponseStrings> responseLocalizer
    )
    {
        // The account is checked by the caller.
        if (!IsSameCharge(rule, transaction))
        {
            return false;
        }

        return GetPairedOccurrences(
                rule,
                responseLocalizer,
                // Any due date in the transaction's month, however far from it.
                new DateOnly(transaction.Date.Year, transaction.Date.Month, 1),
                new DateOnly(transaction.Date.Year, transaction.Date.Month, 1)
                    .AddMonths(1)
                    .AddDays(-1),
                transaction
            )
            .ContainsKey(transaction);
    }

    private static IReadOnlyDictionary<Transaction, DateOnly> GetPairedOccurrences(
        RecurringRule rule,
        IStringLocalizer<ResponseStrings> responseLocalizer,
        DateOnly? requestedRangeStart = null,
        DateOnly? requestedRangeEnd = null,
        Transaction? additionalTransaction = null
    )
    {
        var transactions = rule
            .Transactions.Where(transaction =>
                transaction.Deleted is null
                && transaction != additionalTransaction
                && IsWithinRange(transaction.Date, requestedRangeStart, requestedRangeEnd)
            )
            .ToList();
        if (additionalTransaction is not null)
        {
            transactions.Add(additionalTransaction);
        }

        return PairTransactionsWithOccurrences(
            rule,
            responseLocalizer,
            transactions,
            requestedRangeStart,
            requestedRangeEnd
        );
    }

    /// <summary>
    /// Pairs each transaction with the rule's nearest occurrence within the date window, leaving
    /// ties unpaired.
    /// </summary>
    private static IReadOnlyDictionary<Transaction, DateOnly> PairTransactionsWithOccurrences(
        RecurringRule rule,
        IStringLocalizer<ResponseStrings> responseLocalizer,
        List<Transaction> transactions,
        DateOnly? requestedRangeStart,
        DateOnly? requestedRangeEnd
    )
    {
        if (transactions.Count == 0)
        {
            return new Dictionary<Transaction, DateOnly>();
        }

        var earliestDate = requestedRangeStart ?? transactions.Min(transaction => transaction.Date);
        var latestDate = requestedRangeEnd ?? transactions.Max(transaction => transaction.Date);
        var occurrenceRangeStart = earliestDate;
        var occurrenceRangeEnd = latestDate;
        var occurrences = RecurringRuleOccurrenceCalculator
            .GetOccurrences(rule, occurrenceRangeStart, occurrenceRangeEnd, responseLocalizer)
            .ToHashSet();
        var remainingTransactions = transactions.ToHashSet();
        var remainingOccurrences = occurrences.ToHashSet();
        var pairs = new List<(Transaction Transaction, DateOnly Occurrence)>();

        // Pair the closest transactions and due dates first, then repeat with what is left.
        while (remainingTransactions.Count > 0 && remainingOccurrences.Count > 0)
        {
            var edges = remainingTransactions
                .SelectMany(transaction =>
                    remainingOccurrences.Select(occurrence =>
                        (
                            Transaction: transaction,
                            Occurrence: occurrence,
                            Distance: Math.Abs(transaction.Date.DayNumber - occurrence.DayNumber)
                        )
                    )
                )
                .ToList();
            if (edges.Count == 0)
            {
                break;
            }

            var nearestDistance = edges.Min(edge => edge.Distance);
            var nearestEdges = edges.Where(edge => edge.Distance == nearestDistance).ToList();
            // Skip ties: if a transaction is equally close to two due dates (or the other way
            // around), picking one would be a guess.
            var transactionCounts = nearestEdges
                .GroupBy(edge => edge.Transaction)
                .ToDictionary(group => group.Key, group => group.Count());
            var occurrenceCounts = nearestEdges
                .GroupBy(edge => edge.Occurrence)
                .ToDictionary(group => group.Key, group => group.Count());
            var unambiguousPairs = nearestEdges.Where(edge =>
                transactionCounts[edge.Transaction] == 1 && occurrenceCounts[edge.Occurrence] == 1
            );
            var pairCount = 0;
            foreach (var edge in unambiguousPairs)
            {
                pairs.Add((edge.Transaction, edge.Occurrence));
                remainingTransactions.Remove(edge.Transaction);
                remainingOccurrences.Remove(edge.Occurrence);
                pairCount++;
            }

            // Only ties are left.
            if (pairCount == 0)
            {
                break;
            }
        }

        return pairs.ToDictionary(pair => pair.Transaction, pair => pair.Occurrence);
    }

    /// <summary>
    /// Keeps the rules that pass the test, unless none do, in which case all are kept.
    /// </summary>
    private static List<RecurringRule> NarrowMatches(
        List<RecurringRule> rules,
        Func<RecurringRule, bool> test
    )
    {
        var narrowed = rules.Where(test).ToList();
        return narrowed.Count > 0 ? narrowed : rules;
    }

    private static bool IsWithinRange(DateOnly date, DateOnly? rangeStart, DateOnly? rangeEnd)
    {
        if (rangeStart is null || rangeEnd is null)
        {
            return true;
        }

        return date >= rangeStart.Value && date <= rangeEnd.Value;
    }

    /// <summary>
    /// The amount to expect: the rule's own or, in Automatic mode, the median of its past payments
    /// once there are at least two. Unlike an average, one unusual payment barely changes a median.
    /// </summary>
    private static decimal GetForecastAmount(RecurringRule rule)
    {
        if (rule.AmountMode == RecurringAmountMode.Fixed || rule.Transactions.Count < 2)
        {
            return rule.Amount;
        }

        var amounts = rule
            .Transactions.Where(transaction => transaction.Deleted is null)
            .Select(transaction => transaction.Amount)
            .OrderBy(amount => amount)
            .ToList();
        if (amounts.Count < 2)
        {
            return rule.Amount;
        }

        var middle = amounts.Count / 2;
        return amounts.Count % 2 == 0
            ? (amounts[middle - 1] + amounts[middle]) / 2
            : amounts[middle];
    }

    private static bool IsAmountWithinTolerance(decimal expected, decimal actual)
    {
        if (expected == 0)
        {
            return actual == 0;
        }

        return Math.Abs(actual - expected) <= Math.Abs(expected) * MatchAmountTolerance;
    }

    /// <summary>
    /// The category and subcategory have to match, plus either the name (the amount may differ,
    /// e.g. a bill that varies) or the exact amount (the name may differ, e.g. a bank that
    /// relabels the same charge from one month to the next).
    /// </summary>
    private static bool IsSameCharge(RecurringRule rule, Transaction transaction) =>
        HasSameCategory(rule, transaction)
        && (
            IsNameMatch(rule.MerchantName, transaction.MerchantName)
            || GetForecastAmount(rule) == transaction.Amount
        );

    private static bool HasSameCategory(RecurringRule rule, Transaction transaction) =>
        AreEqual(rule.Category, transaction.Category)
        && AreEqual(rule.Subcategory, transaction.Subcategory);

    /// <summary>
    /// The same name, or the rule's name found inside the transaction's, ignoring case, spaces
    /// and punctuation: a rule named "ConEd" matches "Fsi*coned Bill Payment 800-752-6633 Ny".
    /// A rule name shorter than three letters or digits has to match in full.
    /// </summary>
    private static bool IsNameMatch(string? ruleName, string? transactionName)
    {
        if (AreEqual(ruleName, transactionName))
        {
            return true;
        }

        var rulePart = Normalize(ruleName);
        return rulePart.Length >= MinimumContainedNameLength
            && Normalize(transactionName).Contains(rulePart, StringComparison.OrdinalIgnoreCase);
    }

    private static bool AreEqual(string? first, string? second) =>
        string.Equals(Normalize(first), Normalize(second), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string? value) =>
        new([.. (value ?? string.Empty).Where(char.IsLetterOrDigit)]);

    private static bool IsExcludedBudgetCategory(string? category) =>
        string.Equals(
            category,
            TransactionCategoriesConstants.TransferCategory,
            StringComparison.OrdinalIgnoreCase
        )
        || string.Equals(
            category,
            TransactionCategoriesConstants.HideFromBudgetsCategory,
            StringComparison.OrdinalIgnoreCase
        );

    private void ValidateCadence(RecurringCadence cadence)
    {
        try
        {
            RecurringCadenceSerializer.Validate(cadence, responseLocalizer);
        }
        catch (RecurringCadenceValidationException)
        {
            throw new BudgetBoardServiceException(
                responseLocalizer["RecurringRuleInvalidCadenceError"]
            );
        }
    }

    private RecurringAmountMode ParseAmountMode(string amountMode)
    {
        if (Enum.TryParse<RecurringAmountMode>(amountMode, true, out var parsed))
        {
            return parsed;
        }

        throw new BudgetBoardServiceException(
            responseLocalizer["RecurringRuleInvalidAmountModeError"]
        );
    }

    private void ValidateRequest(IRecurringRuleRequest request)
    {
        ValidateCadence(request.Cadence);
        ParseAmountMode(request.AmountMode);
        if (request.AccountID == Guid.Empty || request.StartDate == DateOnly.MinValue)
        {
            throw new BudgetBoardServiceException(
                responseLocalizer["RecurringRuleAccountAndStartDateRequiredError"]
            );
        }
        if (request.EndDate.HasValue && request.EndDate.Value < request.StartDate)
        {
            throw new BudgetBoardServiceException(
                responseLocalizer["RecurringRuleEndDateBeforeStartDateError"]
            );
        }
        if (request.Amount == 0)
        {
            throw new BudgetBoardServiceException(
                responseLocalizer["RecurringRuleZeroAmountError"]
            );
        }
    }
}
