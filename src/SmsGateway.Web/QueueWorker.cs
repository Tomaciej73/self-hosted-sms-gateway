using SmsGateway.Application;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.Web;

public sealed class QueueWorker(IServiceScopeFactory scopes, GatewayOptions options, ILogger<QueueWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.WorkerEnabled)
            return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.WorkerPollSeconds));
        do
        {
            try
            {
                for (var processed = 0; processed < options.BatchSize; processed++)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    if (!await scope.ServiceProvider.GetRequiredService<SmsDispatcher>().DispatchOneAsync(stoppingToken))
                        break;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError("Cykl kolejki został przerwany: {ErrorType}", exception.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
