using System.Globalization;
using System.Text.Json;
using BudgetBoard.Database.Data;
using BudgetBoard.Database.Models;
using BudgetBoard.Service.Helpers;
using BudgetBoard.Service.Models;
using BudgetBoard.Service.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;

namespace BudgetBoard.Service.Interfaces;

/// <inheritdoc />
public class LunchFlowService(
    IHttpClientFactory clientFactory,
    UserDataContext userDataContext,
    ILogger<ILunchFlowService> logger,
    INowProvider nowProvider,
    IAccountService accountService,
    ITransactionService transactionService,
    IBalanceService balanceService,
    ILunchFlowAccountService lunchFlowAccountService,
    IStringLocalizer<ResponseStrings> responseLocalizer,
    IStringLocalizer<LogStrings> logLocalizer
) : ILunchFlowService
{
    const string LunchFlowBaseUrl = "https://www.lunchflow.app/api/v1";
    const string LunchFlowAccountsEndpoint = "/accounts";
    const string LunchFlowTransactionsEndpoint = "/transactions";
    const string LunchFlowBalancesEndpoint = "/balance";

    private static readonly JsonSerializerOptions s_readOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    /// <inheritdoc />
    public async Task ConfigureApiKeyAsync(Guid userGuid, string apiKey)
    {
        if (string.IsNullOrEmpty(apiKey))
        {
            logger.LogError("{LogMessage}", logLocalizer["LunchFlowApiKeyMissingErrorLog"]);
            throw new BudgetBoardServiceException(responseLocalizer["LunchFlowApiKeyMissingError"]);
        }

        var userData = await GetCurrentUserAsync(userGuid);

        var requestUrl = LunchFlowBaseUrl + LunchFlowAccountsEndpoint;
        var response = await SendQuery(requestUrl, apiKey);

        if (!response.IsSuccessStatusCode)
        {
            logger.LogError(
                "{LogMessage}",
                logLocalizer["LunchFlowApiKeyConfigurationErrorLog", response.StatusCode]
            );
            throw new BudgetBoardServiceException(
                responseLocalizer["LunchFlowApiKeyConfigurationError", response.StatusCode]
            );
        }

        userData.LunchFlowApiKey = apiKey;

        userDataContext.ApplicationUsers.Update(userData);
        await userDataContext.SaveChangesAsync();

        await RefreshAccountsAsync(userData.Id);
    }

    /// <inheritdoc />
    public async Task RemoveApiKeyAsync(Guid userGuid)
    {
        var userData = await GetCurrentUserAsync(userGuid);

        userData.LunchFlowApiKey = string.Empty;

        userDataContext.Update(userData);
        await userDataContext.SaveChangesAsync();

        await RemoveLunchFlowDataAsync(userGuid);
    }

    /// <inheritdoc />
    public async Task<IList<string>> RefreshAccountsAsync(Guid userGuid)
    {
        var errors = new List<string>();
        var userData = await GetCurrentUserAsync(userGuid);

        if (string.IsNullOrEmpty(userData.LunchFlowApiKey))
        {
            logger.LogError("{LogMessage}", logLocalizer["LunchFlowApiKeyMissingErrorLog"]);
            errors.Add(responseLocalizer["LunchFlowApiKeyMissingError"]);
            return errors;
        }

        var lunchFlowData = await GetLunchFlowAccountsDataAsync(userData.LunchFlowApiKey);
        if (lunchFlowData == null)
        {
            logger.LogError("{LogMessage}", logLocalizer["LunchFlowAccountDataRetrievalErrorLog"]);
            errors.Add(responseLocalizer["LunchFlowAccountDataRetrievalError"]);
            return errors;
        }

        errors.AddRange(await RefreshLunchFlowAccountsAsync(userData, lunchFlowData.Accounts));
        return errors;
    }

    /// <inheritdoc />
    public async Task<IList<string>> SyncTransactionHistoryAsync(Guid userGuid)
    {
        var errors = new List<string>();
        var accountsWithSyncedTransactions = new HashSet<Guid>();

        errors.AddRange(await SyncTransactionsAsync(userGuid, accountsWithSyncedTransactions));
        errors.AddRange(await SyncBalancesAsync(userGuid, accountsWithSyncedTransactions));

        return errors;
    }

    private async Task<ApplicationUser> GetCurrentUserAsync(Guid id)
    {
        return await UserDataServiceHelper.GetCurrentUserAsync(
            userDataContext,
            logger,
            logLocalizer,
            responseLocalizer,
            id,
            users =>
                users
                    .Include(u => u.Accounts)
                    .ThenInclude(a => a.Transactions)
                    .Include(u => u.Accounts)
                    .ThenInclude(a => a.Balances)
                    .Include(u => u.Institutions)
                    .Include(u => u.LunchFlowAccounts)
                    .ThenInclude(a => a.LinkedAccount)
        );
    }

    private async Task<List<string>> RemoveLunchFlowDataAsync(Guid userGuid)
    {
        List<string> errors = [];
        var userData = await GetCurrentUserAsync(userGuid);

        foreach (var lunchFlowAccount in userData.LunchFlowAccounts.ToList())
        {
            var linkedAccount = userData.Accounts.SingleOrDefault(a =>
                a.ID == lunchFlowAccount.LinkedAccountId
            );
            if (linkedAccount != null)
            {
                await accountService.UpdateAccountAsync(
                    userData.Id,
                    new AccountUpdateRequest
                    {
                        ID = linkedAccount.ID,
                        Source = AccountSource.Manual,
                    }
                );
            }

            await lunchFlowAccountService.DeleteLunchFlowAccountAsync(
                userData.Id,
                lunchFlowAccount.ID
            );
        }

        return errors;
    }

    private async Task<HttpResponseMessage> SendQuery(string uri, string apiKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Add("x-api-key", apiKey);

        var client = clientFactory.CreateClient();
        return await client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> QueryLunchFlowAccountDataAsync(string apiKey)
    {
        var requestUrl = LunchFlowBaseUrl + LunchFlowAccountsEndpoint;
        return await SendQuery(requestUrl, apiKey);
    }

    private async Task<ILunchFlowAccountsData?> GetLunchFlowAccountsDataAsync(string apiKey)
    {
        var response = await QueryLunchFlowAccountDataAsync(apiKey);
        var jsonString = await response.Content.ReadAsStringAsync();

        try
        {
            return JsonSerializer.Deserialize<LunchFlowAccountsData>(jsonString, s_readOptions);
        }
        catch (JsonException jex)
        {
            logger.LogError(
                jex,
                "{LogMessage}",
                logLocalizer["LunchFlowDeserializationErrorLog", jex.Message]
            );
            return null;
        }
    }

    private async Task<List<string>> RefreshLunchFlowAccountsAsync(
        ApplicationUser userData,
        IEnumerable<ILunchFlowAccountData> lunchFlowAccounts
    )
    {
        List<string> errors = [];

        foreach (var lunchFlowAccount in lunchFlowAccounts)
        {
            var existingAccount = userData.LunchFlowAccounts.FirstOrDefault(a =>
                a.SyncID == lunchFlowAccount.ID
            );

            var lunchFlowAccountBalancesData = await GetLunchFlowBalancesDataAsync(
                userData.LunchFlowApiKey,
                lunchFlowAccount.ID
            );
            if (
                lunchFlowAccountBalancesData == null
                || lunchFlowAccountBalancesData.Balance == null
            )
            {
                logger.LogError(
                    "{LogMessage}",
                    logLocalizer["LunchFlowBalanceDataRetrievalErrorLog", lunchFlowAccount.ID]
                );
                errors.Add(
                    responseLocalizer["LunchFlowBalanceDataRetrievalError", lunchFlowAccount.ID]
                );
                continue;
            }

            if (existingAccount == null)
            {
                await lunchFlowAccountService.CreateLunchFlowAccountAsync(
                    userData.Id,
                    new LunchFlowAccountCreateRequest
                    {
                        SyncID = lunchFlowAccount.ID,
                        Name = lunchFlowAccount.Name,
                        InstitutionName = lunchFlowAccount.InstitutionName,
                        InstitutionLogo = lunchFlowAccount.InstitutionLogo,
                        Provider = lunchFlowAccount.Provider,
                        Currency = lunchFlowAccount.Currency,
                        Status = lunchFlowAccount.Status,
                        Balance = lunchFlowAccountBalancesData.Balance.Amount,
                        BalanceDate = (int)((DateTimeOffset)nowProvider.UtcNow).ToUnixTimeSeconds(),
                    }
                );
            }
            else
            {
                await lunchFlowAccountService.UpdateLunchFlowAccountAsync(
                    userData.Id,
                    new LunchFlowAccountUpdateRequest
                    {
                        ID = existingAccount.ID,
                        Name = lunchFlowAccount.Name,
                        InstitutionName = lunchFlowAccount.InstitutionName,
                        InstitutionLogo = lunchFlowAccount.InstitutionLogo,
                        Provider = lunchFlowAccount.Provider,
                        Currency = lunchFlowAccount.Currency,
                        Status = lunchFlowAccount.Status,
                        Balance = lunchFlowAccountBalancesData.Balance.Amount,
                        BalanceDate = nowProvider.UtcNow,
                        LastSync = existingAccount.LastSync,
                    }
                );
            }
        }

        return errors;
    }

    private async Task<HttpResponseMessage> QueryLunchFlowTransactionDataAsync(
        string apiKey,
        string accountId
    )
    {
        var requestUrl =
            LunchFlowBaseUrl
            + LunchFlowAccountsEndpoint
            + $"/{accountId}"
            + LunchFlowTransactionsEndpoint;
        return await SendQuery(requestUrl, apiKey);
    }

    private async Task<ILunchFlowTransactionsData?> GetLunchFlowTransactionsDataAsync(
        string apiKey,
        string accountId
    )
    {
        var response = await QueryLunchFlowTransactionDataAsync(apiKey, accountId);
        var jsonString = await response.Content.ReadAsStringAsync();

        try
        {
            return JsonSerializer.Deserialize<LunchFlowTransactionsData>(jsonString, s_readOptions);
        }
        catch (JsonException jex)
        {
            logger.LogError(
                jex,
                "{LogMessage}",
                logLocalizer["LunchFlowDeserializationErrorLog", jex.Message]
            );
            return null;
        }
    }

    /// <summary>
    /// Syncs the transactions of every linked account, adding the LunchFlow accounts that finish
    /// without errors to <paramref name="syncedAccountIds"/>.
    /// </summary>
    private async Task<IList<string>> SyncTransactionsAsync(
        Guid userGuid,
        HashSet<Guid> syncedAccountIds
    )
    {
        var errors = new List<string>();
        var userData = await GetCurrentUserAsync(userGuid);

        if (string.IsNullOrEmpty(userData.LunchFlowApiKey))
        {
            logger.LogError("{LogMessage}", logLocalizer["LunchFlowApiKeyMissingErrorLog"]);
            errors.Add(responseLocalizer["LunchFlowApiKeyMissingError"]);
            return errors;
        }

        var lunchFlowAccounts = userData.LunchFlowAccounts.Where(a => a.LinkedAccountId != null);
        foreach (var lunchFlowAccount in lunchFlowAccounts)
        {
            try
            {
                var lunchFlowTransactionsData = await GetLunchFlowTransactionsDataAsync(
                    userData.LunchFlowApiKey,
                    lunchFlowAccount.SyncID
                );
                if (lunchFlowTransactionsData == null)
                {
                    logger.LogError(
                        "{LogMessage}",
                        logLocalizer[
                            "LunchFlowTransactionDataRetrievalErrorLog",
                            lunchFlowAccount.SyncID
                        ]
                    );
                    errors.Add(
                        responseLocalizer[
                            "LunchFlowTransactionDataRetrievalError",
                            lunchFlowAccount.SyncID
                        ]
                    );
                    continue;
                }

                var userAccount = userData.Accounts.FirstOrDefault(a =>
                    a.ID == lunchFlowAccount.LinkedAccountId!.Value
                );
                if (userAccount == null)
                {
                    logger.LogError(
                        "{LogMessage}",
                        logLocalizer[
                            "LunchFlowLinkedAccountNotFoundForSyncErrorLog",
                            lunchFlowAccount.SyncID
                        ]
                    );
                    errors.Add(
                        responseLocalizer[
                            "LunchFlowLinkedAccountNotFoundForSyncError",
                            lunchFlowAccount.SyncID
                        ]
                    );
                    continue;
                }

                List<Transaction> userTransactions =
                [
                    .. userAccount.Transactions.OrderByDescending(t => t.Date),
                ];

                var receivedCount = lunchFlowTransactionsData.Transactions.Count();
                var createdCount = 0;
                var existingCount = 0;
                var matchedCount = 0;
                var skippedCount = 0;
                var accountName = userAccount.Name;

                void LogTransaction(
                    ILunchFlowTransactionData transaction,
                    string status,
                    decimal? savedAmount
                ) =>
                    logger.LogTransactionSync(
                        logLocalizer[
                            "LunchFlowTransactionSyncedLog",
                            status,
                            accountName,
                            transaction.Date,
                            transaction.Merchant ?? transaction.Description ?? string.Empty,
                            transaction.Amount.ToString(CultureInfo.InvariantCulture),
                            savedAmount?.ToString(CultureInfo.InvariantCulture) ?? "-",
                            transaction.IsPending?.ToString() ?? "unknown",
                            transaction.ID
                        ]
                    );

                foreach (var transaction in lunchFlowTransactionsData.Transactions)
                {
                    // SyncStartDate allows the user to specify a date from which to start syncing transactions.
                    // If it is unset, all transactions will be synced.
                    if (
                        lunchFlowAccount.SyncStartDate.HasValue
                        && DateOnly.Parse(transaction.Date) < lunchFlowAccount.SyncStartDate.Value
                    )
                    {
                        skippedCount++;
                        LogTransaction(transaction, "skipped (before sync start date)", null);
                        continue;
                    }

                    var existingTransaction = userTransactions.FirstOrDefault(t =>
                        t.SyncID != null && t.SyncID == transaction.ID
                    );
                    if (existingTransaction != null)
                    {
                        existingCount++;
                        LogTransaction(transaction, "already synced", existingTransaction.Amount);
                        continue;
                    }

                    // If the user already entered this transaction by hand, link it instead of adding a duplicate.
                    var manualMatch = ManualTransactionMatcher.FindMatch(
                        userTransactions,
                        transaction.Amount,
                        DateOnly.Parse(transaction.Date)
                    );
                    if (manualMatch != null)
                    {
                        ManualTransactionMatcher.Link(
                            manualMatch,
                            transaction.ID,
                            TransactionSource.LunchFlow,
                            transaction.Merchant
                        );
                        matchedCount++;
                        LogTransaction(transaction, "linked to manual entry", manualMatch.Amount);
                        continue;
                    }

                    await transactionService.CreateTransactionAsync(
                        userData.Id,
                        new TransactionCreateRequest
                        {
                            AccountID = userAccount.ID,
                            SyncID = transaction.ID,
                            Amount = transaction.Amount,
                            Date = DateOnly.Parse(transaction.Date),
                            MerchantName = transaction.Merchant,
                            Source = TransactionSource.LunchFlow,
                        }
                    );
                    createdCount++;
                    LogTransaction(transaction, "new", transaction.Amount);
                }

                if (matchedCount > 0)
                {
                    await userDataContext.SaveChangesAsync();
                }

                logger.LogTransactionSync(
                    logLocalizer[
                        "LunchFlowTransactionSyncSummaryLog",
                        userAccount.Name,
                        receivedCount,
                        createdCount,
                        existingCount + matchedCount,
                        skippedCount
                    ]
                );
                syncedAccountIds.Add(lunchFlowAccount.ID);
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex,
                    "{LogMessage}",
                    logLocalizer[
                        "LunchFlowAccountSyncExceptionLog",
                        lunchFlowAccount.SyncID,
                        ex.Message
                    ]
                );
                errors.Add(
                    responseLocalizer["LunchFlowAccountSyncException", lunchFlowAccount.SyncID]
                );
            }
        }

        return errors;
    }

    private async Task<HttpResponseMessage> QueryLunchFlowBalanceDataAsync(
        string apiKey,
        string accountId
    )
    {
        var requestUrl =
            LunchFlowBaseUrl
            + LunchFlowAccountsEndpoint
            + $"/{accountId}"
            + LunchFlowBalancesEndpoint;
        return await SendQuery(requestUrl, apiKey);
    }

    private async Task<ILunchFlowBalancesData?> GetLunchFlowBalancesDataAsync(
        string apiKey,
        string accountId
    )
    {
        var response = await QueryLunchFlowBalanceDataAsync(apiKey, accountId);
        var jsonString = await response.Content.ReadAsStringAsync();

        try
        {
            return JsonSerializer.Deserialize<LunchFlowBalancesData>(jsonString, s_readOptions);
        }
        catch (JsonException jex)
        {
            logger.LogError(
                jex,
                "{LogMessage}",
                logLocalizer["LunchFlowDeserializationErrorLog", jex.Message]
            );
            return null;
        }
    }

    /// <summary>
    /// Syncs the balance of every linked account. An account's last sync time is updated only when
    /// both its balance and its transactions (see <paramref name="accountsWithSyncedTransactions"/>)
    /// synced without errors.
    /// </summary>
    private async Task<IList<string>> SyncBalancesAsync(
        Guid userGuid,
        HashSet<Guid> accountsWithSyncedTransactions
    )
    {
        var errors = new List<string>();
        var userData = await GetCurrentUserAsync(userGuid);

        if (string.IsNullOrEmpty(userData.LunchFlowApiKey))
        {
            logger.LogError("{LogMessage}", logLocalizer["LunchFlowApiKeyMissingErrorLog"]);
            errors.Add(responseLocalizer["LunchFlowApiKeyMissingError"]);
            return errors;
        }

        var lunchFlowAccounts = userData.LunchFlowAccounts.Where(a => a.LinkedAccountId != null);
        foreach (var lunchFlowAccount in lunchFlowAccounts)
        {
            try
            {
                var lunchFlowBalancesData = await GetLunchFlowBalancesDataAsync(
                    userData.LunchFlowApiKey,
                    lunchFlowAccount.SyncID
                );
                if (lunchFlowBalancesData == null || lunchFlowBalancesData.Balance == null)
                {
                    logger.LogError(
                        "{LogMessage}",
                        logLocalizer[
                            "LunchFlowBalanceDataRetrievalErrorLog",
                            lunchFlowAccount.SyncID
                        ]
                    );
                    errors.Add(
                        responseLocalizer[
                            "LunchFlowBalanceDataRetrievalError",
                            lunchFlowAccount.SyncID
                        ]
                    );
                    continue;
                }

                var error = await SyncHelpers.SyncBalance(
                    userData,
                    new BalanceCreateRequest
                    {
                        AccountID = lunchFlowAccount.LinkedAccountId!.Value,
                        Amount = lunchFlowBalancesData.Balance.Amount,
                        Date = DateOnly.FromDateTime(nowProvider.Now),
                    },
                    balanceService
                );
                if (error.HasValue)
                {
                    errors.Add(
                        responseLocalizer[error.Value.ErrorKey, [.. error.Value.ErrorParams]]
                    );
                    continue;
                }

                if (accountsWithSyncedTransactions.Contains(lunchFlowAccount.ID))
                {
                    lunchFlowAccount.LastSync = nowProvider.UtcNow;
                    await userDataContext.SaveChangesAsync();
                }
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex,
                    "{LogMessage}",
                    logLocalizer[
                        "LunchFlowAccountSyncExceptionLog",
                        lunchFlowAccount.SyncID,
                        ex.Message
                    ]
                );
                errors.Add(
                    responseLocalizer["LunchFlowAccountSyncException", lunchFlowAccount.SyncID]
                );
            }
        }

        return errors;
    }
}
