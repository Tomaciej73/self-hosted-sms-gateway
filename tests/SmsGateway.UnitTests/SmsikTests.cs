using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using SmsGateway.Application;
using SmsGateway.Application.Providers;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Providers;

namespace SmsGateway.UnitTests;

public sealed class SmsikTests
{
    [Fact]
    public async Task UsesPublicOpenApiProfileAndStableIdempotency()
    {
        var keys = new List<string>();
        var ct = TestContext.Current.CancellationToken;
        using var fixture = new Fixture(async request =>
        {
            Assert.Equal("https://smsik.example.test/api/v1/sms/send", request.RequestUri!.AbsoluteUri);
            Assert.Equal("fixture-secret", Assert.Single(request.Headers.GetValues("X-API-Key")));
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var body = document.RootElement;
            Assert.Equal("+48500000000", body.GetProperty("to_number").GetString());
            Assert.False(body.TryGetProperty("to", out _));
            Assert.False(body.TryGetProperty("sender", out _));
            keys.Add(body.GetProperty("idempotency_key").GetString()!);
            return JsonResponse(200, """{"id":42,"status":"queued","to_number":"+48500000000","price_grosze":2}""");
        });

        var result = await fixture.Provider.SendAsync(fixture.Settings, fixture.Payload, ct);
        await fixture.Provider.SendAsync(fixture.Settings, fixture.Payload, ct);

        Assert.Equal("42", result.ProviderMessageId);
        Assert.Equal(SmsStatus.Accepted, result.Status);
        Assert.Equal(2L, result.CostMinorUnits);
        Assert.Equal(64, keys[0].Length);
        Assert.Equal(keys[0], keys[1]);
    }

    [Theory]
    [InlineData("scheduled", SmsStatus.Accepted)]
    [InlineData("sent", SmsStatus.Sent)]
    [InlineData("delivered", SmsStatus.Delivered)]
    public async Task RecordsSmsikAcknowledgementsBeyondQueued(string status, SmsStatus expected)
    {
        using var fixture = new Fixture(_ => Task.FromResult(JsonResponse(200,
            JsonSerializer.Serialize(new { id = "42", status, to = "+48500000000", parts = 1, price_grosze = 2 }))));

        var result = await fixture.Provider.SendAsync(fixture.Settings, fixture.Payload, TestContext.Current.CancellationToken);

        Assert.Equal("42", result.ProviderMessageId);
        Assert.Equal(expected, result.Status);
        Assert.Equal(1, result.SegmentCount);
        Assert.Equal(2L, result.CostMinorUnits);
    }

    [Fact]
    public async Task RetainsProviderIdForAnUnrecognizedStatus()
    {
        using var fixture = new Fixture(_ => Task.FromResult(JsonResponse(200, """{"sms_id":42,"status":"pending"}""")));

        var error = await Assert.ThrowsAsync<SmsProviderException>(() =>
            fixture.Provider.SendAsync(fixture.Settings, fixture.Payload, TestContext.Current.CancellationToken));

        Assert.Equal(ProviderFailureKind.Unknown, error.Kind);
        Assert.Equal("42", error.ProviderMessageId);
        Assert.False(error.CanRetry);
    }

    [Fact]
    public async Task RefusesToAssociateAReceiptForADifferentRecipient()
    {
        using var fixture = new Fixture(_ => Task.FromResult(JsonResponse(200,
            """{"id":42,"status":"queued","to_number":"+48500000001"}""")));

        var error = await Assert.ThrowsAsync<SmsProviderException>(() =>
            fixture.Provider.SendAsync(fixture.Settings, fixture.Payload, TestContext.Current.CancellationToken));

        Assert.Equal(ProviderFailureKind.Unknown, error.Kind);
        Assert.Null(error.ProviderMessageId);
    }

    [Theory]
    [InlineData("sms.sent", SmsStatus.Sent)]
    [InlineData("sms.delivered", SmsStatus.Delivered)]
    [InlineData("sms.failed", SmsStatus.Failed)]
    public void ReadsDocumentedWebhookEvents(string eventName, SmsStatus expected)
    {
        using var fixture = new Fixture(_ => throw new InvalidOperationException("Request must stay local."));
        var timestamp = DateTimeOffset.Parse("2026-11-04T09:15:32.123456+00:00", System.Globalization.CultureInfo.InvariantCulture);
        var body = JsonSerializer.SerializeToUtf8Bytes(
            new { @event = eventName, timestamp, data = new { sms_id = 42, price_grosze = 2 } });

        var item = Assert.Single(fixture.Provider.DecodeWebhook(body));

        Assert.Equal("42", item.ProviderMessageId);
        Assert.Equal(expected, item.Status);
        Assert.Equal(timestamp.UtcDateTime, item.OccurredAt);
        Assert.Equal(DateTimeKind.Utc, item.OccurredAt.Kind);
        Assert.Equal(2L, item.CostMinorUnits);
    }

