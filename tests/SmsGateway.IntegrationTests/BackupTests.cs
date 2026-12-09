using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmsGateway.Application;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.IntegrationTests;

public sealed class BackupTests
{
    [Fact]
    public async Task BackupCapturesWalAndRestoreDisablesSendingAndQuarantinesLiveWork()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        var app = await QueueTests.CreateApplicationAsync(gateway, ct, "Backup fixture");
        await using var scope = gateway.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var queue = services.GetRequiredService<SmsQueue>();
        await queue.EnqueueAsync(QueueTests.Command(app, "old-live"), ct);
        var original = services.GetRequiredService<GatewayDbContext>();
        await original.Database.OpenConnectionAsync(ct);
        await original.SmsMessages.ExecuteUpdateAsync(setter => setter.SetProperty(row => row.IsSimulated, false), ct);

        var backup = services.GetRequiredService<DatabaseMaintenance>();
        const string snapshot = "fixture.sqlite";
        await backup.BackupAsync(snapshot, ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backup.BackupAsync(snapshot, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => backup.RestoreAsync(snapshot, ct));
        var target = new StoragePaths(new GatewayOptions
        {
            DataDirectory = "restored", KeyDirectory = "restored-keys", BackupDirectory = "backups",
            DatabaseFile = "restored.sqlite", DatabaseTimeoutSeconds = 5
        }, gateway.DirectoryPath, false);
        var restore = new DatabaseMaintenance(target, TimeProvider.System);
        await restore.RestoreAsync(snapshot, ct);

        await using var db = new GatewayDbContext(new DbContextOptionsBuilder<GatewayDbContext>()
            .UseSqlite(target.ConnectionString).Options);
        Assert.Equal("Backup fixture", (await db.ClientApplications.SingleAsync(ct)).Name);
        Assert.False((await db.GatewaySettings.SingleAsync(ct)).SendingEnabled);
        var row = await db.SmsMessages.SingleAsync(ct);
        Assert.Equal(SmsStatus.Unknown, row.Status);
        Assert.True(row.CountsTowardQuota);
        Assert.Equal("restored_snapshot", row.LastErrorCode);
        Assert.Equal("snapshot_restored", (await db.AuditEvents.OrderBy(x => x.Id).LastAsync(ct)).EventType);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backup.BackupAsync("../escape.sqlite", ct));
    }
}
