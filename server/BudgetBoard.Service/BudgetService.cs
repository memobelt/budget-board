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

public class BudgetService(
    ILogger<IBudgetService> logger,
    UserDataContext userDataContext,
    IStringLocalizer<ResponseStrings> responseLocalizer,
    IStringLocalizer<LogStrings> logLocalizer
) : IBudgetService
{
    /// <inheritdoc />
    public async Task CreateBudgetsAsync(
        Guid userGuid,
        IEnumerable<IBudgetCreateRequest> requests,
        bool autoManageParents = false
    )
    {
        var userData = await GetCurrentUserAsync(userGuid);
        var allCategories = TransactionCategoriesHelpers.GetAllTransactionCategories(userData);

        int newBudgetsCount = 0;
        List<string> errors = [];
        foreach (var request in requests)
        {
            var error = TryAddBudget(userData, request, allCategories, out var newBudget);
            if (error != null)
            {
                errors.Add(error);
                continue;
            }
            newBudgetsCount++;

            // A parent's budget covers its subcategories, so adding one also creates the parent's
            // budget or raises its limit.
            if (
                autoManageParents
                && !BudgetConstants.IsEverythingElse(request.Category)
                && !TransactionCategoriesHelpers.GetIsParentCategory(
                    request.Category,
                    allCategories
                )
            )
            {
                var parentCategory = TransactionCategoriesHelpers.GetParentCategory(
                    request.Category,
                    allCategories
                );

                var parentBudgetAlreadyExists = userData.Budgets.Any(b =>
                    b.Month.Month == request.Month.Month
                    && b.Month.Year == request.Month.Year
                    && b.Category.Equals(
                        parentCategory,
                        StringComparison.InvariantCultureIgnoreCase
                    )
                );

                if (parentBudgetAlreadyExists)
                {
                    UpdateParentBudgetLimit(parentCategory, newBudget!, userData);
                    continue;
                }

                var parentBudgetRequest = new BudgetCreateRequest
                {
                    Month = request.Month,
                    Category = parentCategory,
                    Limit = GetBudgetChildrenLimit(parentCategory, request.Month, userData),
                };

                error = TryAddBudget(
                    userData,
                    parentBudgetRequest,
                    allCategories,
                    out var newParentBudget
                );
                if (error != null)
                {
                    errors.Add(error);
                    continue;
                }
                newBudgetsCount++;
            }
        }

        await userDataContext.SaveChangesAsync();
        if (errors.Count > 0)
        {
            logger.LogWarning(
                "{LogMessage}",
                logLocalizer["BudgetCreateCompletedWithErrorsLog", newBudgetsCount, errors.Count]
            );
            throw new BudgetBoardServiceException(
                responseLocalizer["BudgetCreateCompletedWithErrorsError", string.Join('\n', errors)]
            );
        }
        else
        {
            logger.LogInformation(
                "{LogMessage}",
                logLocalizer["BudgetCreateCompletedLog", newBudgetsCount]
            );
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IBudgetResponse>> ReadBudgetsAsync(
        Guid userGuid,
        DateOnly month
    )
    {
        var userData = await GetCurrentUserAsync(userGuid);

        var budgets = userData
            .Budgets.Where(b => b.Month.Month == month.Month && b.Month.Year == month.Year)
            .ToList();

        var allCategories = TransactionCategoriesHelpers.GetAllTransactionCategories(userData);
        var everythingElseLimits = BuildEverythingElseLimits(userData, allCategories);

        // Everything Else exists in every month that has budgets. Until it's saved (e.g. by turning
        // on rollover) it is a placeholder that keeps the rollover setting of the last saved one.
        Guid? placeholderId = null;
        if (budgets.Count > 0 && !budgets.Any(b => BudgetConstants.IsEverythingElse(b.Category)))
        {
            placeholderId = GetEverythingElsePlaceholderId(month);
            budgets.Add(
                new Budget
                {
                    ID = placeholderId.Value,
                    Month = StartOfMonth(month),
                    Category = BudgetConstants.EverythingElseCategory,
                    Limit = 0,
                    RolloverStartMonth = GetInheritedRolloverStartMonth(
                        userData,
                        BudgetConstants.EverythingElseCategory,
                        month
                    ),
                    UserID = userData.Id,
                }
            );
        }

        BudgetResponse ToResponse(Budget budget, decimal rollover = 0)
        {
            var response = new BudgetResponse(budget, rollover);
            if (BudgetConstants.IsEverythingElse(budget.Category))
            {
                response.Limit = everythingElseLimits.GetValueOrDefault(
                    (budget.Month.Year, budget.Month.Month)
                );
                response.IsPlaceholder = budget.ID == placeholderId;
            }
            return response;
        }

        var rolloverBudgets = budgets.Where(b => b.RolloverStartMonth.HasValue).ToList();

        if (rolloverBudgets.Count == 0)
        {
            return budgets.Select(b => ToResponse(b)).ToList();
        }

        var budgetsByCategoryMonth = userData
            .Budgets.GroupBy(b => GetCategoryMonthKey(b.Category, b.Month))
            .ToDictionary(g => g.Key, g => g.First());

        // Rollover can only accumulate from months that have budgets, starting no earlier than the
        // earliest start month, and only from months before the one being read.
        var earliestBudgetMonth = userData.Budgets.Min(b => b.Month);
        var earliestStartMonth = rolloverBudgets.Min(b => b.RolloverStartMonth!.Value);
        var spendFrom = StartOfMonth(
            earliestStartMonth > earliestBudgetMonth ? earliestStartMonth : earliestBudgetMonth
        );
        var spendTo = StartOfMonth(month).AddMonths(-1);
        var categorySpendMap =
            spendFrom <= spendTo
                ? await BuildCategorySpendMapAsync(
                    userData,
                    spendFrom,
                    spendTo,
                    allCategories,
                    includeEverythingElse: rolloverBudgets.Any(b =>
                        BudgetConstants.IsEverythingElse(b.Category)
                    )
                )
                : [];

        var rollovers = rolloverBudgets.ToDictionary(
            b => b.ID,
            b =>
                CalculateRollover(
                    b,
                    earliestBudgetMonth,
                    budgetsByCategoryMonth,
                    categorySpendMap,
                    everythingElseLimits,
                    allCategories
                )
        );

        // Rollover is on for either a parent or its children, never both. A parent without its own
        // rollover shows the sum of its children's.
        return budgets
            .Select(b =>
            {
                if (
                    b.RolloverStartMonth.HasValue
                    || !TransactionCategoriesHelpers.GetIsParentCategory(b.Category, allCategories)
                )
                {
                    return ToResponse(b, rollovers.GetValueOrDefault(b.ID));
                }

                var childrenRollover = rolloverBudgets
                    .Where(child =>
                        TransactionCategoriesHelpers
                            .GetParentCategory(child.Category, allCategories)
                            .Equals(b.Category, StringComparison.InvariantCultureIgnoreCase)
                    )
                    .Sum(child => rollovers[child.ID]);

                return ToResponse(b, childrenRollover);
            })
            .ToList();
    }

    /// <inheritdoc />
    public async Task UpdateBudgetAsync(Guid userGuid, IBudgetUpdateRequest request)
    {
        var userData = await GetCurrentUserAsync(userGuid);
        var budget = GetBudgetById(userData, request.ID);

        budget.Limit = request.Limit;

        var allCategories = TransactionCategoriesHelpers.GetAllTransactionCategories(userData);
        var isParent = TransactionCategoriesHelpers.GetIsParentCategory(
            budget.Category,
            allCategories
        );
        var isEverythingElse = BudgetConstants.IsEverythingElse(budget.Category);

        var rolloverStartMonth = NormalizeToMonth(request.RolloverStartMonth);
        if (rolloverStartMonth != budget.RolloverStartMonth)
        {
            if (
                rolloverStartMonth.HasValue
                && HasRolloverConflict(userData, budget.Category, budget.Month, allCategories)
            )
            {
                logger.LogError("{LogMessage}", logLocalizer["BudgetRolloverConflictLog"]);
                throw new BudgetBoardServiceException(
                    responseLocalizer["BudgetRolloverConflictError"]
                );
            }

            // Rollover is a standing setting for the category, so it carries forward to later months.
            var budgetMonth = NormalizeToMonth(budget.Month);
            foreach (
                var categoryBudget in userData.Budgets.Where(b =>
                    b.Category.Equals(budget.Category, StringComparison.InvariantCultureIgnoreCase)
                    && NormalizeToMonth(b.Month) >= budgetMonth
                )
            )
            {
                categoryBudget.RolloverStartMonth = rolloverStartMonth;
            }
        }

        // Everything Else stands alone: it has no parent or children whose limits need to agree.
        if (isEverythingElse)
        {
            await userDataContext.SaveChangesAsync();
            return;
        }

        // If the budget being updated is a parent category, ensure that the sum of its children does not exceed the new limit.
        if (isParent)
        {
            var childBudgetsLimitTotal = GetBudgetChildrenLimit(
                budget.Category,
                budget.Month,
                userData
            );

            if (BudgetHasChildren(userData, budget) && childBudgetsLimitTotal > budget.Limit)
            {
                logger.LogError("{LogMessage}", logLocalizer["BudgetUpdateParentLimitErrorLog"]);
                throw new BudgetBoardServiceException(
                    responseLocalizer["BudgetUpdateParentLimitError"]
                );
            }
        }
        // If the budget being updated is a child category, ensure that the sum of its siblings does not exceed the limit of the parent.
        else
        {
            var parentCategory = TransactionCategoriesHelpers.GetParentCategory(
                budget.Category,
                allCategories
            );

            if (string.IsNullOrWhiteSpace(parentCategory))
            {
                await userDataContext.SaveChangesAsync();
                return;
            }

            var parentBudget = userData.Budgets.SingleOrDefault(b =>
                b.Category.Equals(parentCategory, StringComparison.CurrentCultureIgnoreCase)
                && b.Month.Month == budget.Month.Month
                && b.Month.Year == budget.Month.Year
            );

            var childBudgetsLimitTotal = GetBudgetChildrenLimit(
                parentCategory,
                budget.Month,
                userData
            );

            if (parentBudget != null)
            {
                if (childBudgetsLimitTotal > parentBudget.Limit)
                {
                    parentBudget.Limit = childBudgetsLimitTotal;
                }
            }
            else
            {
                // Any new budgets shouldn't run into this case, but for pre v2.2.0 budgets,
                // we should create a parent budget if it doesn't exist
                var newParentBudget = new Budget
                {
                    Month = budget.Month,
                    Category = parentCategory,
                    Limit = childBudgetsLimitTotal,
                    UserID = userData.Id,
                };
                userDataContext.Budgets.Add(newParentBudget);
            }
        }

        await userDataContext.SaveChangesAsync();
    }

    /// <inheritdoc />
    public async Task DeleteBudgetAsync(Guid userGuid, Guid budgetGuid)
    {
        var userData = await GetCurrentUserAsync(userGuid);
        var budget = GetBudgetById(userData, budgetGuid);

        userDataContext.Budgets.Remove(budget);

        var allCategories = TransactionCategoriesHelpers.GetAllTransactionCategories(userData);
        if (TransactionCategoriesHelpers.GetIsParentCategory(budget.Category, allCategories))
        {
            var childBudgetsForMonth = GetChildBudgetsForMonth(
                userData,
                budget.Category,
                budget.Month
            );

            foreach (var childBudget in childBudgetsForMonth)
            {
                userDataContext.Budgets.Remove(childBudget);
            }
        }

        await userDataContext.SaveChangesAsync();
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
                    .Include(u => u.Budgets)
                    .Include(u => u.TransactionCategories)
                    .Include(u => u.UserSettings)
        );
    }

    private Budget GetBudgetById(ApplicationUser userData, Guid budgetGuid)
    {
        var budget = userData.Budgets.SingleOrDefault(b => b.ID == budgetGuid);
        if (budget == null)
        {
            logger.LogError("{LogMessage}", logLocalizer["BudgetNotFoundLog"]);
            throw new BudgetBoardServiceException(responseLocalizer["BudgetNotFoundError"]);
        }

        return budget;
    }

    private string? TryAddBudget(
        ApplicationUser userData,
        IBudgetCreateRequest request,
        IEnumerable<ITransactionCategoryResponse> allCategories,
        out Budget? newBudget
    )
    {
        newBudget = null;
        if (
            !BudgetConstants.IsEverythingElse(request.Category)
            && allCategories.All(c =>
                !c.Value.Equals(request.Category, StringComparison.InvariantCultureIgnoreCase)
            )
        )
        {
            logger.LogWarning(
                "{LogMessage}",
                logLocalizer["BudgetCreateCategoryNotFoundLog", request.Category]
            );
            return responseLocalizer["BudgetCreateCategoryNotFoundError", request.Category];
        }

        var budgetForCategoryAlreadyExists = userData.Budgets.Any(b =>
            b.Month.Month == request.Month.Month
            && b.Month.Year == request.Month.Year
            && b.Category.Equals(request.Category, StringComparison.InvariantCultureIgnoreCase)
        );

        if (budgetForCategoryAlreadyExists)
        {
            logger.LogWarning(
                "{LogMessage}",
                logLocalizer[
                    "BudgetCreateDuplicateLog",
                    request.Category,
                    request.Month.ToString("yyyy-MM")
                ]
            );
            return responseLocalizer[
                "BudgetCreateDuplicateError",
                request.Category,
                request.Month.ToString("yyyy-MM")
            ];
        }

        newBudget = new Budget
        {
            Month = request.Month,
            Category = request.Category,
            Limit = request.Limit,
            // Rollover can't be on for both a parent and its children, so it's dropped on conflict.
            RolloverStartMonth = HasRolloverConflict(
                userData,
                request.Category,
                request.Month,
                allCategories
            )
                ? null
                : NormalizeToMonth(request.RolloverStartMonth)
                    ?? GetInheritedRolloverStartMonth(userData, request.Category, request.Month),
            UserID = userData.Id,
        };

        userDataContext.Budgets.Add(newBudget);
        return null;
    }

    private static List<Budget> GetChildBudgetsForMonth(
        ApplicationUser userData,
        string parentCategory,
        DateOnly monthDate
    )
    {
        var allCategories = TransactionCategoriesHelpers.GetAllTransactionCategories(userData);
        var childBudgets = userData.Budgets.Where(b =>
            !TransactionCategoriesHelpers.GetIsParentCategory(b.Category, allCategories)
            && TransactionCategoriesHelpers
                .GetParentCategory(b.Category, allCategories)
                .Equals(parentCategory, StringComparison.CurrentCultureIgnoreCase)
        );

        List<Budget> childBudgetsForMonth =
        [
            .. childBudgets.Where(b =>
                b.Month.Month == monthDate.Month && b.Month.Year == monthDate.Year
            ),
        ];

        return childBudgetsForMonth;
    }

    private static bool BudgetHasChildren(ApplicationUser userData, Budget budget) =>
        GetChildBudgetsForMonth(userData, budget.Category, budget.Month).Count > 0;

    private static decimal GetBudgetChildrenLimit(
        string parentCategory,
        DateOnly date,
        ApplicationUser userData
    ) => GetChildBudgetsForMonth(userData, parentCategory, date).Sum(b => b.Limit);

    private static (string Category, int Year, int Month) GetCategoryMonthKey(
        string category,
        DateOnly month
    ) => (category.ToLowerInvariant(), month.Year, month.Month);

    private static DateOnly? NormalizeToMonth(DateOnly? date) =>
        date.HasValue ? StartOfMonth(date.Value) : null;

    private static DateOnly StartOfMonth(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>
    /// Rollover can be on for a parent category or for its children, but not both, because the
    /// parent's spending already includes its children's and the balance would be counted twice.
    /// Checks the budget's month and every later month, since rollover settings carry forward.
    /// </summary>
    private static bool HasRolloverConflict(
        ApplicationUser userData,
        string category,
        DateOnly month,
        IEnumerable<ITransactionCategoryResponse> allCategories
    )
    {
        // Everything Else covers only categories without budgets, so it never overlaps another
        // budget's spending.
        if (BudgetConstants.IsEverythingElse(category))
        {
            return false;
        }

        var fromMonth = StartOfMonth(month);
        var isParent = TransactionCategoriesHelpers.GetIsParentCategory(category, allCategories);
        var parentCategory = TransactionCategoriesHelpers.GetParentCategory(
            category,
            allCategories
        );

        return userData.Budgets.Any(b =>
            b.RolloverStartMonth.HasValue
            && StartOfMonth(b.Month) >= fromMonth
            && (
                isParent
                    ? !TransactionCategoriesHelpers.GetIsParentCategory(b.Category, allCategories)
                        && TransactionCategoriesHelpers
                            .GetParentCategory(b.Category, allCategories)
                            .Equals(category, StringComparison.InvariantCultureIgnoreCase)
                    : b.Category.Equals(parentCategory, StringComparison.InvariantCultureIgnoreCase)
            )
        );
    }

    /// <summary>
    /// A new budget keeps the rollover setting of the most recent earlier budget for its category,
    /// so enabling rollover once applies to every month after it until it is disabled.
    /// </summary>
    private static DateOnly? GetInheritedRolloverStartMonth(
        ApplicationUser userData,
        string category,
        DateOnly month
    ) =>
        userData
            .Budgets.Where(b =>
                b.Category.Equals(category, StringComparison.InvariantCultureIgnoreCase)
                && NormalizeToMonth(b.Month) < NormalizeToMonth(month)
            )
            .OrderByDescending(b => b.Month)
            .FirstOrDefault()
            ?.RolloverStartMonth;

    /// <summary>
    /// Totals transaction amounts per category and month, mirroring how the budgets page
    /// attributes spending: a transaction counts toward both its category and its subcategory.
    /// Hidden accounts, deleted transactions and the hide-from-budgets category are excluded.
    /// When <paramref name="includeEverythingElse"/> is set, the Everything Else budget's spending
    /// is added under its reserved category too.
    /// </summary>
    private async Task<Dictionary<(string, int, int), decimal>> BuildCategorySpendMapAsync(
        ApplicationUser userData,
        DateOnly fromMonth,
        DateOnly toMonth,
        IEnumerable<ITransactionCategoryResponse> allCategories,
        bool includeEverythingElse = false
    )
    {
        var start = new DateOnly(fromMonth.Year, fromMonth.Month, 1);
        var end = new DateOnly(toMonth.Year, toMonth.Month, 1).AddMonths(1).AddDays(-1);
        var userId = userData.Id;

        var transactions = await userDataContext
            .Transactions.Where(t =>
                t.Account!.UserID == userId
                && t.Account.HideTransactions == false
                && t.Deleted == null
                && t.Category != TransactionCategoriesConstants.HideFromBudgetsCategory
                && t.Date >= start
                && t.Date <= end
            )
            .Select(t => new
            {
                t.Category,
                t.Subcategory,
                t.Date,
                t.Amount,
            })
            .ToListAsync();

        var spendMap = new Dictionary<(string, int, int), decimal>();

        var coverageByMonth = BuildBudgetCoverageByMonth(userData, allCategories);

        foreach (var transaction in transactions)
        {
            var category = transaction.Category ?? string.Empty;
            var subcategory = transaction.Subcategory;
            var coverage = coverageByMonth.GetValueOrDefault(
                (transaction.Date.Year, transaction.Date.Month)
            );

            // Only budgeted sources count toward a category: once one of its subcategories has a
            // budget, its unbudgeted subcategories are left out (expenses go to Everything Else).
            var isUnbudgetedSubcategory = IsUnbudgetedSubcategoryOfBudgetedCategory(
                category,
                subcategory,
                coverage,
                allCategories
            );
            if (!isUnbudgetedSubcategory)
            {
                AddSpend(spendMap, category, transaction.Date, transaction.Amount);
            }

            if (
                !string.IsNullOrEmpty(subcategory)
                && !subcategory.Equals(category, StringComparison.InvariantCultureIgnoreCase)
            )
            {
                AddSpend(spendMap, subcategory, transaction.Date, transaction.Amount);
            }

            if (
                includeEverythingElse
                && IsEverythingElseSpend(
                    category,
                    isUnbudgetedSubcategory,
                    coverage,
                    allCategories
                )
            )
            {
                AddSpend(
                    spendMap,
                    BudgetConstants.EverythingElseCategory,
                    transaction.Date,
                    transaction.Amount
                );
            }
        }

        return spendMap;
    }

    /// <summary>
    /// What a month's budgets cover.
    /// </summary>
    /// <param name="BudgetedCategories">Every category with its own budget.</param>
    /// <param name="BudgetedParents">
    /// Top-level categories with a budget of their own or on a subcategory.
    /// </param>
    /// <param name="ParentsWithBudgetedSubcategories">
    /// Top-level categories with at least one budgeted subcategory. Only those subcategories count
    /// toward them.
    /// </param>
    private sealed record BudgetCoverage(
        HashSet<string> BudgetedCategories,
        HashSet<string> BudgetedParents,
        HashSet<string> ParentsWithBudgetedSubcategories
    );

    private static Dictionary<(int, int), BudgetCoverage> BuildBudgetCoverageByMonth(
        ApplicationUser userData,
        IEnumerable<ITransactionCategoryResponse> allCategories
    ) =>
        userData
            .Budgets.Where(b => !BudgetConstants.IsEverythingElse(b.Category))
            .GroupBy(b => (b.Month.Year, b.Month.Month))
            .ToDictionary(
                g => g.Key,
                g => new BudgetCoverage(
                    g.Select(b => b.Category)
                        .ToHashSet(StringComparer.InvariantCultureIgnoreCase),
                    g.Select(b =>
                            TransactionCategoriesHelpers.GetParentCategory(
                                b.Category,
                                allCategories
                            )
                        )
                        .Where(parent => !string.IsNullOrEmpty(parent))
                        .ToHashSet(StringComparer.InvariantCultureIgnoreCase),
                    g.Where(b =>
                            !TransactionCategoriesHelpers.GetIsParentCategory(
                                b.Category,
                                allCategories
                            )
                        )
                        .Select(b =>
                            TransactionCategoriesHelpers.GetParentCategory(
                                b.Category,
                                allCategories
                            )
                        )
                        .Where(parent => !string.IsNullOrEmpty(parent))
                        .ToHashSet(StringComparer.InvariantCultureIgnoreCase)
                )
            );

    /// <summary>
    /// Whether a transaction is in an unbudgeted subcategory of a category that has budgeted
    /// subcategories, e.g. Furnishings under Home when only Mortgage &amp; Rent is budgeted.
    /// Such spending doesn't count toward the category's budget.
    /// </summary>
    private static bool IsUnbudgetedSubcategoryOfBudgetedCategory(
        string category,
        string? subcategory,
        BudgetCoverage? coverage,
        IEnumerable<ITransactionCategoryResponse> allCategories
    )
    {
        if (
            coverage == null
            || string.IsNullOrEmpty(subcategory)
            || subcategory.Equals(category, StringComparison.InvariantCultureIgnoreCase)
            || coverage.BudgetedCategories.Contains(subcategory)
        )
        {
            return false;
        }

        var parent = TransactionCategoriesHelpers.GetParentCategory(category, allCategories);
        return !string.IsNullOrEmpty(parent)
            && coverage.ParentsWithBudgetedSubcategories.Contains(parent);
    }

    /// <summary>
    /// Everything Else collects the spending the budgets page doesn't give to a budget:
    /// uncategorized transactions, expense categories with no budget for the month, and the
    /// unbudgeted subcategories of categories with budgeted ones. Income is left out, since
    /// Everything Else is an expense budget, and so are transfers.
    /// </summary>
    private static bool IsEverythingElseSpend(
        string category,
        bool isUnbudgetedSubcategory,
        BudgetCoverage? coverage,
        IEnumerable<ITransactionCategoryResponse> allCategories
    )
    {
        if (string.IsNullOrEmpty(category))
        {
            return true;
        }

        var foundCategory = allCategories.FirstOrDefault(c =>
            c.Value.Equals(category, StringComparison.InvariantCultureIgnoreCase)
        );
        if (
            foundCategory == null
            || !foundCategory.CategoryType.Equals(
                TransactionCategoryTypes.Expense,
                StringComparison.InvariantCultureIgnoreCase
            )
        )
        {
            return false;
        }

        var parent = string.IsNullOrEmpty(foundCategory.Parent)
            ? foundCategory.Value
            : foundCategory.Parent;

        // Transfers only move money between accounts, so they're never spending.
        if (IsTransferCategory(parent))
        {
            return false;
        }

        return coverage == null
            || !coverage.BudgetedParents.Contains(parent)
            || isUnbudgetedSubcategory;
    }

    private static void AddSpend(
        Dictionary<(string, int, int), decimal> spendMap,
        string category,
        DateOnly date,
        decimal amount
    )
    {
        var key = GetCategoryMonthKey(category, date);
        spendMap[key] = spendMap.GetValueOrDefault(key) + amount;
    }

    /// <summary>
    /// Sums the unspent remainder of every month from the budget's rollover start month up to
    /// (but excluding) its own month. Overspent months contribute a negative amount, so a deficit
    /// carries forward until it is paid back. Months with no budget for the category are skipped,
    /// so spending in an unbudgeted month does not count against the balance.
    /// </summary>
    private static decimal CalculateRollover(
        Budget budget,
        DateOnly earliestBudgetMonth,
        IReadOnlyDictionary<(string, int, int), Budget> budgetsByCategoryMonth,
        IReadOnlyDictionary<(string, int, int), decimal> categorySpendMap,
        IReadOnlyDictionary<(int, int), decimal> everythingElseLimits,
        IEnumerable<ITransactionCategoryResponse> allCategories
    )
    {
        if (budget.RolloverStartMonth is not DateOnly startMonth)
        {
            return 0;
        }

        // Expense amounts are stored negative, so they need flipping to count against a limit.
        var sign = IsIncomeCategory(budget.Category, allCategories) ? 1 : -1;
        var isEverythingElse = BudgetConstants.IsEverythingElse(budget.Category);

        // Nothing exists before the first budget, so starting earlier just adds empty months.
        var effectiveStart = startMonth > earliestBudgetMonth ? startMonth : earliestBudgetMonth;
        var month = new DateOnly(effectiveStart.Year, effectiveStart.Month, 1);

        var rollover = 0m;

        while (month < budget.Month)
        {
            var key = GetCategoryMonthKey(budget.Category, month);
            if (isEverythingElse)
            {
                // Everything Else exists in every month with budgets, saved or not, and its limit
                // is always derived from that month's other budgets.
                if (
                    everythingElseLimits.TryGetValue((month.Year, month.Month), out var limit)
                    || budgetsByCategoryMonth.ContainsKey(key)
                )
                {
                    rollover += limit - (categorySpendMap.GetValueOrDefault(key) * sign);
                }
            }
            else if (budgetsByCategoryMonth.TryGetValue(key, out var priorBudget))
            {
                rollover += priorBudget.Limit - (categorySpendMap.GetValueOrDefault(key) * sign);
            }

            month = month.AddMonths(1);
        }

        return rollover;
    }

    /// <summary>
    /// Everything Else's limit for each month with budgets: budgeted income minus budgeted
    /// expenses, never below zero. Transfer budgets don't count as either. Each top-level category is counted once, using its own budget
    /// when it has one (it already covers its subcategories) and otherwise its subcategories'.
    /// </summary>
    private static Dictionary<(int, int), decimal> BuildEverythingElseLimits(
        ApplicationUser userData,
        IEnumerable<ITransactionCategoryResponse> allCategories
    ) =>
        userData
            .Budgets.Where(b => !BudgetConstants.IsEverythingElse(b.Category))
            .GroupBy(b => (b.Month.Year, b.Month.Month))
            .ToDictionary(
                monthGroup => monthGroup.Key,
                monthGroup =>
                {
                    var net = monthGroup
                        .GroupBy(
                            b =>
                                TransactionCategoriesHelpers.GetParentCategory(
                                    b.Category,
                                    allCategories
                                ),
                            StringComparer.InvariantCultureIgnoreCase
                        )
                        .Where(parentGroup =>
                            !string.IsNullOrEmpty(parentGroup.Key)
                            && !IsTransferCategory(parentGroup.Key)
                        )
                        .Sum(parentGroup =>
                        {
                            var parentBudget = parentGroup.FirstOrDefault(b =>
                                b.Category.Equals(
                                    parentGroup.Key,
                                    StringComparison.InvariantCultureIgnoreCase
                                )
                            );
                            var limit = parentBudget?.Limit ?? parentGroup.Sum(b => b.Limit);
                            return IsIncomeCategory(parentGroup.Key, allCategories)
                                ? limit
                                : -limit;
                        });

                    return Math.Max(0, net);
                }
            );

    private static bool IsTransferCategory(string category) =>
        category.Equals(
            TransactionCategoriesConstants.TransferCategory,
            StringComparison.InvariantCultureIgnoreCase
        );

    /// <summary>
    /// A stable ID for a month's unsaved Everything Else, so each month's placeholder is distinct.
    /// </summary>
    private static Guid GetEverythingElsePlaceholderId(DateOnly month)
    {
        var bytes = new byte[16];
        BitConverter.GetBytes(month.Year).CopyTo(bytes, 0);
        BitConverter.GetBytes(month.Month).CopyTo(bytes, 4);
        bytes[15] = 0xEE;
        return new Guid(bytes);
    }

    private static bool IsIncomeCategory(
        string category,
        IEnumerable<ITransactionCategoryResponse> allCategories
    ) =>
        allCategories
            .FirstOrDefault(c =>
                c.Value.Equals(category, StringComparison.InvariantCultureIgnoreCase)
            )
            ?.CategoryType.Equals(
                TransactionCategoryTypes.Income,
                StringComparison.InvariantCultureIgnoreCase
            ) ?? false;

    private static void UpdateParentBudgetLimit(
        string parentCategory,
        Budget childBudget,
        ApplicationUser userData
    )
    {
        var parentBudget = userData.Budgets.Single(b =>
            b.Category.Equals(parentCategory, StringComparison.CurrentCultureIgnoreCase)
            && b.Month.Month == childBudget.Month.Month
            && b.Month.Year == childBudget.Month.Year
        );

        // A parent budget cannot have a limit less than the sum of its children.
        if (parentBudget.Limit < parentBudget.Limit + childBudget.Limit)
        {
            parentBudget.Limit += childBudget.Limit;
        }
    }
}
