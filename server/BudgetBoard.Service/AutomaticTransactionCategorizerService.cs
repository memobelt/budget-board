using BudgetBoard.Database.Data;
using BudgetBoard.Database.Interfaces;
using BudgetBoard.Database.Models;
using BudgetBoard.Service.Helpers;
using BudgetBoard.Service.Interfaces;
using BudgetBoard.Service.Models;
using BudgetBoard.Service.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;

namespace BudgetBoard.Service;

public class AutomaticTransactionCategorizerService(
    ILogger<IAutomaticTransactionCategorizerService> logger,
    UserDataContext userDataContext,
    ILargeObjectStore largeObjectStore,
    INowProvider nowProvider,
    IStringLocalizer<ResponseStrings> responseLocalizer,
    IStringLocalizer<LogStrings> logLocalizer
) : IAutomaticTransactionCategorizerService
{
    // Loading the model takes far longer than using it, so it is kept for as long as this service
    // is: one request, sync or import.
    private (long ObjectId, AutomaticTransactionCategorizerHelper Model)? _loadedModel;

    /// <inheritdoc />
    public async Task TrainCategorizerAsync(Guid userGuid, ITrainAutoCategorizerRequest request)
    {
        var userData = await GetCurrentUserAsync(userGuid, includeTransactions: true);
        var userSettings = userData.UserSettings;
        if (userSettings == null)
        {
            logger.LogError("{LogMessage}", logLocalizer["UserSettingsNotFoundLog"]);
            throw new BudgetBoardServiceException(responseLocalizer["UserSettingsNotFoundError"]);
        }

        // Training data needs to be non-deleted and have a merchant name and be categorized
        var trainingTransactions = userData
            .Accounts.Where(a => a.Deleted is null)
            .Select(a => a.Transactions)
            .SelectMany(c => c)
            .Where(t =>
                t.Deleted is null
                && t.Category is not null
                && !string.IsNullOrEmpty(t.Category)
                && t.MerchantName is not null
                && !string.IsNullOrEmpty(t.MerchantName)
            );
        if (request.StartDate is DateOnly startDate)
        {
            trainingTransactions = trainingTransactions.Where(t => t.Date >= startDate);
        }
        if (request.EndDate is DateOnly endDate)
        {
            trainingTransactions = trainingTransactions.Where(t => t.Date <= endDate);
        }

        if (!trainingTransactions.Any())
        {
            throw new BudgetBoardServiceException(
                responseLocalizer["AutoCategorizerTrainingNoTransactions"]
            );
        }

        var mlModel = AutomaticTransactionCategorizerHelper.Train(trainingTransactions);

        // The ML model is serialized and stored as a large object in the database. If the user already has a model, it will be overwritten.
        long objectId = userSettings.AutoCategorizerModelOID ?? 0;
        objectId = await largeObjectStore.WriteLargeObjectAsync(objectId, mlModel);
        _loadedModel = null;

        userSettings.AutoCategorizerModelOID = objectId;
        userSettings.AutoCategorizerLastTrained = DateOnly.FromDateTime(nowProvider.Now);
        userSettings.AutoCategorizerModelStartDate = trainingTransactions.Min(t => t.Date);
        userSettings.AutoCategorizerModelEndDate = trainingTransactions.Max(t => t.Date);

        await userDataContext.SaveChangesAsync();
    }

    public async Task AutoCategorizeTransactionAsync(Guid userGuid, Transaction transaction)
    {
        var userData = await GetCurrentUserAsync(userGuid, includeTransactions: false);

        // Categorization is a convenience. If the ML model can't be loaded or run (e.g. a
        // runtime/assembly problem or a corrupt stored model), leave the transaction
        // uncategorized rather than failing the import or sync that created it.
        try
        {
            await PredictAndApplyCategoryAsync(userData, transaction);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "{LogMessage}",
                logLocalizer[
                    "AutoCategorizerPredictionErrorLog",
                    transaction.MerchantName ?? string.Empty,
                    ex.Message
                ]
            );
        }
    }

    private async Task PredictAndApplyCategoryAsync(
        ApplicationUser userData,
        Transaction transaction
    )
    {
        var autoCategorizer = await GetAutoCategorizerAsync(userData);

        if (
            autoCategorizer is not null
            && transaction.MerchantName is not null
            && transaction.MerchantName != string.Empty
        )
        {
            var (PredictionCategory, PredictionProbability) = autoCategorizer.PredictCategory(
                transaction
            );

            logger.LogInformation(
                "{LogMessage}",
                logLocalizer[
                    "AutoCategorizerPredictionLog",
                    PredictionCategory,
                    PredictionProbability,
                    transaction.MerchantName,
                    transaction.Account?.Name ?? "Unknown Account",
                    transaction.Amount
                ]
            );

            var minimumProbabilityPercentage = userData
                .UserSettings!
                .AutoCategorizerMinimumProbabilityPercentage;
            if (PredictionProbability >= minimumProbabilityPercentage / 100f)
            {
                (transaction.Category, transaction.Subcategory) =
                    TransactionCategoriesHelpers.GetFullCategory(
                        PredictionCategory,
                        TransactionCategoriesHelpers.GetAllTransactionCategories(userData)
                    );
            }
            else
            {
                logger.LogInformation(
                    "{LogMessage}",
                    logLocalizer[
                        "AutoCategorizerPredictionBelowThresholdLog",
                        PredictionCategory,
                        PredictionProbability,
                        minimumProbabilityPercentage,
                        transaction.MerchantName,
                        transaction.Amount
                    ]
                );
            }
        }
    }

    private async Task<AutomaticTransactionCategorizerHelper?> GetAutoCategorizerAsync(
        ApplicationUser userData
    )
    {
        if (
            userData.UserSettings is { EnableAutoCategorizer: true } settings
            && _loadedModel is var (objectId, model)
            && objectId == settings.AutoCategorizerModelOID
        )
        {
            return model;
        }

        var loadedModel = await AutomaticTransactionCategorizerHelper.CreateAutoCategorizerAsync(
            largeObjectStore,
            userData
        );
        if (loadedModel is not null)
        {
            _loadedModel = (userData.UserSettings!.AutoCategorizerModelOID!.Value, loadedModel);
        }

        return loadedModel;
    }

    private async Task<ApplicationUser> GetCurrentUserAsync(Guid id, bool includeTransactions)
    {
        return await UserDataServiceHelper.GetCurrentUserAsync(
            userDataContext,
            logger,
            logLocalizer,
            responseLocalizer,
            id,
            users =>
                includeTransactions
                    ? users
                        .Include(u => u.Accounts)
                        .ThenInclude(a => a.Transactions)
                        .Include(u => u.UserSettings)
                    : users.Include(u => u.UserSettings).Include(u => u.TransactionCategories)
        );
    }
}
