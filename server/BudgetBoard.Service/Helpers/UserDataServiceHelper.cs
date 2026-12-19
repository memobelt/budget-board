using BudgetBoard.Database.Data;
using BudgetBoard.Database.Models;
using BudgetBoard.Service.Models;
using BudgetBoard.Service.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;

namespace BudgetBoard.Service.Helpers;

/// <summary>
/// Shared by the services to load the current user, or throw when the user doesn't exist.
/// </summary>
public static class UserDataServiceHelper
{
    /// <param name="includeQuery">
    /// Adds the Includes for the data the caller needs. Anything that isn't included stays empty:
    /// EF doesn't load it later on its own.
    /// </param>
    public static async Task<ApplicationUser> GetCurrentUserAsync(
        UserDataContext userDataContext,
        ILogger logger,
        IStringLocalizer<LogStrings> logLocalizer,
        IStringLocalizer<ResponseStrings> responseLocalizer,
        Guid id,
        Func<IQueryable<ApplicationUser>, IQueryable<ApplicationUser>> includeQuery
    )
    {
        ApplicationUser? foundUser;
        try
        {
            // Split queries load each collection separately. A single query would join them all and
            // repeat rows for every combination.
            foundUser = await includeQuery(userDataContext.ApplicationUsers)
                .AsSplitQuery()
                .FirstOrDefaultAsync(u => u.Id == id);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "{LogMessage}",
                logLocalizer["UserDataRetrievalErrorLog", ex.Message]
            );
            throw new BudgetBoardServiceException(responseLocalizer["UserDataRetrievalError"]);
        }

        if (foundUser == null)
        {
            logger.LogError("{LogMessage}", logLocalizer["InvalidUserErrorLog"]);
            throw new BudgetBoardServiceException(responseLocalizer["InvalidUserError"]);
        }

        return foundUser;
    }
}
