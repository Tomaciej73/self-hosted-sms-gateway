using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;

namespace SmsGateway.IntegrationTests;

public sealed class DatabaseTests
{
    [Fact]
    public async Task StartupAppliesMigrationAndInitializesSettings()
    {
        await using var application = new GatewayFactory();
        await using var scope = application.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken));
        Assert.Single(await db.GatewaySettings.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Single(await db.UsagePolicies.ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DatabaseEnforcesIdempotencyWithinEachApplication()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var application = new GatewayFactory();
        await using var scope = application.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var appOne = new ClientApplication { Id = Guid.NewGuid(), Name = "First" };
        var appTwo = new ClientApplication { Id = Guid.NewGuid(), Name = "Second" };
        var provider = new SmsProvider { Id = Guid.NewGuid(), Name = "Fixture", Type = "mock" };
        db.AddRange(appOne, appTwo, provider);
        await db.SaveChangesAsync(ct);

        SmsMessage NewMessage(Guid applicationId) => new()
        {
            Id = Guid.NewGuid(), ClientApplicationId = applicationId, ProviderId = provider.Id,
            IdempotencyKey = "same", Recipient = "+12025550123", Message = "Fixture"
        };

        db.AddRange(NewMessage(appOne.Id), NewMessage(appTwo.Id));
        await db.SaveChangesAsync(ct);
        db.Add(NewMessage(appOne.Id));
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(ct));
    }
}
