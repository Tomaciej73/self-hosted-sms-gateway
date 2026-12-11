using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SmsGateway.Application;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Administration;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Queue;
using SmsGateway.Web;

namespace SmsGateway.IntegrationTests;

public sealed class SecurityTests
{
    [Fact]
    public async Task ConfigurationValidationIdentifiesInvalidSettingsWithoutExposingValues()
    {
        await using var gateway = new GatewayFactory();
        var config = gateway.Services.GetRequiredService<IConfiguration>();
        var options = config.GetRequiredSection("Gateway").Get<GatewayOptions>()!;
        const string invalidAddress = "invalid-proxy-fixture";
        options.TrustedProxies = [invalidAddress];
        options.KeyDirectory = "";
        options.ProviderTimeoutSeconds = 0;
        options.Defaults.MaxTtlSeconds = options.Defaults.DefaultTtlSeconds - 1;

        var validation = Assert.Throws<OptionsValidationException>(() => GatewaySecurity.Validate(options));
        Assert.Equal(4, validation.Failures.Count());
        Assert.Contains(validation.Failures, failure => failure.StartsWith("Gateway:TrustedProxies:0 ", StringComparison.Ordinal));
        Assert.Contains(validation.Failures, failure => failure.StartsWith("Gateway:KeyDirectory ", StringComparison.Ordinal));
        Assert.Contains(validation.Failures, failure => failure.StartsWith("Gateway:ProviderTimeoutSeconds ", StringComparison.Ordinal));
        Assert.Contains(validation.Failures, failure => failure.StartsWith("Gateway:Defaults:MaxTtlSeconds ", StringComparison.Ordinal));
        Assert.DoesNotContain(invalidAddress, validation.Message);
    }

    [Fact]
    public async Task BeforeAuthenticationRequestsAreSizeAndRateLimited()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        gateway.Overrides["Gateway:IpRequestsPerMinute"] = "1";
        using var client = gateway.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var oversized = await client.PostAsync("/api/v1/messages", new StringContent(new string('x', 65537)), ct);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
        using var unauthorized = await client.GetAsync("/api/v1/messages", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Contains("frame-ancestors 'none'", unauthorized.Headers.GetValues("Content-Security-Policy").Single());
        using var rateLimited = await client.GetAsync("/api/v1/messages", ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, rateLimited.StatusCode);
        Assert.NotNull(rateLimited.Headers.RetryAfter);
    }

    [Fact]
    public async Task FingerprintedStylesheetCanBeCachedWhileLoginPageCannot()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = new GatewayFactory();
        gateway.Overrides["EnableStaticAssetsDevelopmentCaching"] = "true";
        using var client = gateway.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        using var login = await client.GetAsync("/admin/login", ct);
        login.EnsureSuccessStatusCode();
        Assert.True(login.Headers.CacheControl?.NoStore);
        var html = await login.Content.ReadAsStringAsync(ct);
        var stylesheet = Regex.Match(html, "href=\"(gateway\\.[a-z0-9]+\\.css)\"").Groups[1].Value;
        Assert.NotEmpty(stylesheet);

        using var styles = await client.GetAsync($"/{stylesheet}", ct);
        Assert.Equal(HttpStatusCode.OK, styles.StatusCode);
        Assert.Equal("text/css", styles.Content.Headers.ContentType?.MediaType);
        Assert.Contains("immutable", styles.Headers.GetValues("Cache-Control").Single());
        Assert.Contains("frame-ancestors 'none'", styles.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task OnlyConfiguredReverseProxyCanForwardHttps()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = new GatewayFactory();
        gateway.Overrides["Gateway:TrustedProxies:0"] = "192.0.2.10";
        var denied = await ForwardedAsync("192.0.2.20");
        Assert.Equal(StatusCodes.Status403Forbidden, denied.Response.StatusCode);
        var allowed = await ForwardedAsync("192.0.2.10");
        Assert.Equal(StatusCodes.Status200OK, allowed.Response.StatusCode);
        var incomplete = await ForwardedAsync("192.0.2.10", includeForwardedFor: false);
        Assert.Equal(StatusCodes.Status403Forbidden, incomplete.Response.StatusCode);

        Task<HttpContext> ForwardedAsync(string address, bool includeForwardedFor = true) => gateway.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(address);
            context.Request.Scheme = "http";
            context.Request.Method = "GET";
            context.Request.Path = "/admin/login";
            context.Request.Headers["X-Forwarded-Proto"] = "https";
            if (includeForwardedFor)
                context.Request.Headers["X-Forwarded-For"] = "192.0.2.1";
        }, ct);
    }

    [Fact]
    public async Task RetentionRemovesContentAndKeepsCurrentAccountingAndIdempotency()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        var app = await QueueTests.CreateApplicationAsync(gateway, ct);
        var pendingRequest = QueueTests.Command(app, "pending");
        var unknownRequest = QueueTests.Command(app, "unknown");
        Guid unknownId;
        await using (var scope = gateway.Services.CreateAsyncScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<SmsQueue>();
            unknownId = (await queue.EnqueueAsync(unknownRequest, ct)).Message.Id;
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var past = DateTime.UtcNow.AddDays(-31);
            await db.SmsMessages.Where(row => row.Id == unknownId).ExecuteUpdateAsync(setters => setters
                .SetProperty(row => row.Status, SmsStatus.Unknown).SetProperty(row => row.CreatedAt, past), ct);
            await queue.EnqueueAsync(pendingRequest, ct);
        }

        await using var after = gateway.Services.CreateAsyncScope();
        var result = await after.ServiceProvider.GetRequiredService<RetentionService>().ApplyAsync("fixture", ct);
        Assert.Equal(1, result.Redacted);
        Assert.Equal(0, result.Removed);
        var duplicate = await after.ServiceProvider.GetRequiredService<SmsQueue>().EnqueueAsync(unknownRequest, ct);
        Assert.True(duplicate.AlreadyExisted);
        Assert.Equal(unknownId, duplicate.Message.Id);
        Assert.Null(duplicate.Message.Message);
        Assert.Null(duplicate.Message.Recipient);
        Assert.True(duplicate.Message.CountsTowardQuota);
        var stored = await after.ServiceProvider.GetRequiredService<GatewayDbContext>().SmsMessages.AsNoTracking()
            .SingleAsync(x => x.IdempotencyKey == pendingRequest.Key, ct);
        Assert.Equal(pendingRequest.Text, stored.Message);
    }
}
