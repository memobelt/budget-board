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

public class TransactionService(
    ILogger<ITransactionService> logger,
    UserDataContext userDataContext,
    INowProvider nowProvider,
    IAutomaticTransactionCategorizerService automaticTransactionCategorizerService,
    IStringLocalizer<ResponseStrings> responseLocalizer,
    IStringLocalizer<LogStrings> logLocalizer,
    ITagService tagService,
    IRecurringRuleService recurringRuleService
) : ITransactionService
{
    private const int DefaultLinkCandidateDateWindowDays = 3;
    private const string TransferCategory = "Transfer";

    /// <inheritdoc />
    public async Task CreateTransactionAsync(
        Guid userGuid,
        ITransactionCreateRequest request,
        bool deferSave = false
    )
    {
        var userData = await GetUserWithAccountsAsync(userGuid, [request.AccountID]);
        await CreateTransactionAsync(userData, request, deferSave);
    }

    /// <inheritdoc />
    public async Task CreateTransactionAsync(
        ApplicationUser userData,
        ITransactionCreateRequest request,
        bool deferSave = false
    )
    {
        await CreateTransactionAsync(userData, request, deferSave, null);
    }

    private async Task<Transaction> CreateTransactionAsync(
        ApplicationUser userData,
        ITransactionCreateRequest request,
        bool deferSave,
        Guid? transactionId
    )
    {
        var account = GetAccountByID(userData, request.AccountID);

        var newTransaction = new Transaction
        {
            ID = transactionId ?? Guid.NewGuid(),
            SyncID = request.SyncID,
            Amount = request.Amount,
            Date = request.Date,
            Category = request.Category,
            Subcategory = request.Subcategory,
            MerchantName = request.MerchantName,
            Notes = request.Notes,
            Source = request.Source ?? TransactionSource.Manual,
            AccountID = request.AccountID,
            Account = account,
            Created = nowProvider.UtcNow,
        };

        // Only guess a category when there isn't one, so the user's own choice is never replaced.
        if (string.IsNullOrEmpty(newTransaction.Category))
        {
            await automaticTransactionCategorizerService.AutoCategorizeTransactionAsync(
                userData.Id,
                newTransaction
            );
        }

        userDataContext.Transactions.Add(newTransaction);
        await recurringRuleService.MatchTransactionAsync(userData.Id, newTransaction);

        // Manual accounts need to manually update the balance
        if (account.Source == AccountSource.Manual)
        {
            UpdateBalancesForNewTransaction(account, request);
        }

        if (!deferSave)
        {
            await userDataContext.SaveChangesAsync();
        }

        return newTransaction;

        void UpdateBalancesForNewTransaction(Account account, ITransactionCreateRequest transaction)
        {
            // A balance is the account's total on a date, so it changes from this date onwards.
            CreateBalanceForDateIfNotExists(account, transaction.Date);

            var affectedBalances = account.Balances.Where(b => b.Date >= transaction.Date).ToList();
            foreach (var balance in affectedBalances)
            {
                balance.Amount += transaction.Amount;
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ITransactionResponse>> ReadTransactionsAsync(
        Guid userGuid,
        int? year,
        int? month,
        bool includeHiddenAccounts,
        bool includeHiddenCategory,
        bool includeDeleted,
        bool uncategorizedOnly = false
    )
    {
        await GetUserAsync(userGuid);
        var transactions = QueryTransactions(userGuid);

        if (!includeDeleted)
        {
            transactions = transactions.Where(t => t.Deleted == null);
        }

        if (!includeHiddenAccounts)
        {
            transactions = transactions.Where(t => !t.Account!.HideTransactions);
        }

        if (!includeHiddenCategory)
        {
            transactions = transactions.Where(t =>
                t.Category != TransactionCategoriesConstants.HideFromBudgetsCategory
            );
        }

        if (uncategorizedOnly)
        {
            transactions = transactions.Where(t => string.IsNullOrEmpty(t.Category));
        }

        if (year != null)
        {
            transactions = transactions.Where(t => t.Date.Year == year);
        }
        if (month != null)
        {
            transactions = transactions.Where(t => t.Date.Month == month);
        }

        return ToResponses(
            await transactions
                .OrderByDescending(t => t.Date)
                .ThenBy(t => t.AccountID)
                .ThenBy(t => t.Created)
                .ToListAsync()
        );
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ITransactionResponse>> ReadNewTransactionsAsync(Guid userGuid)
    {
        var newSince = (await GetUserAsync(userGuid)).NewTransactionsSince;

        return ToResponses(
            await QueryTransactions(userGuid)
                .Where(t =>
                    !t.Account!.HideTransactions
                    && t.Deleted == null
                    && t.Source != TransactionSource.Manual
                    && t.Created > newSince
                )
                .OrderByDescending(t => t.Date)
                .ThenByDescending(t => t.Created)
                .ToListAsync()
        );
    }

    /// <inheritdoc />
    public async Task UpdateTransactionsAsync(
        Guid userGuid,
        IEnumerable<ITransactionUpdateRequest> requests,
        bool deferSave = false
    )
    {
        var requestList = requests.ToList();
        var userData = await GetUserWithTransactionsAsync(
            userGuid,
            requestList.Select(request => request.ID)
        );
        var removedTagIds = new HashSet<Guid>();
        foreach (var request in requestList)
        {
            var transaction = GetTransactionByID(userData, request.ID);
            var originalAmount = transaction.Amount;
            var originalDate = transaction.Date;
            var finalAmount = request.Amount ?? originalAmount;
            var finalDate = request.Date ?? originalDate;

            var linkedTransaction = GetLinkedTransaction(transaction);
            // Linked transactions are the two sides of one transfer, so their amounts must stay
            // opposite.
            if (
                linkedTransaction != null
                && request.Amount.HasValue
                && !AreOppositeAmounts(finalAmount, linkedTransaction.Amount)
            )
            {
                throw new BudgetBoardServiceException(
                    responseLocalizer["TransactionLinkedAmountUpdateError"]
                );
            }

            if (request.Amount.HasValue)
            {
                transaction.Amount = finalAmount;
            }
            if (request.Date.HasValue)
            {
                transaction.Date = finalDate;
            }
            // IsSpecified separates "not sent" (keep the value) from "sent as null" (clear it).
            if (request.Category.IsSpecified)
            {
                transaction.Category = request.Category.Value;
            }
            if (request.Subcategory.IsSpecified)
            {
                transaction.Subcategory = request.Subcategory.Value;
            }
            if (request.MerchantName.IsSpecified)
            {
                transaction.MerchantName = request.MerchantName.Value;
            }
            if (request.Notes is not null)
            {
                transaction.Notes = request.Notes;
            }
            if (request.GoalID.IsSpecified)
            {
                transaction.GoalID = GetGoalIDForTransaction(userData, request.GoalID.Value);
            }

            if (request.AddTags is not null || request.RemoveTags is not null)
            {
                removedTagIds.UnionWith(
                    await tagService.ApplyTagChangesAsync(
                        userData.Id,
                        transaction,
                        request.AddTags,
                        request.RemoveTags
                    )
                );
            }

            await recurringRuleService.MatchTransactionAsync(userData.Id, transaction);

            if (transaction.Account!.Source == AccountSource.Manual)
            {
                // Undo the old amount and date, then apply the new ones.
                SubtractAmountFromBalances(transaction, originalAmount, originalDate);
                CreateBalanceForDateIfNotExists(transaction.Account, finalDate);
                AddAmountToBalances(transaction, finalAmount, finalDate);
            }
        }

        await tagService.DeleteOrphanedTagsAsync(userData.Id, removedTagIds);

        if (!deferSave)
        {
            await userDataContext.SaveChangesAsync();
        }
    }

    /// <inheritdoc />
    public async Task DeleteTransactionsAsync(
        Guid userGuid,
        IEnumerable<Guid> transactionIds,
        bool deferSave = false
    )
    {
        var uniqueTransactionIds = transactionIds.Distinct().ToList();
        var userData = await GetUserWithTransactionsAsync(userGuid, uniqueTransactionIds);
        var removedTagIds = new HashSet<Guid>();

        var linksToRemove = new HashSet<TransactionLink>();
        foreach (var transactionId in uniqueTransactionIds)
        {
            var transaction = GetTransactionByID(userData, transactionId);

            var linkedTransactionLink = GetTransactionLink(transaction);
            if (linkedTransactionLink != null)
            {
                linksToRemove.Add(linkedTransactionLink);
            }

            // Only mark it as deleted: it can then be restored, and syncs won't add it again.
            transaction.Deleted = nowProvider.UtcNow;
            transaction.Category = null;
            transaction.Subcategory = null;
            removedTagIds.UnionWith(tagService.RemoveAllTags(transaction));

            if (transaction.Account!.Source == AccountSource.Manual)
            {
                SubtractAmountFromBalances(transaction, transaction.Amount, transaction.Date);
            }
        }

        userDataContext.TransactionLinks.RemoveRange(linksToRemove);

        await tagService.DeleteOrphanedTagsAsync(userData.Id, removedTagIds);

        if (!deferSave)
        {
            await userDataContext.SaveChangesAsync();
        }
    }

    /// <inheritdoc />
    public async Task RestoreTransactionsAsync(
        Guid userGuid,
        IEnumerable<Guid> transactionIds,
        bool deferSave = false
    )
    {
        var uniqueTransactionIds = transactionIds.Distinct().ToList();
        var userData = await GetUserWithTransactionsAsync(userGuid, uniqueTransactionIds);

        foreach (var transactionId in uniqueTransactionIds)
        {
            var transaction = GetTransactionByID(userData, transactionId);

            transaction.Deleted = null;

            if (transaction.Account!.Source == AccountSource.Manual)
            {
                CreateBalanceForDateIfNotExists(transaction.Account, transaction.Date);
                AddAmountToBalances(transaction, transaction.Amount, transaction.Date);
            }
        }

        if (!deferSave)
        {
            await userDataContext.SaveChangesAsync();
        }
    }

    /// <inheritdoc />
    public async Task SplitTransactionAsync(
        Guid userGuid,
        ITransactionSplitRequest transactionSplitRequest
    )
    {
        var userData = await GetUserWithTransactionsAsync(userGuid, [transactionSplitRequest.ID]);
        var transaction = GetTransactionByID(userData, transactionSplitRequest.ID);

        if (GetTransactionLink(transaction) != null)
        {
            throw new BudgetBoardServiceException(responseLocalizer["TransactionLinkedSplitError"]);
        }

        // Compare sizes, because expenses are negative.
        if (Math.Abs(transaction.Amount) <= Math.Abs(transactionSplitRequest.Amount))
        {
            logger.LogError("{LogMessage}", logLocalizer["TransactionSplitInvalidAmountLog"]);
            throw new BudgetBoardServiceException(
                responseLocalizer["TransactionSplitInvalidAmountError"]
            );
        }

        // Don't save yet (deferSave), so the reduced original and the new part are saved together.
        await UpdateTransactionsAsync(
            userGuid,
            new TransactionUpdateRequest[]
            {
                new()
                {
                    ID = transaction.ID,
                    Amount = transaction.Amount - transactionSplitRequest.Amount,
                },
            },
            true
        );

        await CreateTransactionAsync(
            userGuid,
            new TransactionCreateRequest
            {
                SyncID = transaction.SyncID,
                Amount = transactionSplitRequest.Amount,
                Date = transaction.Date,
                Category = transactionSplitRequest.Category,
                Subcategory = transactionSplitRequest.Subcategory,
                MerchantName = transaction.MerchantName,
                Source = transaction.Source,
                AccountID = transaction.AccountID,
            },
            true
        );

        await userDataContext.SaveChangesAsync();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ITransactionResponse>> ReadTransactionLinkCandidatesAsync(
        Guid userGuid,
        Guid transactionID,
        int dateWindowDays = DefaultLinkCandidateDateWindowDays
    )
    {
        var userData = await GetUserWithTransactionsAsync(userGuid, [transactionID]);
        var transaction = GetTransactionByID(userData, transactionID);

        if (transaction.Deleted != null || transaction.Account?.Deleted != null)
        {
            throw new BudgetBoardServiceException(responseLocalizer["TransactionLinkDeletedError"]);
        }

        if (await HasTransactionLinkAsync(transaction.ID))
        {
            throw new BudgetBoardServiceException(
                responseLocalizer["TransactionAlreadyLinkedError"]
            );
        }

        if (transaction.Amount == 0)
        {
            return [];
        }

        // Look for the other side of a transfer: the opposite amount, in another account, at around
        // the same date.
        var boundedDateWindow = Math.Clamp(dateWindowDays, 0, 365);
        var earliestDate = transaction.Date.AddDays(-boundedDateWindow);
        var latestDate = transaction.Date.AddDays(boundedDateWindow);
        var candidates = await QueryTransactions(userGuid)
            .Where(candidate =>
                candidate.Deleted == null
                && candidate.Account!.Deleted == null
                && candidate.AccountID != transaction.AccountID
                && candidate.Amount == -transaction.Amount
                && candidate.Date >= earliestDate
                && candidate.Date <= latestDate
                && candidate.SourceTransactionLink == null
                && candidate.TargetTransactionLink == null
            )
            .ToListAsync();

        return ToResponses(
            candidates
                .OrderBy(candidate =>
                    Math.Abs(candidate.Date.DayNumber - transaction.Date.DayNumber)
                )
                .ThenBy(candidate => candidate.Account!.Name)
                .ThenBy(candidate => candidate.MerchantName)
                .ThenBy(candidate => candidate.ID)
        );
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ITransactionResponse>> LinkTransactionsAsync(
        Guid userGuid,
        ITransactionLinkRequest request
    )
    {
        var userData = await GetUserWithTransactionsAsync(
            userGuid,
            [request.TransactionID, request.LinkedTransactionID]
        );
        var sourceTransaction = GetTransactionByID(userData, request.TransactionID);
        var targetTransaction = GetTransactionByID(userData, request.LinkedTransactionID);

        if (sourceTransaction.ID == targetTransaction.ID)
        {
            throw new BudgetBoardServiceException(
                responseLocalizer["TransactionLinkSameTransactionError"]
            );
        }

        if (
            sourceTransaction.Deleted != null
            || targetTransaction.Deleted != null
            || sourceTransaction.Account?.Deleted != null
            || targetTransaction.Account?.Deleted != null
        )
        {
            throw new BudgetBoardServiceException(responseLocalizer["TransactionLinkDeletedError"]);
        }

        if (sourceTransaction.AccountID == targetTransaction.AccountID)
        {
            throw new BudgetBoardServiceException(
                responseLocalizer["TransactionLinkSameAccountError"]
            );
        }

        if (!AreOppositeAmounts(sourceTransaction.Amount, targetTransaction.Amount))
        {
            throw new BudgetBoardServiceException(responseLocalizer["TransactionLinkAmountsError"]);
        }

        if (
            await HasTransactionLinkAsync(sourceTransaction.ID)
            || await HasTransactionLinkAsync(targetTransaction.ID)
        )
        {
            throw new BudgetBoardServiceException(
                responseLocalizer["TransactionAlreadyLinkedError"]
            );
        }

        sourceTransaction.Category = TransferCategory;
        sourceTransaction.Subcategory = NormalizeTransferSubcategory(
            userData,
            sourceTransaction.Subcategory
        );
        targetTransaction.Category = TransferCategory;
        targetTransaction.Subcategory = NormalizeTransferSubcategory(
            userData,
            targetTransaction.Subcategory
        );

        // Banks can post the two sides on different days, so give both the earlier date.
        var linkDate =
            sourceTransaction.Date <= targetTransaction.Date
                ? sourceTransaction.Date
                : targetTransaction.Date;
        UpdateBalanceForDateChange(sourceTransaction, linkDate);
        UpdateBalanceForDateChange(targetTransaction, linkDate);
        sourceTransaction.Date = linkDate;
        targetTransaction.Date = linkDate;

        var link = new TransactionLink
        {
            SourceTransactionID = sourceTransaction.ID,
            SourceTransaction = sourceTransaction,
            TargetTransactionID = targetTransaction.ID,
            TargetTransaction = targetTransaction,
        };
        sourceTransaction.SourceTransactionLink = link;
        targetTransaction.TargetTransactionLink = link;
        userDataContext.TransactionLinks.Add(link);
        try
        {
            await userDataContext.SaveChangesAsync();
        }
        catch (DbUpdateException exception)
        {
            // Another request linked one of these first, and the unique indexes rejected this one.
            throw new BudgetBoardServiceException(
                responseLocalizer["TransactionAlreadyLinkedError"],
                exception
            );
        }

        return
        [
            new TransactionResponse(sourceTransaction),
            new TransactionResponse(targetTransaction),
        ];

        void UpdateBalanceForDateChange(Transaction transaction, DateOnly finalDate)
        {
            if (
                transaction.Date == finalDate
                || transaction.Account!.Source != AccountSource.Manual
            )
            {
                return;
            }

            SubtractAmountFromBalances(transaction, transaction.Amount, transaction.Date);
            CreateBalanceForDateIfNotExists(transaction.Account, finalDate);
            AddAmountToBalances(transaction, transaction.Amount, finalDate);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ITransactionResponse>> UnlinkTransactionAsync(
        Guid userGuid,
        Guid transactionID
    )
    {
        var userData = await GetUserWithTransactionsAsync(userGuid, [transactionID]);
        var transaction = GetTransactionByID(userData, transactionID);
        var link =
            await userDataContext
                .TransactionLinks.AsNoTracking()
                .Where(link =>
                    link.SourceTransactionID == transactionID
                    || link.TargetTransactionID == transactionID
                )
                .Select(link => new { link.SourceTransactionID, link.TargetTransactionID })
                .FirstOrDefaultAsync()
            ?? throw new BudgetBoardServiceException(
                responseLocalizer["TransactionNotLinkedError"]
            );
        userData = await GetUserWithTransactionsAsync(
            userGuid,
            [link.SourceTransactionID, link.TargetTransactionID]
        );
        var linkedTransaction = GetTransactionByID(
            userData,
            link.SourceTransactionID == transactionID
                ? link.TargetTransactionID
                : link.SourceTransactionID
        );

        // The in-memory database used in tests doesn't support ExecuteDeleteAsync.
        if (userDataContext.Database.IsRelational())
        {
            await userDataContext
                .TransactionLinks.Where(transactionLink =>
                    transactionLink.SourceTransactionID == transactionID
                    || transactionLink.TargetTransactionID == transactionID
                )
                .ExecuteDeleteAsync();
        }
        else
        {
            var trackedLinks = await userDataContext
                .TransactionLinks.Where(transactionLink =>
                    transactionLink.SourceTransactionID == transactionID
                    || transactionLink.TargetTransactionID == transactionID
                )
                .ToListAsync();
            userDataContext.TransactionLinks.RemoveRange(trackedLinks);
            await userDataContext.SaveChangesAsync();
        }

        transaction.SourceTransactionLink = null;
        transaction.TargetTransactionLink = null;
        linkedTransaction.SourceTransactionLink = null;
        linkedTransaction.TargetTransactionLink = null;

        // The link is already gone from the database, so stop tracking it. Otherwise a later save
        // would try to delete it again.
        foreach (var entry in userDataContext.ChangeTracker.Entries<TransactionLink>())
        {
            entry.State = EntityState.Detached;
        }

        return [new TransactionResponse(transaction), new TransactionResponse(linkedTransaction)];
    }

    /// <inheritdoc />
    public async Task ImportTransactionsAsync(Guid userGuid, ITransactionImportRequest request)
    {
        var userData = await GetUserWithAccountsAsync(
            userGuid,
            request.AccountNameToIDMap.Select(a => a.AccountID)
        );
        var allCategories = TransactionCategoriesHelpers.GetAllTransactionCategories(userData);
        var importedIds = request
            .Transactions.Select(transaction => transaction.ID)
            .OfType<Guid>()
            .ToList();
        var transactionIds = await userDataContext
            .Transactions.Where(transaction =>
                transaction.Account!.UserID == userGuid && importedIds.Contains(transaction.ID)
            )
            .Select(transaction => transaction.ID)
            .ToHashSetAsync();

        foreach (var transaction in request.Transactions)
        {
            // Skip rows that an earlier run of the same import job already added.
            if (transaction.ID is Guid transactionID && !transactionIds.Add(transactionID))
            {
                continue;
            }

            var accountId = request
                .AccountNameToIDMap.FirstOrDefault(a =>
                    a.AccountName.Equals(
                        transaction.Account,
                        StringComparison.InvariantCultureIgnoreCase
                    )
                )
                ?.AccountID;
            var account = GetAccountByID(userData, accountId ?? Guid.Empty);

            var newTransaction = new TransactionCreateRequest
            {
                SyncID = string.Empty,
                Amount = transaction.Amount ?? 0,
                Date = transaction.Date ?? nowProvider.Today,
                MerchantName = transaction.MerchantName,
                Notes = transaction.Notes ?? string.Empty,
                Source = TransactionSource.Manual,
                AccountID = account.ID,
            };

            var matchedCategory = allCategories.FirstOrDefault(c =>
                c.Value.Equals(transaction.Category, StringComparison.InvariantCultureIgnoreCase)
            );
            string coercedCategoryValue = matchedCategory?.Value ?? string.Empty;

            (newTransaction.Category, newTransaction.Subcategory) =
                TransactionCategoriesHelpers.GetFullCategory(coercedCategoryValue, allCategories);

            var createdTransaction = await CreateTransactionAsync(
                userData,
                newTransaction,
                true,
                transaction.ID
            );

            var tags = GetImportedTags(transaction.Tags);
            if (tags.Count > 0)
            {
                await tagService.ApplyTagChangesAsync(userData.Id, createdTransaction, tags, null);
            }
        }

        await userDataContext.SaveChangesAsync();
    }

    /// <summary>
    /// Cleans up tags from an imported file so one odd value can't fail the import: blank tags
    /// are dropped and over-long ones are cut to the maximum length.
    /// </summary>
    private static List<string> GetImportedTags(IEnumerable<string>? tags) =>
        tags == null
            ? []
            : tags.Select(tag => tag?.Trim() ?? string.Empty)
                .Select(tag =>
                    tag.Length > Tag.MaxValueLength ? tag[..Tag.MaxValueLength].Trim() : tag
                )
                .Where(tag => tag.Length > 0)
                .ToList();

    /// <summary>
    /// The user's transactions with everything a <see cref="TransactionResponse"/> shows.
    /// </summary>
    private IQueryable<Transaction> QueryTransactions(Guid userGuid) =>
        userDataContext
            .Transactions.AsNoTracking()
            .Include(t => t.Account)
            .Include(t => t.TransactionTags)
                .ThenInclude(transactionTag => transactionTag.Tag)
            .Include(t => t.SourceTransactionLink!.TargetTransaction!.Account)
            .Include(t => t.TargetTransactionLink!.SourceTransaction!.Account)
            .AsSplitQuery()
            .Where(t => t.Account!.UserID == userGuid);

    private static List<ITransactionResponse> ToResponses(IEnumerable<Transaction> transactions) =>
        [.. transactions.Select(t => new TransactionResponse(t))];

    private Task<ApplicationUser> GetUserAsync(
        Guid id,
        Func<IQueryable<ApplicationUser>, IQueryable<ApplicationUser>>? includeQuery = null
    ) =>
        UserDataServiceHelper.GetCurrentUserAsync(
            userDataContext,
            logger,
            logLocalizer,
            responseLocalizer,
            id,
            includeQuery ?? (users => users)
        );

    /// <summary>
    /// Loads the user with only the given accounts, for adding transactions to them. Balances are
    /// only adjusted for manual accounts, so only those are loaded.
    /// </summary>
    private Task<ApplicationUser> GetUserWithAccountsAsync(Guid id, IEnumerable<Guid> accountIDs)
    {
        var ids = accountIDs.Distinct().ToList();
        return GetUserAsync(
            id,
            users =>
                users
                    .Include(u => u.Accounts.Where(a => ids.Contains(a.ID)))
                    .ThenInclude(a =>
                        a.Balances.Where(b => b.Account!.Source == AccountSource.Manual)
                    )
                    .Include(u => u.UserSettings)
                    .Include(u => u.TransactionCategories)
        );
    }

    /// <summary>
    /// Loads the user with only the given transactions, their accounts and the transactions they
    /// are linked to, because loading the whole history takes far longer than the change itself.
    /// </summary>
    private Task<ApplicationUser> GetUserWithTransactionsAsync(
        Guid id,
        IEnumerable<Guid> transactionIDs
    )
    {
        var ids = transactionIDs.Distinct().ToList();
        return GetUserAsync(
            id,
            users =>
                users
                    .Include(u =>
                        u.Accounts.Where(a => a.Transactions.Any(t => ids.Contains(t.ID)))
                    )
                    .ThenInclude(a => a.Transactions.Where(t => ids.Contains(t.ID)))
                    .ThenInclude(t => t.TransactionTags)
                    .ThenInclude(transactionTag => transactionTag.Tag)
                    // Each Include follows one path, so every branch starts again from the
                    // accounts. The filters above still apply.
                    .Include(u => u.Accounts)
                    .ThenInclude(a => a.Transactions)
                    .ThenInclude(t => t.SourceTransactionLink)
                    .ThenInclude(link => link!.TargetTransaction)
                    .ThenInclude(transaction => transaction!.Account)
                    .Include(u => u.Accounts)
                    .ThenInclude(a => a.Transactions)
                    .ThenInclude(t => t.TargetTransactionLink)
                    .ThenInclude(link => link!.SourceTransaction)
                    .ThenInclude(transaction => transaction!.Account)
                    .Include(u => u.Accounts)
                    .ThenInclude(a =>
                        a.Balances.Where(b => b.Account!.Source == AccountSource.Manual)
                    )
                    .Include(u => u.TransactionCategories)
                    .Include(u => u.Goals)
        );
    }

    /// <summary>
    /// Validates that a transaction can count towards the given goal.
    /// Only the user's own manual goals (goals not linked to accounts) can have transactions.
    /// </summary>
    private Guid? GetGoalIDForTransaction(ApplicationUser userData, Guid? goalID)
    {
        if (goalID is not Guid id)
        {
            return null;
        }

        var goal = userData.Goals.FirstOrDefault(g => g.ID == id);
        if (goal == null)
        {
            logger.LogError("{LogMessage}", logLocalizer["GoalNotFoundLog"]);
            throw new BudgetBoardServiceException(responseLocalizer["GoalNotFoundError"]);
        }

        if (!goal.IsManual)
        {
            logger.LogError("{LogMessage}", logLocalizer["TransactionGoalNotManualLog"]);
            throw new BudgetBoardServiceException(
                responseLocalizer["TransactionGoalNotManualError"]
            );
        }

        return goal.ID;
    }

    private Transaction GetTransactionByID(ApplicationUser userData, Guid transactionID)
    {
        var transaction = userData
            .Accounts.SelectMany(a => a.Transactions)
            .FirstOrDefault(t => t.ID == transactionID);
        if (transaction == null)
        {
            logger.LogError("{LogMessage}", logLocalizer["TransactionNotFoundLog"]);
            throw new BudgetBoardServiceException(responseLocalizer["TransactionNotFoundError"]);
        }
        return transaction;
    }

    private Account GetAccountByID(ApplicationUser userData, Guid accountID)
    {
        var account = userData.Accounts.FirstOrDefault(a => a.ID == accountID);
        if (account == null)
        {
            logger.LogError("{LogMessage}", logLocalizer["TransactionAccountNotFoundLog"]);
            throw new BudgetBoardServiceException(
                responseLocalizer["TransactionAccountNotFoundError"]
            );
        }

        return account;
    }

    private static TransactionLink? GetTransactionLink(Transaction transaction)
    {
        return transaction.SourceTransactionLink ?? transaction.TargetTransactionLink;
    }

    /// <summary>
    /// The other side of the transfer, whichever side this transaction is.
    /// </summary>
    private static Transaction? GetLinkedTransaction(Transaction transaction)
    {
        return transaction.SourceTransactionLink?.TargetTransaction
            ?? transaction.TargetTransactionLink?.SourceTransaction;
    }

    private Task<bool> HasTransactionLinkAsync(Guid transactionID)
    {
        return userDataContext.TransactionLinks.AnyAsync(link =>
            link.SourceTransactionID == transactionID || link.TargetTransactionID == transactionID
        );
    }

    private static bool AreOppositeAmounts(decimal firstAmount, decimal secondAmount)
    {
        return firstAmount != 0 && firstAmount == -secondAmount;
    }

    private static string? NormalizeTransferSubcategory(
        ApplicationUser userData,
        string? subcategory
    )
    {
        if (string.IsNullOrWhiteSpace(subcategory))
        {
            return null;
        }

        var isValidTransferSubcategory =
            TransactionCategoriesConstants.DefaultTransactionCategories.Any(category =>
                category.Parent.Equals(TransferCategory, StringComparison.OrdinalIgnoreCase)
                && category.Value.Equals(subcategory, StringComparison.OrdinalIgnoreCase)
            )
            || userData.TransactionCategories.Any(category =>
                category.Parent.Equals(TransferCategory, StringComparison.OrdinalIgnoreCase)
                && category.Value.Equals(subcategory, StringComparison.OrdinalIgnoreCase)
            );
        return isValidTransferSubcategory ? subcategory : null;
    }

    private static void SubtractAmountFromBalances(
        Transaction transaction,
        decimal amount,
        DateOnly date
    )
    {
        var balancesAfterDate = transaction.Account!.Balances.Where(b => b.Date >= date);
        balancesAfterDate.ToList().ForEach(balance => balance.Amount -= amount);
    }

    private static void AddAmountToBalances(Transaction transaction, decimal amount, DateOnly date)
    {
        var balancesAfterDate = transaction.Account!.Balances.Where(b => b.Date >= date);
        balancesAfterDate.ToList().ForEach(balance => balance.Amount += amount);
    }

    /// <summary>
    /// Makes sure the account has a balance on the date, copying the last one before it. The caller
    /// then adds the transaction's amount.
    /// </summary>
    private void CreateBalanceForDateIfNotExists(Account account, DateOnly date)
    {
        var existingBalance = account.Balances.FirstOrDefault(b => b.Date == date);
        if (existingBalance == null)
        {
            var precedingBalance = account
                .Balances.Where(b => b.Date < date)
                .OrderByDescending(b => b.Date)
                .FirstOrDefault();

            var newBalance = new Balance
            {
                Amount = precedingBalance?.Amount ?? 0,
                Date = date,
                AccountID = account.ID,
            };

            // EF also adds it to account.Balances, because the account is already being tracked.
            userDataContext.Balances.Add(newBalance);
        }
    }
}
