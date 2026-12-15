using SmsGateway.Application;
using SmsGateway.Infrastructure.Email;

namespace SmsGateway.Web.Email;

internal sealed class EmailWorker(GatewayOptions options, IServiceScopeFactory scopes, ILogger<EmailWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.WorkerEnabled || !options.Mail.Enabled)
            return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<EmailDispatcher>().DispatchOneAsync(stoppingToken))
                    continue;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Błąd kolejki e-mail ({ErrorType}).", ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(options.WorkerPollSeconds), stoppingToken);
        }
    }
}
