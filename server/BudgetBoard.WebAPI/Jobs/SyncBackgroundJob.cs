using BudgetBoard.Database.Data;
using BudgetBoard.Service.Helpers;
using BudgetBoard.Service.Interfaces;
using BudgetBoard.WebAPI.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Quartz;

namespace BudgetBoard.WebAPI.Jobs;

/// <summary>
/// Syncs every user's accounts. Program.cs sets how often this runs. The attribute below makes sure
/// that a new run doesn't start while the previous one is still busy.
/// </summary>
[DisallowConcurrentExecution]
public class SyncBackgroundJob(
    ILogger<SyncBackgroundJob> logger,
    UserDataContext userDataContext,
    ISyncService simpleFinService,
    IStringLocalizer<ApiLogStrings> logLocalizer
) : IJob
{
    private readonly ILogger _logger = logger;
    private readonly UserDataContext _userDataContext = userDataContext;
    private readonly ISyncService _simpleFinService = simpleFinService;
    private readonly IStringLocalizer<ApiLogStrings> _logLocalizer = logLocalizer;

    public async ValueTask Execute(
        IJobExecutionContext context,
        CancellationToken cancellationToken
    )
    {
        var users = await _userDataContext
            .ApplicationUsers.Select(user => new { user.Id, user.Email })
            .ToListAsync(cancellationToken);

        foreach (var user in users)
        {
            try
            {
                _logger.LogInformation(
                    "{LogMessage}",
                    _logLocalizer["SyncBackgroundJobStartLog", user.Email ?? string.Empty]
                );

                await _simpleFinService.SyncAsync(user.Id);

                _logger.LogInformation(
                    "{LogMessage}",
                    _logLocalizer["SyncBackgroundJobSuccessLog", user.Email ?? string.Empty]
                );
            }
            catch (Exception ex)
            {
                // Carry on, so one user's failed sync doesn't stop the others.
                _logger.LogError(
                    ex,
                    "{LogMessage}",
                    _logLocalizer["SyncBackgroundJobErrorLog", user.Email ?? string.Empty]
                );
            }

            // Don't carry one user's data, or changes that failed to save, over to the next user.
            _userDataContext.ChangeTracker.Clear();
        }
    }
}