    [Theory]
    [InlineData(402, ProviderFailureKind.InsufficientFunds)]
    [InlineData(429, ProviderFailureKind.RateLimited)]
    [InlineData(500, ProviderFailureKind.Unknown)]
    [InlineData(409, ProviderFailureKind.Unknown)]
    [InlineData(200, ProviderFailureKind.Unknown)]
    public async Task ClassifiesFailuresWithoutTrustingUnconfirmedFields(int responseStatus, ProviderFailureKind kind)
    {
        using var fixture = new Fixture(_ =>
        {
            var response = JsonResponse(responseStatus, """{"unexpected":"untrusted-provider-body"}""");
            if (responseStatus == 429)
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
            return Task.FromResult(response);
        });

        var error = await Assert.ThrowsAsync<SmsProviderException>(() =>
            fixture.Provider.SendAsync(fixture.Settings, fixture.Payload, TestContext.Current.CancellationToken));

        Assert.Equal(kind, error.Kind);
        Assert.DoesNotContain("untrusted-provider-body", error.Message);
        if (responseStatus == 429)
            Assert.Equal(TimeSpan.FromSeconds(60), error.RetryAfter);
    }

    [Theory]
    [InlineData("+4850000000")]
    [InlineData("+48220000000")]
    [InlineData("+420700000000")]
    public async Task RefusesNumbersOutsideTheDocumentedSmsikProfile(string number)
    {
        using var fixture = new Fixture(_ => throw new InvalidOperationException("Request must stay local."));
        var error = await Assert.ThrowsAsync<SmsProviderException>(() =>
            fixture.Provider.SendAsync(fixture.Settings, fixture.Payload with { Recipient = number }, TestContext.Current.CancellationToken));
        Assert.Equal("smsik_payload_rejected", error.Code);
    }

    [Fact]
    public async Task RefusesToAssignSmsikPricesToAnotherCurrency()
    {
        using var fixture = new Fixture(_ => throw new InvalidOperationException("Request must stay local."));
        fixture.Settings.Currency = "EUR";
        var error = await Assert.ThrowsAsync<SmsProviderException>(() =>
            fixture.Provider.SendAsync(fixture.Settings, fixture.Payload, TestContext.Current.CancellationToken));
        Assert.Equal("smsik_currency_mismatch", error.Code);
    }

    [Fact]
    public async Task TimeoutIsAmbiguousAndNeverAutomaticallyRetriedByTheAdapter()
    {
        using var fixture = new Fixture(_ => throw new TaskCanceledException());
        var error = await Assert.ThrowsAsync<SmsProviderException>(() =>
            fixture.Provider.SendAsync(fixture.Settings, fixture.Payload, TestContext.Current.CancellationToken));

        Assert.Equal(ProviderFailureKind.Unknown, error.Kind);
        Assert.Equal("smsik_timeout", error.Code);
        Assert.False(error.CanRetry);
    }

    [Theory]
    [InlineData("http://smsik.example.test/api/v1")]
    [InlineData("https://smsik.example.test.evil.test/api/v1")]
    [InlineData("https://smsik.example.test@internal.test/api/v1")]
    [InlineData("https://smsik.example.test:8080/api/v1")]
    [InlineData("https://smsik.example.test/api/v1?query=1")]
    public void RejectsUnapprovedOrInsecureEndpoints(string url) =>
        Assert.False(SmsikProvider.IsAllowedBaseUrl(url, ["smsik.example.test"]));

    private static HttpResponseMessage JsonResponse(int code, string content) => new((HttpStatusCode)code)
    {
        Content = new StringContent(content, Encoding.UTF8, "application/json")
    };

    private sealed class Fixture : IHttpClientFactory, IDisposable
    {
        private readonly Handler handler;
        public SmsikProvider Provider { get; }
        public SmsProvider Settings { get; } = new()
        {
            BaseUrl = "https://smsik.example.test/api/v1", CredentialReference = "fixture", Currency = "PLN"
        };
        public SmsProviderSendRequest Payload { get; } = new(Guid.NewGuid(), Guid.NewGuid(), "+48500000000", "Test",
            1, DateTime.UtcNow.AddMinutes(2));

        public Fixture(Func<HttpRequestMessage, Task<HttpResponseMessage>> send)
        {
            handler = new Handler(send);
            var options = new GatewayOptions
            {
                AllowLiveProviders = true,
                Smsik = new SmsikOptions
                {
                    ContractApproved = true, AllowedHosts = ["smsik.example.test"], RecipientPrefixes = ["+485", "+486", "+487", "+488"],
                    RecipientLength = 12, MaxMessageLength = 1600
                }
            };
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Gateway:Credentials:fixture:ApiKey"] = "fixture-secret" }).Build();
            var secrets = new ProviderSecrets(configuration, new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
            Provider = new SmsikProvider(this, options, secrets, TimeProvider.System);
        }

        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
        public void Dispose() => handler.Dispose();
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request);
    }
}
