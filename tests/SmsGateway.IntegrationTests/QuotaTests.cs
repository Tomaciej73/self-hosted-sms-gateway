using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmsGateway.Application.Providers;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.IntegrationTests;

public sealed class QuotaTests
{
    [Theory]
    [InlineData("DailyMessageLimit", "1", "message_limit")]
    [InlineData("DailyBudgetMinorUnits", "1", "budget_limit")]
    [InlineData("DailySegmentLimit", "1", "segment_limit")]
    [InlineData("MaxMessagesPerRecipient", "1", "recipient_limit")]
    public async Task ParallelRequestsMakeOneReservationAcrossAllApplications(string setting, string value, string error)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        gateway.Overrides[$"Gateway:GlobalPolicy:{setting}"] = value;
        using var first = ApiTests.ApiClient(gateway, await ApiTests.CreateCredentialAsync(gateway, ct));
        using var second = ApiTests.ApiClient(gateway, await ApiTests.CreateCredentialAsync(gateway, ct));
        var responses = await Task.WhenAll(ApiTests.SubmitAsync(first, "one", "Test", ct),
            ApiTests.SubmitAsync(second, "two", "Test", ct));
        try
        {
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Accepted);
            var rejected = Assert.Single(responses, x => x.StatusCode == HttpStatusCode.TooManyRequests);
            using var document = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync(ct));
            Assert.Equal(error, document.RootElement.GetProperty("code").GetString());
        }
        finally
        {
            foreach (var response in responses)
                response.Dispose();
        }
    }

    [Fact]
    public async Task AmbiguousOutcomeKeepsItsReservationWhileCancelledMessageReleasesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        gateway.Overrides["Gateway:GlobalPolicy:DailyBudgetMinorUnits"] = "1";
        var app = await QueueTests.CreateApplicationAsync(gateway, ct);
        await using var scope = gateway.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<SmsQueue>();
        var cancelled = await queue.EnqueueAsync(QueueTests.Command(app, "cancel"), ct);
        await queue.CancelAsync(app, cancelled.Message.Id, ct);
        var accepted = await queue.EnqueueAsync(QueueTests.Command(app, "ambiguous"), ct);
        var lease = await queue.TryClaimAsync(ct);
        Assert.NotNull(lease);
        Assert.Equal(accepted.Message.Id, lease.MessageId);
        await queue.CompleteAsync(lease, null, new SmsProviderException(ProviderFailureKind.Unknown, "timeout", "Fixture timeout."), ct);
        var error = await Assert.ThrowsAsync<GatewayException>(() => queue.EnqueueAsync(QueueTests.Command(app, "blocked"), ct));
        Assert.Equal("budget_limit", error.Code);
    }

    [Fact]
    public async Task CountryAndBlockedPrefixAreCheckedBeforeDispatch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        var app = await QueueTests.CreateApplicationAsync(gateway, ct);
        await using var scope = gateway.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<SmsQueue>();
        var command = QueueTests.Command(app, "blocked");
        var overseas = await Assert.ThrowsAsync<GatewayException>(() => queue.EnqueueAsync(command with
        {
            Recipient = "+420700000000"
        }, ct));
        Assert.Equal("recipient_not_allowed", overseas.Code);
        var entry = await queue.EnqueueAsync(command, ct);
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        await db.GatewaySettings.ExecuteUpdateAsync(update => update.SetProperty(x => x.BlockedRecipientPrefixes, "+4850"), ct);
        Assert.Null(await queue.TryClaimAsync(ct));
        var stored = await db.SmsMessages.AsNoTracking().SingleAsync(x => x.Id == entry.Message.Id, ct);
        Assert.Equal(SmsStatus.Failed, stored.Status);
        Assert.Equal(0, stored.AttemptCount);
    }

    [Fact]
    public async Task SchedulingBeforeAnExistingRecipientReservationChecksBothWindows()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        gateway.Overrides["Gateway:GlobalPolicy:MaxMessagesPerRecipient"] = "1";
        var app = await QueueTests.CreateApplicationAsync(gateway, ct);
        await using var scope = gateway.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<SmsQueue>();
        await queue.EnqueueAsync(QueueTests.Command(app, "future") with { ScheduledAt = DateTimeOffset.UtcNow.AddMinutes(2) }, ct);
        var error = await Assert.ThrowsAsync<GatewayException>(() => queue.EnqueueAsync(QueueTests.Command(app, "earlier"), ct));
        Assert.Equal("recipient_limit", error.Code);
    }
}
