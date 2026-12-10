using System.Text.Json.Serialization;

namespace SmsGateway.Domain;

public sealed class SmsProvider
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public bool Enabled { get; set; }
    public int Priority { get; set; }
    public string? BaseUrl { get; set; }
    public string? CredentialReference { get; set; }
    [JsonIgnore] public string? ProtectedApiKey { get; set; }
    [JsonIgnore] public string? ProtectedWebhookSecret { get; set; }
    [JsonIgnore] public string? ApiKeyPreview { get; set; }
    public long? SegmentPriceMinorUnits { get; set; }
    public string Currency { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string? StatusCursor { get; set; }
    public DateTime? StatusPolledAt { get; set; }
    public long? BalanceMinorUnits { get; set; }
    public DateTime? BalanceCheckedAt { get; set; }
}

public sealed class UsagePolicy
{
    public int Id { get; set; }
    public Guid? ClientApplicationId { get; set; }
    public bool Enabled { get; set; }
    public int? DailyMessageLimit { get; set; }
    public int? MonthlyMessageLimit { get; set; }
    public int? DailySegmentLimit { get; set; }
    public int? MonthlySegmentLimit { get; set; }
    public long? DailyBudgetMinorUnits { get; set; }
    public long? MonthlyBudgetMinorUnits { get; set; }
    public int? MaxSegmentsPerMessage { get; set; }
    public int? MaxMessagesPerRecipient { get; set; }
    public int RecipientRateLimitWindowSeconds { get; set; }
}

public sealed class GatewaySettings
{
    public int Id { get; set; } = 1;
    public bool SendingEnabled { get; set; }
    public bool DryRun { get; set; }
    public bool AllowTransliteration { get; set; }
    public int RetentionDays { get; set; }
    public int MaxQueueSize { get; set; }
    public int MaxMessageLength { get; set; }
    public int DefaultTtlSeconds { get; set; }
    public int MaxTtlSeconds { get; set; }
    public int MaxAttempts { get; set; }
    public int RetryBaseSeconds { get; set; }
    public int RetryMaxSeconds { get; set; }
    public string AllowedRecipientPrefixes { get; set; } = "";
    public string BlockedRecipientPrefixes { get; set; } = "";
}
