using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmsGateway.Application.Providers;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.IntegrationTests;

public sealed class ReconciliationTests
{
    [Fact]
    public async Task DeliveryWinsOverLaterWeakerEventsAndDuplicates()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        var appId = await QueueTests.CreateApplicationAsync(gateway, ct);
        await using var scope = gateway.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<SmsQueue>();
        var message = (await queue.EnqueueAsync(QueueTests.Command(appId, "check-delivery"), ct)).Message;
        var lease = await queue.TryClaimAsync(ct);
        Assert.NotNull(lease);
        var now = DateTime.UtcNow;
        var delivered = new ProviderStatusItem("unique-delivery", "fixture-9", SmsStatus.Delivered, now, 1, 2);
        var reconcile = scope.ServiceProvider.GetRequiredService<DeliveryReconciler>();
        await reconcile.StoreAsync(message.ProviderId, [delivered, delivered], ct);
        await reconcile.ApplyPendingAsync(10, ct);
        Assert.Equal(SmsStatus.Processing, message.Status);

        await queue.CompleteAsync(lease, new SmsProviderSendResult("fixture-9", SmsStatus.Accepted), null, ct);
        await reconcile.ApplyPendingAsync(10, ct);
        await reconcile.StoreAsync(message.ProviderId, [delivered,
            new ProviderStatusItem("late-failure", "fixture-9", SmsStatus.Failed, now.AddSeconds(1))], ct);
        await reconcile.ApplyPendingAsync(10, ct);

        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(2, await db.ProviderDeliveryEvents.CountAsync(ct));
        Assert.Equal(SmsStatus.Delivered, message.Status);
        Assert.Equal(2L, message.ActualCostMinorUnits);
        Assert.Null(message.FailedAt);
    }

    [Fact]
    public async Task MockPollingTransitionsProviderAcceptanceToDelivery()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        var appId = await QueueTests.CreateApplicationAsync(gateway, ct);
        await using var scope = gateway.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<SmsQueue>();
        var message = (await queue.EnqueueAsync(QueueTests.Command(appId, "mock-poll"), ct)).Message;

        Assert.True(await scope.ServiceProvider.GetRequiredService<SmsDispatcher>().DispatchOneAsync(ct));
        Assert.Equal(SmsStatus.Accepted, message.Status);
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        await db.SmsProviders.ExecuteUpdateAsync(update => update.SetProperty(x => x.StatusPolledAt, (DateTime?)null), ct);
        await scope.ServiceProvider.GetRequiredService<ProviderPolling>().PollAsync(ct);
        Assert.Equal(SmsStatus.Delivered, message.Status);
        Assert.NotNull(message.DeliveredAt);
    }
}
