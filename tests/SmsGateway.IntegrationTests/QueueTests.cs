using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmsGateway.Application.Providers;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.IntegrationTests;

public sealed class QueueTests
{
    [Fact]
    public async Task PersistsQueueAndOnlyOneWorkerCanClaimAMessage()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = EnabledGateway();
        var appId = await CreateApplicationAsync(gateway, ct);
        await using var first = gateway.Services.CreateAsyncScope();
        var queue = first.ServiceProvider.GetRequiredService<SmsQueue>();
        var saved = await queue.EnqueueAsync(Command(appId, "first"), ct);
        var lease = await queue.TryClaimAsync(ct);
        Assert.NotNull(lease);
        Assert.Equal(saved.Message.Id, lease.MessageId);
        await using var second = gateway.Services.CreateAsyncScope();
        var otherQueue = second.ServiceProvider.GetRequiredService<SmsQueue>();
        Assert.Null(await otherQueue.TryClaimAsync(ct));

        await otherQueue.CompleteAsync(lease, new SmsProviderSendResult("fixture-accepted", SmsStatus.Accepted, 1, 1), null, ct);
        await queue.CompleteAsync(lease, null, new SmsProviderException(ProviderFailureKind.Unknown, "late", "Late result."), ct);
        var db = second.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var result = await db.SmsMessages.AsNoTracking().SingleAsync(ct);
        Assert.Equal(SmsStatus.Accepted, result.Status);
        Assert.Null(result.DeliveredAt);
        Assert.Single(await db.SmsDeliveryAttempts.AsNoTracking().ToListAsync(ct));
    }

    [Fact]
    public async Task RestartsRecoverSimulatedLeaseAndDoNotResendAmbiguousLiveLease()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = EnabledGateway();
        var appId = await CreateApplicationAsync(gateway, ct);
        Guid messageId;
        await using (var scope = gateway.Services.CreateAsyncScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<SmsQueue>();
            messageId = (await queue.EnqueueAsync(Command(appId, "interrupted"), ct)).Message.Id;
            Assert.NotNull(await queue.TryClaimAsync(ct));
        }

        await using (var scope = gateway.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var past = DateTime.UtcNow.AddSeconds(-1);
            await db.SmsMessages.ExecuteUpdateAsync(update => update.SetProperty(x => x.LeaseUntil, past), ct);
            var queue = scope.ServiceProvider.GetRequiredService<SmsQueue>();
            Assert.Equal(messageId, (await queue.TryClaimAsync(ct))?.MessageId);
            await db.SmsMessages.ExecuteUpdateAsync(update => update
                .SetProperty(x => x.LeaseUntil, past).SetProperty(x => x.IsSimulated, false), ct);
        }

        await using var restarted = gateway.Services.CreateAsyncScope();
        var restartedQueue = restarted.ServiceProvider.GetRequiredService<SmsQueue>();
        Assert.Null(await restartedQueue.TryClaimAsync(ct));
        var recorded = await restarted.ServiceProvider.GetRequiredService<GatewayDbContext>()
            .SmsMessages.AsNoTracking().SingleAsync(ct);
        Assert.Equal(SmsStatus.Unknown, recorded.Status);
        Assert.True(recorded.CountsTowardQuota);
        Assert.Equal(2, recorded.AttemptCount);
    }

    [Fact]
    public async Task ExpiredMessagesAreNeverDispatchedAndRetriesHonorRetryAfter()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = EnabledGateway();
        var appId = await CreateApplicationAsync(gateway, ct);
        await using var scope = gateway.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<SmsQueue>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var expired = await queue.EnqueueAsync(Command(appId, "expired"), ct);
        await db.Entry(expired.Message).ReloadAsync(ct);
        expired.Message.ExpiresAt = DateTime.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync(ct);
        var queued = await queue.EnqueueAsync(Command(appId, "rate-limited"), ct);
        var lease = await queue.TryClaimAsync(ct);
        Assert.NotNull(lease);
        Assert.Equal(queued.Message.Id, lease.MessageId);
        var now = DateTime.UtcNow;
        await queue.CompleteAsync(lease, null,
            new SmsProviderException(ProviderFailureKind.RateLimited, "rate_limited", "Too many requests.", 429, TimeSpan.FromSeconds(90)), ct);
        Assert.Null(await queue.TryClaimAsync(ct));
        Assert.Equal(SmsStatus.Expired, expired.Message.Status);
        Assert.False(expired.Message.CountsTowardQuota);
        Assert.Equal(SmsStatus.RetryScheduled, queued.Message.Status);
        Assert.True(queued.Message.NextRetryAt >= now.AddSeconds(89));
    }

    internal static GatewayFactory EnabledGateway()
    {
        var gateway = new GatewayFactory();
        gateway.Overrides["Gateway:Defaults:SendingEnabled"] = "true";
        return gateway;
    }

    internal static async Task<Guid> CreateApplicationAsync(GatewayFactory gateway, CancellationToken ct, string? name = null)
    {
        await using var scope = gateway.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var app = new ClientApplication
        {
            Id = Guid.NewGuid(), Name = name ?? Guid.NewGuid().ToString("N"), Enabled = true,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        db.ClientApplications.Add(app);
        await db.SaveChangesAsync(ct);
        return app.Id;
    }

    internal static SubmitSms Command(Guid appId, string key) => new(appId, key, "+48500000000", "Test lokalny");
}
