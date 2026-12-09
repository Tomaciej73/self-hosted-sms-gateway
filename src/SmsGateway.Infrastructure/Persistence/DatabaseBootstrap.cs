using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;

namespace SmsGateway.Infrastructure.Persistence;

public sealed class DatabaseBootstrap(GatewayDbContext db, StoragePaths paths, GatewayOptions options, TimeProvider clock)
{
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(paths.DataDirectory);
        await db.Database.MigrateAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL", cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await db.GatewaySettings.AnyAsync(cancellationToken))
            db.GatewaySettings.Add(options.Defaults);
        if (!await db.UsagePolicies.AnyAsync(policy => policy.ClientApplicationId == null, cancellationToken))
            db.UsagePolicies.Add(options.GlobalPolicy);
        foreach (var provider in options.InitialProviders)
        {
            if (await db.SmsProviders.AnyAsync(row => row.Name == provider.Name, cancellationToken))
                continue;
            provider.Id = Guid.NewGuid();
            provider.CreatedAt = provider.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            db.SmsProviders.Add(provider);
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
