namespace SmsGateway.Domain;

public enum SmsStatus
{
    Pending, Processing, Accepted, Sent, Delivered, Failed, RetryScheduled, Unknown, Expired, Cancelled
}

public enum SmsEncoding { Gsm7, Unicode }

public enum AttemptOutcome { Processing, Accepted, Rejected, Retryable, Unknown }

public sealed class SmsMessage
{
    public Guid Id { get; set; }
    public Guid ClientApplicationId { get; set; }
    public ClientApplication ClientApplication { get; set; } = null!;
    public string IdempotencyKey { get; set; } = "";
    public string PayloadHash { get; set; } = "";
    public string? Recipient { get; set; }
    public string RecipientFingerprint { get; set; } = "";
    public string? Message { get; set; }
    public SmsEncoding Encoding { get; set; }
    public int EstimatedSegmentCount { get; set; }
    public int? ActualSegmentCount { get; set; }
    public long? EstimatedCostMinorUnits { get; set; }
    public long? ActualCostMinorUnits { get; set; }
    public string Currency { get; set; } = "";
    public Guid ProviderId { get; set; }
    public SmsProvider Provider { get; set; } = null!;
    public string? ProviderMessageId { get; set; }
    public SmsStatus Status { get; set; }
    public int AttemptCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ScheduledAt { get; set; }
    public DateTime? AcceptedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public DateTime? FailedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? NextRetryAt { get; set; }
    public string? LastErrorCode { get; set; }
    public string? LastErrorMessage { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTime? LeaseUntil { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime AccountingAt { get; set; }
    public bool CountsTowardQuota { get; set; }
    public bool IsSimulated { get; set; }
    public bool IsStandaloneTest { get; set; }
}

public sealed class SmsDeliveryAttempt
{
    public long Id { get; set; }
    public Guid SmsMessageId { get; set; }
    public Guid ProviderId { get; set; }
    public int AttemptNumber { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public int? HttpStatusCode { get; set; }
    public long? DurationMs { get; set; }
    public AttemptOutcome Outcome { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class SmsStatusChange
{
    public long Id { get; set; }
    public Guid SmsMessageId { get; set; }
    public DateTime Timestamp { get; set; }
    public SmsStatus Status { get; set; }
    public string Reason { get; set; } = "";
}

public sealed class ProviderDeliveryEvent
{
    public long Id { get; set; }
    public Guid ProviderId { get; set; }
    public string EventKey { get; set; } = "";
    public string ProviderMessageId { get; set; } = "";
    public SmsStatus Status { get; set; }
    public DateTime OccurredAt { get; set; }
    public DateTime ReceivedAt { get; set; }
    public DateTime? AppliedAt { get; set; }
    public int? SegmentCount { get; set; }
    public long? CostMinorUnits { get; set; }
}
