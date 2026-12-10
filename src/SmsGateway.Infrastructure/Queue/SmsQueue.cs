using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;
using SmsGateway.Application.Providers;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Security;

namespace SmsGateway.Infrastructure.Queue;

public sealed class SmsQueue(
    GatewayDbContext db, GatewayOptions options, SmsProviderRegistry registry,
    SmsProviderResolver resolver, QuotaService quota, TimeProvider clock, PrivacyHashes hashes)
{
    public async Task<QueueReceipt> EnqueueAsync(
        SubmitSms request, CancellationToken cancellationToken, AdminSubmission? adminSubmission = null)
    {
        SubmissionRules.Validate(request);
        var oldFingerprint = SubmissionRules.Fingerprint(request);
        var fingerprint = hashes.Protect("payload", oldFingerprint);
        // Microsoft.Data.Sqlite opens a non-deferred write transaction by default.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var existing = await db.SmsMessages.AsNoTracking().SingleOrDefaultAsync(message =>
            message.ClientApplicationId == request.ClientApplicationId && message.IdempotencyKey == request.Key,
            cancellationToken);
        if (existing is not null)
        {
            if (existing.PayloadHash != fingerprint && existing.PayloadHash != oldFingerprint)
                throw new GatewayException(GatewayError.Conflict, "idempotency_conflict",
                    "Ten klucz idempotencji został już użyty dla innego żądania.");
            return new QueueReceipt(existing, true);
        }

        var settings = await db.GatewaySettings.AsNoTracking().SingleAsync(cancellationToken);
        var standaloneTest = adminSubmission?.Standalone == true;
        if (!settings.SendingEnabled && !standaloneTest)
            throw new GatewayException(GatewayError.Unavailable, "sending_disabled", "Wysyłka jest wyłączona.");
        if (adminSubmission is { Standalone: false } && settings.DryRun != adminSubmission.ExpectedSimulation)
            throw new GatewayException(GatewayError.Conflict, "sending_mode_changed", "Tryb wysyłki został zmieniony. Powtórz operację.");
        if (!await db.ClientApplications.AnyAsync(x => x.Id == request.ClientApplicationId && x.Enabled, cancellationToken))
            throw new GatewayException(GatewayError.NotFound, "application_unavailable", "Aplikacja jest niedostępna.");
        if (request.Text!.Length > settings.MaxMessageLength)
            throw SubmissionRules.Invalid("message_too_long", "Wiadomość jest za długa.");
        if (request.Transliterate && !settings.AllowTransliteration)
            throw SubmissionRules.Invalid("transliteration_disabled", "Transliteracja jest wyłączona.");
        var (scheduled, expires) = SubmissionRules.ResolveTimes(request, settings, now);

        var providers = await db.SmsProviders.AsNoTracking().ToListAsync(cancellationToken);
        var candidates = adminSubmission is null ? providers : providers.Where(x => x.Id == adminSubmission.ProviderId);
        var simulation = adminSubmission?.ExpectedSimulation ?? settings.DryRun;
        if (standaloneTest && !simulation)
            candidates = candidates.Where(x => x.ProtectedApiKey is not null);
        var provider = resolver.Resolve(candidates, simulation) ??
            throw new GatewayException(GatewayError.Unavailable, "provider_unavailable", "Brak skonfigurowanego dostawcy.");
        if (quota.CheckRoute(provider, settings, request.Recipient!) is { } routeError)
            throw routeError;
        if (await db.SmsMessages.CountAsync(message => message.ExpiresAt > now &&
                (message.Status == SmsStatus.Pending || message.Status == SmsStatus.RetryScheduled ||
                 message.Status == SmsStatus.Processing), cancellationToken) >= settings.MaxQueueSize)
            throw new GatewayException(GatewayError.Unavailable, "queue_full", "Kolejka wiadomości jest pełna.");

        var messageText = request.Transliterate ? SmsSegments.TransliteratePolish(request.Text) : request.Text;
        var estimate = SmsSegments.Estimate(messageText);
        var message = new SmsMessage
        {
            Id = Guid.NewGuid(), ClientApplicationId = request.ClientApplicationId,
            IdempotencyKey = request.Key!, PayloadHash = fingerprint, Recipient = request.Recipient,
            RecipientFingerprint = hashes.Protect("recipient", request.Recipient!),
            Message = messageText, Encoding = estimate.Encoding, EstimatedSegmentCount = estimate.Count,
            EstimatedCostMinorUnits = EstimateCost(provider, estimate.Count),
            Currency = provider.Currency, ProviderId = provider.Id, CreatedAt = now, ExpiresAt = expires,
            ScheduledAt = scheduled, NextRetryAt = scheduled, AccountingAt = scheduled,
            CountsTowardQuota = true, IsSimulated = simulation, IsStandaloneTest = standaloneTest
        };

        if (await quota.CheckAsync(message, scheduled, message.EstimatedCostMinorUnits, cancellationToken) is { } quotaError)
            throw quotaError;
        db.SmsMessages.Add(message);
        QueueTransitions.Change(db, message, SmsStatus.Pending, "queued", now);
        if (adminSubmission is null)
            QueueTransitions.Audit(db, "application", request.ClientApplicationId.ToString(), "message_queued", "message", message.Id.ToString(), now);
        else
            QueueTransitions.Audit(db, "admin", adminSubmission.ActorId, "manual_test_queued", "message", message.Id.ToString(), now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new QueueReceipt(message, false);
    }

    public async Task<SmsMessage> CancelAsync(Guid applicationId, Guid id, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var message = await db.SmsMessages.SingleOrDefaultAsync(x => x.Id == id && x.ClientApplicationId == applicationId,
            cancellationToken) ?? throw new GatewayException(GatewayError.NotFound, "message_not_found", "Wiadomość nie istnieje.");
        if (message.Status is not (SmsStatus.Pending or SmsStatus.RetryScheduled))
            throw new GatewayException(GatewayError.Conflict, "cannot_cancel", "Wiadomości nie można już anulować.");
        var now = clock.GetUtcNow().UtcDateTime;
        message.CountsTowardQuota = false;
        message.NextRetryAt = null;
        QueueTransitions.Change(db, message, SmsStatus.Cancelled, "cancelled_by_client", now);
        QueueTransitions.Audit(db, "application", applicationId.ToString(), "message_cancelled", "message", id.ToString(), now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return message;
    }

    public async Task<DispatchLease?> TryClaimAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var settings = await db.GatewaySettings.AsNoTracking().SingleAsync(cancellationToken);
        await RecoverExpiredLeasesAsync(settings, now, cancellationToken);

        var expired = await db.SmsMessages.Where(x =>
            (x.Status == SmsStatus.Pending || x.Status == SmsStatus.RetryScheduled) && x.ExpiresAt <= now)
            .OrderBy(x => x.ExpiresAt).Take(options.BatchSize).ToListAsync(cancellationToken);
        foreach (var row in expired)
            Expire(row, now);
        await db.SaveChangesAsync(cancellationToken);

        var providers = (await db.SmsProviders.AsNoTracking().ToListAsync(cancellationToken))
            .Where(provider => registry.Find(provider.Type) is { } implementation &&
                resolver.Eligible(provider, implementation.IsSimulation)).ToDictionary(provider => provider.Id);
        var ids = providers.Keys.ToArray();
        var message = await db.SmsMessages.Where(x =>
            (x.Status == SmsStatus.Pending || x.Status == SmsStatus.RetryScheduled) &&
            x.NextRetryAt <= now && x.ExpiresAt > now &&
            (x.IsStandaloneTest || settings.SendingEnabled && x.IsSimulated == settings.DryRun) &&
            x.ClientApplication.Enabled && ids.Contains(x.ProviderId))
            .OrderBy(x => x.NextRetryAt).ThenBy(x => x.Id).FirstOrDefaultAsync(cancellationToken);
        var lease = message is null ? null :
            await PrepareClaimAsync(message, providers[message.ProviderId], settings, now, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return lease;
    }

    public async Task CompleteAsync(
        DispatchLease lease, SmsProviderSendResult? receipt, SmsProviderException? failure,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var message = await db.SmsMessages.SingleOrDefaultAsync(x => x.Id == lease.MessageId &&
            x.Status == SmsStatus.Processing && x.LeaseToken == lease.Token, cancellationToken);
        if (message is null)
            return;

        var attempt = await FindAttemptAsync(message, cancellationToken);
        message.LeaseToken = null;
        message.LeaseUntil = null;
        message.LastErrorCode = failure?.Code;
        message.LastErrorMessage = failure?.Message;
        attempt.ErrorCode = failure?.Code;
        attempt.ErrorMessage = failure?.Message;
        attempt.HttpStatusCode = receipt?.HttpStatusCode ?? failure?.HttpStatusCode;
        FinishAttempt(attempt, now);

        if (receipt is { Status: SmsStatus.Accepted or SmsStatus.Sent or SmsStatus.Delivered } &&
            !string.IsNullOrWhiteSpace(receipt.ProviderMessageId) && receipt.ProviderMessageId.Length <= 128 &&
            receipt.SegmentCount is not <= 0 && receipt.CostMinorUnits is not < 0)
        {
            attempt.Outcome = AttemptOutcome.Accepted;
            message.ProviderMessageId = receipt.ProviderMessageId;
            message.ActualCostMinorUnits = receipt.CostMinorUnits;
            message.ActualSegmentCount = receipt.SegmentCount;
            message.AcceptedAt = now;
            if (receipt.Status == SmsStatus.Sent)
                message.SentAt = now;
            if (receipt.Status == SmsStatus.Delivered)
                message.DeliveredAt = now;
            QueueTransitions.Change(db, message, receipt.Status, "provider_acknowledged", now);
        }
        else
        {
            if (failure?.ProviderMessageId is { Length: > 0 and <= 128 } providerMessageId &&
                !await db.SmsMessages.AnyAsync(other => other.Id != message.Id && other.ProviderId == message.ProviderId &&
                    other.ProviderMessageId == providerMessageId, cancellationToken))
                message.ProviderMessageId = providerMessageId;

            await RecordFailureAsync(message, attempt, failure, now, cancellationToken);
            QueueTransitions.Audit(db, "worker", "queue", "provider_error", "message", message.Id.ToString(), now,
                message.LastErrorCode);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<DispatchLease?> PrepareClaimAsync(SmsMessage message, SmsProvider provider, GatewaySettings settings,
        DateTime now, CancellationToken cancellationToken)
    {
        var estimate = EstimateCost(provider, message.EstimatedSegmentCount);
        if (estimate is { } currentPrice && message.EstimatedCostMinorUnits is { } reserved)
            estimate = Math.Max(currentPrice, reserved);
        var error = quota.CheckRoute(provider, settings, message.Recipient!) ??
            await quota.CheckAsync(message, now, estimate, cancellationToken);
        if (error is null)
        {
            message.AccountingAt = now;
            message.EstimatedCostMinorUnits = estimate;
            return await ClaimAsync(message, provider, now, cancellationToken);
        }

        message.LastErrorCode = error.Code;
        message.LastErrorMessage = error.Message;
        var next = now.AddSeconds(settings.RetryBaseSeconds);
        if (error.Kind == GatewayError.Validation)
        {
            message.CountsTowardQuota = false;
            message.NextRetryAt = null;
            QueueTransitions.Change(db, message, SmsStatus.Failed, error.Code, now);
        }
        else if (next >= message.ExpiresAt)
            Expire(message, now);
        else
        {
            message.NextRetryAt = next;
            QueueTransitions.Change(db, message, SmsStatus.RetryScheduled, error.Code, now);
        }
        await db.SaveChangesAsync(cancellationToken);
        return null;
    }

    private static long? EstimateCost(SmsProvider provider, int segments) =>
        provider.SegmentPriceMinorUnits is { } price && price <= long.MaxValue / segments ? price * segments : null;

    private async Task<DispatchLease> ClaimAsync(SmsMessage message, SmsProvider provider, DateTime now, CancellationToken cancellationToken)
    {
        var token = Guid.NewGuid();
        message.LeaseToken = token;
        message.LeaseUntil = now.AddSeconds(options.LeaseSeconds);
        message.NextRetryAt = null;
        message.AttemptCount++;
        db.SmsDeliveryAttempts.Add(new SmsDeliveryAttempt
        {
            SmsMessageId = message.Id, ProviderId = message.ProviderId, AttemptNumber = message.AttemptCount,
            StartedAt = now, Outcome = AttemptOutcome.Processing
        });
        QueueTransitions.Change(db, message, SmsStatus.Processing, "leased", now);
        await db.SaveChangesAsync(cancellationToken);
        return new DispatchLease(message.Id, token, provider, new(
            message.ClientApplicationId, message.Id, message.Recipient!, message.Message!,
            message.EstimatedSegmentCount, message.ExpiresAt));
    }

    private async Task RecoverExpiredLeasesAsync(GatewaySettings settings, DateTime now, CancellationToken cancellationToken)
    {
        var abandoned = await db.SmsMessages.Where(x => x.Status == SmsStatus.Processing && x.LeaseUntil <= now)
            .Include(x => x.Provider).OrderBy(x => x.LeaseUntil).Take(options.BatchSize).ToListAsync(cancellationToken);
        foreach (var message in abandoned)
        {
            var attempt = await FindAttemptAsync(message, cancellationToken);
            FinishAttempt(attempt, now);
            attempt.Outcome = AttemptOutcome.Unknown;
            attempt.ErrorCode = message.LastErrorCode = "lease_expired";
            attempt.ErrorMessage = message.LastErrorMessage = "Proces zakończył się przed potwierdzeniem wyniku.";
            message.LeaseToken = null;
            message.LeaseUntil = null;
            var implementation = registry.Find(message.Provider.Type);
            if (message.IsSimulated && implementation?.Capabilities.HasFlag(SmsProviderCapabilities.SafeAmbiguousRetry) == true &&
                message.ExpiresAt > now && message.AttemptCount < settings.MaxAttempts)
            {
                message.NextRetryAt = now;
                QueueTransitions.Change(db, message, SmsStatus.RetryScheduled, "recover_simulation", now);
            }
            else
                QueueTransitions.Change(db, message, SmsStatus.Unknown, "lease_expired", now);
        }
    }

    private async Task RecordFailureAsync(
        SmsMessage message, SmsDeliveryAttempt attempt, SmsProviderException? failure, DateTime now, CancellationToken cancellationToken)
    {
        if (failure is null || failure.Kind == ProviderFailureKind.Unknown)
        {
            attempt.Outcome = AttemptOutcome.Unknown;
            message.LastErrorCode ??= "unknown_outcome";
            message.LastErrorMessage ??= "Dostawca nie potwierdził wyniku.";
            attempt.ErrorCode ??= message.LastErrorCode;
            attempt.ErrorMessage ??= message.LastErrorMessage;
            QueueTransitions.Change(db, message, SmsStatus.Unknown, message.LastErrorCode, now);
            return;
        }

        attempt.Outcome = failure.CanRetry ? AttemptOutcome.Retryable : AttemptOutcome.Rejected;
        var settings = await db.GatewaySettings.AsNoTracking().SingleAsync(cancellationToken);
        if (failure.Code == "ttl_elapsed")
            Expire(message, now);
        else if (failure.CanRetry && message.AttemptCount < settings.MaxAttempts)
        {
            var next = RetrySchedule.Next(now, settings, message.AttemptCount, failure.RetryAfter);
            if (next >= message.ExpiresAt)
                Expire(message, now);
            else
            {
                message.NextRetryAt = next;
                QueueTransitions.Change(db, message, SmsStatus.RetryScheduled, failure.Code, now);
            }
        }
        else
        {
            message.CountsTowardQuota = false;
            QueueTransitions.Change(db, message, SmsStatus.Failed, failure.Code, now);
        }
    }

    private Task<SmsDeliveryAttempt> FindAttemptAsync(SmsMessage message, CancellationToken cancellationToken) =>
        db.SmsDeliveryAttempts.SingleAsync(x => x.SmsMessageId == message.Id && x.AttemptNumber == message.AttemptCount,
            cancellationToken);

    private static void FinishAttempt(SmsDeliveryAttempt attempt, DateTime now)
    {
        attempt.CompletedAt = now;
        attempt.DurationMs = (long)Math.Max(0, (now - attempt.StartedAt).TotalMilliseconds);
    }

    private void Expire(SmsMessage message, DateTime now)
    {
        message.CountsTowardQuota = false;
        message.NextRetryAt = null;
        QueueTransitions.Change(db, message, SmsStatus.Expired, "ttl_elapsed", now);
    }
}
