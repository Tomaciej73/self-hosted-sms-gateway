using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.Infrastructure.Administration;

public sealed record RetentionResult(int Redacted, int Removed);

public sealed class RetentionService(GatewayDbContext db, GatewayOptions options, TimeProvider clock)
{
    public async Task<RetentionResult> ApplyAsync(string? actor, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var days = await db.GatewaySettings.AsNoTracking().Select(settings => settings.RetentionDays).SingleAsync(ct);
        var contentCutoff = now.AddDays(-days);
        var metadataCutoff = now.AddDays(-options.HistoryRetentionDays);
        var monthStart = now.Date.AddDays(1 - now.Day);
        var recipientWindow = await db.UsagePolicies.MaxAsync(row => (int?)row.RecipientRateLimitWindowSeconds, ct) ?? 0;
        var accountingCutoff = now.AddSeconds(-recipientWindow);
        if (monthStart < accountingCutoff)
            accountingCutoff = monthStart;

        var closedForSending = db.SmsMessages.Where(row => row.Status == SmsStatus.Accepted ||
            row.Status == SmsStatus.Sent || row.Status == SmsStatus.Delivered || row.Status == SmsStatus.Failed ||
            row.Status == SmsStatus.Unknown || row.Status == SmsStatus.Expired || row.Status == SmsStatus.Cancelled);
        var redacted = await closedForSending.Where(row => row.CreatedAt < contentCutoff &&
                (row.Recipient != null || row.Message != null))
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Recipient, (string?)null)
                .SetProperty(row => row.Message, (string?)null), ct);
        var removed = await closedForSending.Where(row => row.UpdatedAt < metadataCutoff &&
            row.AccountingAt < accountingCutoff && row.ExpiresAt < metadataCutoff).ExecuteDeleteAsync(ct);
        var replayCutoff = now.AddSeconds(-(double)options.WebhookMaxAgeSeconds - options.WebhookClockSkewSeconds);
        var eventsCutoff = metadataCutoff < replayCutoff ? metadataCutoff : replayCutoff;
        await db.ProviderDeliveryEvents.Where(row => row.ReceivedAt < eventsCutoff).ExecuteDeleteAsync(ct);
        await db.AuditEvents.Where(row => row.Timestamp < metadataCutoff).ExecuteDeleteAsync(ct);
        await db.EmailMessages.Where(row => row.State == EmailState.Queued && row.ExpiresAt <= now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.State, EmailState.Expired)
                .SetProperty(row => row.ResultCode, "expired")
                .SetProperty(row => row.ProtectedPayload, (byte[]?)null), ct);
        await db.EmailMessages.Where(row => row.State == EmailState.Sending && row.LeaseUntil <= now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.State, EmailState.Unknown)
                .SetProperty(row => row.ResultCode, "interrupted")
                .SetProperty(row => row.LeaseUntil, (DateTime?)null)
                .SetProperty(row => row.ProtectedPayload, (byte[]?)null), ct);
        await db.EmailMessages.Where(row => row.EnqueuedAt < metadataCutoff && row.EnqueuedAt < now.Date &&
            row.State != EmailState.Queued && row.State != EmailState.Sending).ExecuteDeleteAsync(ct);
        if (actor is not null)
        {
            QueueTransitions.Audit(db, "admin", actor, "retention_applied", "settings", "retention", now);
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return new RetentionResult(redacted, removed);
    }
}
