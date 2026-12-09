using SmsGateway.Application;
using SmsGateway.Infrastructure.Administration;

namespace SmsGateway.Web;

public sealed class RetentionWorker(IServiceScopeFactory scopes, GatewayOptions options, ILogger<RetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.WorkerEnabled)
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.RetentionCheckSeconds));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<RetentionService>().ApplyAsync(null, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError("Retencja nie powiodła się. Typ błędu {ErrorType}", exception.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
