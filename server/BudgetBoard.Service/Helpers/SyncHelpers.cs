using BudgetBoard.Database.Data;
using BudgetBoard.Database.Models;
using BudgetBoard.Service.Interfaces;
using BudgetBoard.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace BudgetBoard.Service.Helpers;

public static class SyncHelpers
{
    /// <summary>
    /// An error as a resource key with its parameters, which the calling service translates.
    /// </summary>
    public readonly struct SyncBalanceError()
    {
        public string ErrorKey { get; init; } = string.Empty;
        public IList<string> ErrorParams { get; init; } = [];
    }

    /// <summary>
    /// Reads the account's transactions that incoming ones could match, latest first: those synced
    /// before, and those entered by hand that aren't linked to a synced transaction yet.
    /// </summary>
    public static Task<List<Transaction>> ReadSyncCandidatesAsync(
        UserDataContext userDataContext,
        Guid accountId,
        IEnumerable<string> incomingSyncIds
    )
    {
        var syncIds = incomingSyncIds.ToList();
        return userDataContext
            .Transactions.Where(t =>
                t.AccountID == accountId
                && (
                    syncIds.Contains(t.SyncID ?? string.Empty)
                    || (t.Source == TransactionSource.Manual && string.IsNullOrEmpty(t.SyncID))
                )
            )
            .OrderByDescending(t => t.Date)
            .ToListAsync();
    }

    public static async Task<SyncBalanceError?> SyncBalance(
        ApplicationUser userData,
        IBalanceCreateRequest newBalance,
        IBalanceService balanceService
    )
    {
        var userAccount = userData.Accounts.FirstOrDefault(a => a.ID == newBalance.AccountID);
        if (userAccount == null)
        {
            return new SyncBalanceError
            {
                ErrorKey = "AccountNotFoundError",
                ErrorParams = [newBalance.AccountID.ToString()],
            };
        }

        await balanceService.CreateBalancesAsync(userData.Id, newBalance);
        return null;
    }
}

public interface ILogStringsLocalizer { }

public interface IResponseStringsLocalizer { }
