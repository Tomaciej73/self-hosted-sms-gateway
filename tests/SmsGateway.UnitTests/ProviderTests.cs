using SmsGateway.Application;
using SmsGateway.Application.Providers;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Providers;

namespace SmsGateway.UnitTests;

public sealed class ProviderTests
{
    [Fact]
    public async Task MockIsDeterministicAndReportsOnlySupportedCapabilities()
    {
        var ct = TestContext.Current.CancellationToken;
        ISmsProvider provider = new MockSmsProvider(TimeProvider.System, new());
        var settings = new SmsProvider { SegmentPriceMinorUnits = 2 };
        var request = new SmsProviderSendRequest(Guid.NewGuid(), Guid.NewGuid(), "+12025550123", "Example", 2,
            DateTime.UtcNow.AddMinutes(1));

        var first = await provider.SendAsync(settings, request, ct);
        var second = await provider.SendAsync(settings, request, ct);

        Assert.Equal(first, second);
        Assert.Equal(SmsStatus.Accepted, first.Status);
        Assert.Equal(4L, first.CostMinorUnits);
        Assert.False(provider.Capabilities.HasFlag(SmsProviderCapabilities.Balance));
        var error = await Assert.ThrowsAsync<SmsProviderException>(() => provider.GetBalanceAsync(settings, ct));
        Assert.Equal(ProviderFailureKind.Unsupported, error.Kind);
    }

    [Fact]
    public void ResolverUsesPriorityAndSeparatesSimulation()
    {
        var mock = new MockSmsProvider(TimeProvider.System, new());
        var disabled = new SmsProvider { Type = mock.Type, Enabled = false, Priority = 1 };
        var lower = new SmsProvider { Type = mock.Type, Enabled = true, Priority = 20 };
        var higher = new SmsProvider { Type = mock.Type, Enabled = true, Priority = 10 };
        var resolver = new SmsProviderResolver(new SmsProviderRegistry([mock]), new GatewayOptions());

        Assert.Same(higher, resolver.Resolve([disabled, lower, higher], dryRun: true));
        Assert.Null(resolver.Resolve([disabled, lower, higher], dryRun: false));
    }
}
