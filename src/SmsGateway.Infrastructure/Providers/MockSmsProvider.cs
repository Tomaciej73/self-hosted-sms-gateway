using SmsGateway.Application;
using SmsGateway.Application.Providers;
using SmsGateway.Domain;

namespace SmsGateway.Infrastructure.Providers;

public sealed class MockSmsProvider(TimeProvider clock, GatewayOptions options) : ISmsProvider
{
    public string Type => "mock";
    public bool IsSimulation => true;
    public SmsProviderCapabilities Capabilities =>
        SmsProviderCapabilities.Send | SmsProviderCapabilities.Status | SmsProviderCapabilities.Health |
        SmsProviderCapabilities.SafeAmbiguousRetry;

    public string? ConfigurationProblem(SmsProvider provider) => null;

    public async Task<SmsProviderSendResult> SendAsync(
        SmsProvider provider, SmsProviderSendRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (options.MockSendDelayMilliseconds > 0)
            await Task.Delay(TimeSpan.FromMilliseconds(options.MockSendDelayMilliseconds), clock, cancellationToken);
        return new SmsProviderSendResult(
            $"mock-{request.MessageId:N}", SmsStatus.Accepted, request.EstimatedSegments,
            checked(provider.SegmentPriceMinorUnits * request.EstimatedSegments));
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
