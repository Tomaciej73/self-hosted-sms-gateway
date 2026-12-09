using Microsoft.EntityFrameworkCore;
using SmsGateway.Application.Providers;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;

namespace SmsGateway.Infrastructure.Queue;

public sealed class DeliveryReconciler(GatewayDbContext db, TimeProvider clock)
{
    public async Task StoreAsync(Guid providerId, IReadOnlyList<ProviderStatusItem> items,
        CancellationToken cancellationToken, ProviderStatusPage? polledPage = null, DateTime? previousPoll = null)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var provider = await db.SmsProviders.SingleOrDefaultAsync(x => x.Id == providerId && x.Enabled, cancellationToken);
        if (provider is null || polledPage is not null && provider.StatusPolledAt != previousPoll)
            return;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            Validate(item);
            if (!seen.Add(item.EventKey) || await db.ProviderDeliveryEvents.AnyAsync(
                    x => x.ProviderId == providerId && x.EventKey == item.EventKey, cancellationToken))
                continue;
            db.ProviderDeliveryEvents.Add(new ProviderDeliveryEvent
            {
                ProviderId = providerId, EventKey = item.EventKey, ProviderMessageId = item.ProviderMessageId,
                Status = item.Status, OccurredAt = item.OccurredAt, ReceivedAt = now,
                CostMinorUnits = item.CostMinorUnits, SegmentCount = item.SegmentCount
            });
        }
        if (polledPage is not null)
        {
            provider.StatusPolledAt = now;
            provider.StatusCursor = polledPage.Cursor;
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task ApplyPendingAsync(int batchSize, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var changes = await db.ProviderDeliveryEvents
            .Where(item => item.AppliedAt == null && db.SmsMessages.Any(message => message.ProviderId == item.ProviderId &&
                message.ProviderMessageId == item.ProviderMessageId))
            .OrderBy(item => item.OccurredAt).ThenBy(item => item.Id).Take(batchSize).ToListAsync(cancellationToken);
        foreach (var change in changes)
        {
            var message = await db.SmsMessages.SingleAsync(x => x.ProviderId == change.ProviderId &&
                x.ProviderMessageId == change.ProviderMessageId, cancellationToken);
            change.AppliedAt = now;
            if (!CanAdvance(message.Status, change.Status))
                continue;
            if (change.Status == SmsStatus.Accepted)
                message.AcceptedAt ??= change.OccurredAt;
            if (change.Status == SmsStatus.Sent)
                message.SentAt ??= change.OccurredAt;
            if (change.Status == SmsStatus.Delivered)
                message.DeliveredAt ??= change.OccurredAt;
            if (change.Status == SmsStatus.Failed)
                message.FailedAt ??= change.OccurredAt;
            message.ActualCostMinorUnits = change.CostMinorUnits ?? message.ActualCostMinorUnits;
            message.ActualSegmentCount = change.SegmentCount ?? message.ActualSegmentCount;
            QueueTransitions.Change(db, message, change.Status, "provider_update", now);
        }
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static bool CanAdvance(SmsStatus current, SmsStatus next) => current switch
    {
        SmsStatus.Accepted => next is SmsStatus.Sent or SmsStatus.Delivered or SmsStatus.Failed,
        SmsStatus.Sent => next is SmsStatus.Delivered or SmsStatus.Failed,
        SmsStatus.Unknown => next is SmsStatus.Accepted or SmsStatus.Sent or SmsStatus.Delivered or SmsStatus.Failed,
        SmsStatus.Failed => next is SmsStatus.Delivered,
        _ => false
    };

    private static void Validate(ProviderStatusItem item)
    {
        if (string.IsNullOrWhiteSpace(item.EventKey) || item.EventKey.Length > 256 ||
            string.IsNullOrWhiteSpace(item.ProviderMessageId) || item.ProviderMessageId.Length > 128 ||
            item.Status is not (SmsStatus.Accepted or SmsStatus.Sent or SmsStatus.Delivered or SmsStatus.Failed) ||
            item.OccurredAt.Kind != DateTimeKind.Utc || item.SegmentCount is <= 0 || item.CostMinorUnits is < 0)
            throw SubmissionRules.Invalid("invalid_provider_event", "Zdarzenie dostawcy ma nieprawidłowy format.");
    }
}
