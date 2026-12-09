using SmsGateway.Application.Providers;
using SmsGateway.Domain;

namespace SmsGateway.Infrastructure.Providers;

public sealed class MockSmsProvider(TimeProvider clock) : ISmsProvider
{
    public string Type => "mock";
    public bool IsSimulation => true;
    public SmsProviderCapabilities Capabilities =>
        SmsProviderCapabilities.Send | SmsProviderCapabilities.Status | SmsProviderCapabilities.Health |
        SmsProviderCapabilities.SafeAmbiguousRetry;

    public string? ConfigurationProblem(SmsProvider provider) => null;

    public Task<SmsProviderSendResult> SendAsync(
        SmsProvider provider, SmsProviderSendRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SmsProviderSendResult(
            $"mock-{request.MessageId:N}", SmsStatus.Accepted, request.EstimatedSegments,
            checked(provider.SegmentPriceMinorUnits * request.EstimatedSegments)));
    }

    public Task<ProviderStatusPage> GetStatusAsync(
        SmsProvider provider, IReadOnlyList<string> providerMessageIds, string? cursor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = clock.GetUtcNow().UtcDateTime;
        var items = providerMessageIds.Select(id => new ProviderStatusItem($"{id}:delivered", id, SmsStatus.Delivered, now));
        return Task.FromResult(new ProviderStatusPage(items.ToArray(), cursor));
    }

    public Task<ProviderHealth> CheckHealthAsync(SmsProvider provider, CancellationToken cancellationToken) =>
        Task.FromResult(new ProviderHealth(true, "simulation"));
}
