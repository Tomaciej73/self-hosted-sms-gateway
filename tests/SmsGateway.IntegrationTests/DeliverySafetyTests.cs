using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmsGateway.Application.Providers;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.IntegrationTests;

public sealed class DeliverySafetyTests
{
    [Fact]
    public async Task SwitchHaltsDispatchAndRejectsNewMessages()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        var app = await QueueTests.CreateApplicationAsync(gateway, ct);
        await using var scope = gateway.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<SmsQueue>();
        var command = QueueTests.Command(app, "accepted-prior-to-disable");
        var queued = await queue.EnqueueAsync(command, ct);
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        await db.GatewaySettings.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SendingEnabled, false), ct);
        Assert.Null(await queue.TryClaimAsync(ct));
        Assert.Equal(queued.Message.Id, (await queue.EnqueueAsync(command, ct)).Message.Id);
        var error = await Assert.ThrowsAsync<GatewayException>(() =>
            queue.EnqueueAsync(QueueTests.Command(app, "after-disable"), ct));
        Assert.Equal("sending_disabled", error.Code);
        Assert.Empty(await db.SmsDeliveryAttempts.ToListAsync(ct));
    }

    [Fact]
    public async Task InvalidNumberAndExpiredApiCredentialAreRejected()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        var credential = await ApiTests.CreateCredentialAsync(gateway, ct);
        using var client = ApiTests.ApiClient(gateway, credential);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/messages")
        {
            Content = JsonContent.Create(new { recipient = "1234", message = "Fixture" })
        };
        request.Headers.Add("Idempotency-Key", "fixture-invalid-number");
        using var invalid = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        await using var scope = gateway.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var past = DateTime.UtcNow.AddMinutes(-1);
        await db.ApiCredentials.Where(row => row.Id == credential.Id).ExecuteUpdateAsync(setters =>
            setters.SetProperty(row => row.ExpiresAt, past), ct);
        using var expired = await client.GetAsync("/api/v1/messages", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Empty(await db.SmsMessages.ToListAsync(ct));
    }

    [Fact]
    public async Task ConfirmedCostReplacesTheEstimateAndAffectsNextReservation()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        gateway.Overrides["Gateway:GlobalPolicy:DailyBudgetMinorUnits"] = "3";
        var app = await QueueTests.CreateApplicationAsync(gateway, ct);
        await using var scope = gateway.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<SmsQueue>();
        await queue.EnqueueAsync(QueueTests.Command(app, "cost-fixture"), ct);
        var lease = await queue.TryClaimAsync(ct);
        Assert.NotNull(lease);
        await queue.CompleteAsync(lease, new SmsProviderSendResult("priced-fixture", SmsStatus.Accepted, 1, 2), null, ct);
        await queue.EnqueueAsync(QueueTests.Command(app, "last-budget-unit"), ct);
        var error = await Assert.ThrowsAsync<GatewayException>(() => queue.EnqueueAsync(QueueTests.Command(app, "over"), ct));
        Assert.Equal("budget_limit", error.Code);
    }

    [Fact]
    public async Task SignedDeliveryCallbacksAreValidatedDeduplicatedAndMonotone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        gateway.ConfigureFixtureServices = services => services.AddSingleton<ISmsProvider, FixtureWebhookProvider>();
        var current = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var previous = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        gateway.Overrides["Gateway:Credentials:fixture-webhook:WebhookSecret"] = current;
        gateway.Overrides["Gateway:Credentials:fixture-webhook:PreviousWebhookSecret"] = previous;
        gateway.Overrides["Gateway:Credentials:fixture-webhook:PreviousWebhookSecretUntil"] = DateTimeOffset.UtcNow.AddMinutes(2).ToString("O");
        var app = await QueueTests.CreateApplicationAsync(gateway, ct);
        await using var scope = gateway.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<GatewayDbContext>();
        await db.SmsProviders.Where(row => row.Type == "mock").ExecuteUpdateAsync(setters => setters
            .SetProperty(row => row.Type, "fixture-webhook").SetProperty(row => row.CredentialReference, "fixture-webhook"), ct);
        var message = (await services.GetRequiredService<SmsQueue>().EnqueueAsync(QueueTests.Command(app, "webhook"), ct)).Message;
        Assert.True(await services.GetRequiredService<SmsDispatcher>().DispatchOneAsync(ct));

        using var client = gateway.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var now = DateTime.UtcNow;
        var delivered = new ProviderStatusItem("delivery", "webhook-fixture", SmsStatus.Delivered, now, 1, 1);
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(delivered, "incorrect"));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(delivered with { OccurredAt = now.AddDays(-2) }, current));
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(delivered, previous));
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(delivered, current));
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(delivered with
        {
            EventKey = "earlier", Status = SmsStatus.Sent, OccurredAt = now.AddSeconds(-1)
        }, current));
        await services.GetRequiredService<DeliveryReconciler>().ApplyPendingAsync(10, ct);

        Assert.Equal(2, await db.ProviderDeliveryEvents.CountAsync(ct));
        Assert.Equal(SmsStatus.Delivered, message.Status);

        async Task<HttpStatusCode> PostAsync(ProviderStatusItem item, string secret)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(item);
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/webhooks/{message.ProviderId}")
            {
                Content = new ByteArrayContent(bytes)
            };
            request.Headers.Add("X-Webhook-Signature", "sha256=" +
                Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), bytes)));
            using var response = await client.SendAsync(request, ct);
            return response.StatusCode;
        }
    }

    private sealed class FixtureWebhookProvider : ISmsProvider, ISmsWebhookProvider
    {
        public string Type => "fixture-webhook";
        public bool IsSimulation => true;
        public bool HasSignedEventTimestamp => true;
        public SmsProviderCapabilities Capabilities => SmsProviderCapabilities.Send | SmsProviderCapabilities.Webhook;
        public string? ConfigurationProblem(SmsProvider provider) => null;
        public Task<SmsProviderSendResult> SendAsync(SmsProvider provider, SmsProviderSendRequest request, CancellationToken ct) =>
            Task.FromResult(new SmsProviderSendResult("webhook-fixture", SmsStatus.Accepted));

        public IReadOnlyList<ProviderStatusItem> DecodeWebhook(ReadOnlyMemory<byte> signedBody) =>
            [JsonSerializer.Deserialize<ProviderStatusItem>(signedBody.Span) ?? throw new JsonException()];
    }
}
