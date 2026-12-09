using SmsGateway.Application;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.Web;

public sealed class ProviderStatusWorker(IServiceScopeFactory scopes, GatewayOptions options, ILogger<ProviderStatusWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.WorkerEnabled)
            return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.PollStatusSeconds));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ProviderPolling>().PollAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError("Cykl synchronizacji statusów został przerwany: {ErrorType}", exception.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
