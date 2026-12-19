using BudgetBoard.Service.Interfaces;

namespace BudgetBoard.WebAPI.Jobs;

/// <summary>
/// Runs for as long as the server does, and processes queued transaction imports one at a time.
/// </summary>
public class TransactionImportWorker(
    IServiceScopeFactory serviceScopeFactory,
    ILogger<TransactionImportWorker> logger
) : BackgroundService
{
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // The import service and its DbContext are meant to be short-lived, unlike this
                // worker, so create new ones for each job.
                using var scope = serviceScopeFactory.CreateScope();
                var importService =
                    scope.ServiceProvider.GetRequiredService<ITransactionImportService>();
                var processedJob = await importService.ProcessNextAsync(stoppingToken);

                // Only wait when there was nothing to do; otherwise check for the next job right
                // away.
                if (!processedJob)
                {
                    await Task.Delay(IdleDelay, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Transaction import worker iteration failed");
                await Task.Delay(IdleDelay, stoppingToken);
            }
        }
    }
}
