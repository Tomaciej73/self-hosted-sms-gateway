using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SmsGateway.Application;
using SmsGateway.Application.Providers;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;

namespace SmsGateway.Infrastructure.Queue;

public sealed class ProviderPolling(GatewayDbContext db, SmsProviderRegistry registry, GatewayOptions options,
    DeliveryReconciler reconciler, TimeProvider clock, ILogger<ProviderPolling> logger)
{
    public async Task PollAsync(CancellationToken cancellationToken)
    {
        var cutoff = clock.GetUtcNow().UtcDateTime.AddSeconds(-options.PollStatusSeconds);
        var providers = await db.SmsProviders.AsNoTracking().Where(x => x.Enabled).ToListAsync(cancellationToken);
        foreach (var provider in providers)
        {
            var implementation = registry.Find(provider.Type);
            if (implementation is null || (!options.AllowLiveProviders && !implementation.IsSimulation) ||
                implementation.ConfigurationProblem(provider) is not null)
                continue;
            try
            {
                if (implementation.Capabilities.HasFlag(SmsProviderCapabilities.Status) &&
                    (provider.StatusPolledAt is null || provider.StatusPolledAt <= cutoff))
                    await PollStatusAsync(provider, implementation, cancellationToken);
                if (implementation.Capabilities.HasFlag(SmsProviderCapabilities.Balance) &&
                    (provider.BalanceCheckedAt is null || provider.BalanceCheckedAt <= cutoff))
                    await PollBalanceAsync(provider, implementation, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("Uzgadnianie stanu dostawcy {ProviderId} nie powiodło się: {ErrorType}",
                    provider.Id, exception.GetType().Name);
            }
        }
        await reconciler.ApplyPendingAsync(options.BatchSize, cancellationToken);
    }

    private async Task PollStatusAsync(SmsProvider provider, ISmsProvider implementation, CancellationToken cancellationToken)
    {
        var pendingIds = await db.SmsMessages.AsNoTracking()
            .Where(x => x.ProviderId == provider.Id && x.ProviderMessageId != null &&
                (x.Status == SmsStatus.Accepted || x.Status == SmsStatus.Sent || x.Status == SmsStatus.Unknown))
            .OrderBy(x => x.UpdatedAt).Take(options.BatchSize).Select(x => x.ProviderMessageId!).ToListAsync(cancellationToken);
        var page = pendingIds.Count > 0
            ? await implementation.GetStatusAsync(provider, pendingIds, provider.StatusCursor, cancellationToken)
            : new ProviderStatusPage([], provider.StatusCursor);
        await reconciler.StoreAsync(provider.Id, page.Items, cancellationToken, page, provider.StatusPolledAt);
    }

    private async Task PollBalanceAsync(SmsProvider provider, ISmsProvider implementation, CancellationToken cancellationToken)
    {
        var balance = await implementation.GetBalanceAsync(provider, cancellationToken);
        if (balance.Currency != provider.Currency || balance.AmountMinorUnits < 0)
            return;
        var now = clock.GetUtcNow().UtcDateTime;
        await db.SmsProviders.Where(x => x.Id == provider.Id && x.BalanceCheckedAt == provider.BalanceCheckedAt)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.BalanceMinorUnits, balance.AmountMinorUnits)
                .SetProperty(x => x.BalanceCheckedAt, now), cancellationToken);
    }
}
