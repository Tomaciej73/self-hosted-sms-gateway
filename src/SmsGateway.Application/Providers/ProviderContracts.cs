using SmsGateway.Domain;

namespace SmsGateway.Application.Providers;

[Flags]
public enum SmsProviderCapabilities
{
    None = 0, Send = 1, Status = 2, Balance = 4, Usage = 8, Health = 16, Webhook = 32, SafeAmbiguousRetry = 64
}

public enum ProviderFailureKind
{
    Validation, Configuration, Authentication, RateLimited, InsufficientFunds, Temporary, Permanent, Unknown, Unsupported
}

public sealed class SmsProviderException(
    ProviderFailureKind kind,
    string code,
    string message,
    int? httpStatusCode = null,
    TimeSpan? retryAfter = null,
    string? providerMessageId = null) : Exception(message)
{
    public ProviderFailureKind Kind { get; } = kind;
    public string Code { get; } = code;
    public int? HttpStatusCode { get; } = httpStatusCode;
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public string? ProviderMessageId { get; } = providerMessageId;
    public bool CanRetry => Kind is ProviderFailureKind.RateLimited or ProviderFailureKind.Temporary;

    public static SmsProviderException Unsupported() => new(
        ProviderFailureKind.Unsupported, "capability_unavailable", "Dostawca nie udostępnia tej funkcji.");
}

public sealed record SmsProviderSendRequest(
    Guid ClientApplicationId,
    Guid MessageId,
    string Recipient,
    string Text,
    int EstimatedSegments,
    DateTime ExpiresAt)
{
    public string IdempotencyKey => ProviderIdentity.DeliveryKey(ClientApplicationId, MessageId);
}

public sealed record SmsProviderSendResult(
    string ProviderMessageId,
    SmsStatus Status,
    int? SegmentCount = null,
    long? CostMinorUnits = null,
    int? HttpStatusCode = null);

public sealed record ProviderStatusItem(
    string EventKey, string ProviderMessageId, SmsStatus Status, DateTime OccurredAt,
    int? SegmentCount = null, long? CostMinorUnits = null);

public sealed record ProviderStatusPage(IReadOnlyList<ProviderStatusItem> Items, string? Cursor);
public sealed record ProviderBalance(long AmountMinorUnits, string Currency);
public sealed record ProviderUsage(int? MessageCount, int? Segments, long? CostMinorUnits, string Currency);
public sealed record ProviderHealth(bool? Ready, string Code);

public interface ISmsProvider
{
    string Type { get; }
    bool IsSimulation { get; }
    SmsProviderCapabilities Capabilities { get; }
    string? ConfigurationProblem(SmsProvider provider);
    Task<SmsProviderSendResult> SendAsync(SmsProvider provider, SmsProviderSendRequest request, CancellationToken cancellationToken);
    Task<ProviderStatusPage> GetStatusAsync(
        SmsProvider provider, IReadOnlyList<string> providerMessageIds, string? cursor, CancellationToken cancellationToken)
        => throw SmsProviderException.Unsupported();
    Task<ProviderBalance> GetBalanceAsync(SmsProvider provider, CancellationToken cancellationToken)
        => throw SmsProviderException.Unsupported();
    Task<ProviderUsage> GetUsageAsync(SmsProvider provider, CancellationToken cancellationToken)
        => throw SmsProviderException.Unsupported();
    Task<ProviderHealth> CheckHealthAsync(SmsProvider provider, CancellationToken cancellationToken)
        => throw SmsProviderException.Unsupported();
}
