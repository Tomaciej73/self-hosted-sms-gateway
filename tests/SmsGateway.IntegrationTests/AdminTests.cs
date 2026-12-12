using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Providers;
using SmsGateway.Infrastructure.Queue;
using SmsGateway.Web.Admin;

namespace SmsGateway.IntegrationTests;

public sealed partial class AdminTests
{
    [Fact]
    public async Task AdminCanSaveRotateAndTestSmsikWhileClientSendingIsPaused()
    {
        await using var factory = new GatewayFactory();
        using var smsik = new SmsikHandler();
        factory.ConfigureFixtureServices = services =>
            services.AddHttpClient(SmsikProvider.ClientName).ConfigurePrimaryHttpMessageHandler(() => smsik);
        var password = $"Aa1!{Convert.ToHexString(RandomNumberGenerator.GetBytes(18))}";
        var key = $"sk_live_{Convert.ToHexString(RandomNumberGenerator.GetBytes(18))}";
        var rotated = $"sk_live_{Convert.ToHexString(RandomNumberGenerator.GetBytes(18))}";
        var webhookSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        factory.Overrides["Gateway:Bootstrap:UserName"] = "fixture-admin";
        factory.Overrides["Gateway:Bootstrap:Password"] = password;
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        var ct = TestContext.Current.CancellationToken;
        await using var scope = factory.Services.CreateAsyncScope();
        await AdminAuthentication.BootstrapAsync(scope.ServiceProvider, ct);
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var provider = await db.SmsProviders.AsNoTracking().SingleAsync(x => x.Type == SmsikProvider.ClientName, ct);
        var application = new ClientApplication { Id = Guid.NewGuid(), Name = "Fixture", Enabled = true };
        db.ClientApplications.Add(application);
        await db.SaveChangesAsync(ct);

        var login = await client.GetStringAsync("/admin/login", ct);
        using var signedIn = await SubmitAsync(client, "/admin/sign-in", login,
            new() { ["username"] = "fixture-admin", ["password"] = password });
        Assert.Equal("/admin", signedIn.Headers.Location?.OriginalString);

        var form = new Dictionary<string, string>
        {
            ["id"] = provider.Id.ToString(), ["type"] = provider.Type, ["name"] = provider.Name,
            ["baseUrl"] = provider.BaseUrl!, ["enabled"] = "true", ["priority"] = "10", ["segmentPrice"] = "1",
            ["apiKey"] = key, ["webhookSecret"] = webhookSecret
        };
        var page = await client.GetStringAsync("/admin/providers", ct);
        using var saved = await SubmitAsync(client, "/admin/action/provider", page, form);
        Assert.Equal("/admin/providers", saved.Headers.Location?.OriginalString);
        page = await client.GetStringAsync("/admin/providers", ct);
        Assert.Contains(key[..10], page);
        Assert.DoesNotContain(key, page);
        var stored = await db.SmsProviders.AsNoTracking().SingleAsync(x => x.Id == provider.Id, ct);
        var protectedKey = Assert.IsType<string>(stored.ProtectedApiKey);
        Assert.NotEmpty(protectedKey);
        Assert.DoesNotContain(key, protectedKey);
        Assert.DoesNotContain(webhookSecret, page);
        Assert.Contains($"/webhooks/{provider.Id:D}", page);
        var protectedWebhookSecret = Assert.IsType<string>(stored.ProtectedWebhookSecret);
        Assert.DoesNotContain(webhookSecret, protectedWebhookSecret);

        form["apiKey"] = "";
        form["webhookSecret"] = "";
        using var edit = await SubmitAsync(client, "/admin/action/provider", page, form);
        Assert.Equal("/admin/providers", edit.Headers.Location?.OriginalString);
        using var health = await SubmitAsync(client, "/admin/action/provider-health", page, new()
        {
            ["providerId"] = provider.Id.ToString()
        });
        Assert.Equal("/admin/providers", health.Headers.Location?.OriginalString);
        Assert.Equal((HttpMethod.Get, key), Assert.Single(smsik.Requests));

        form["apiKey"] = rotated;
        using var rotation = await SubmitAsync(client, "/admin/action/provider", page, form);
        Assert.Equal("/admin/providers", rotation.Headers.Location?.OriginalString);
        page = await client.GetStringAsync("/admin/providers", ct);
        Assert.Contains(rotated[..10], page);
        Assert.DoesNotContain(rotated, page);
        Assert.Contains("Numer telefonu", page);
        Assert.Contains("500 100 200", page);
        var test = new Dictionary<string, string>
        {
            ["providerId"] = provider.Id.ToString(), ["applicationId"] = application.Id.ToString(),
            ["recipient"] = "500 100 200", ["message"] = "SMSIK test"
        };
        using var unconfirmed = await SubmitAsync(client, "/admin/action/test-sms", page, test);
        Assert.Equal("/admin/providers", unconfirmed.Headers.Location?.OriginalString);
        Assert.False(await db.SmsMessages.AnyAsync(ct));

        test["confirm"] = "true";
        test["recipient"] = "+48 500 100";
        using var incomplete = await SubmitAsync(client, "/admin/action/test-sms", page, test);
        Assert.Equal("/admin/providers", incomplete.Headers.Location?.OriginalString);
        Assert.False(await db.SmsMessages.AnyAsync(ct));

        test["recipient"] = "500 100 200";
        using var queued = await SubmitAsync(client, "/admin/action/test-sms", page, test);
        Assert.Equal("/admin/providers", queued.Headers.Location?.OriginalString);
        var pending = await db.SmsMessages.AsNoTracking().SingleAsync(ct);
        Assert.True(pending.IsStandaloneTest);
        Assert.False(pending.IsSimulated);
        Assert.Equal(SmsikHandler.Recipient, pending.Recipient);
        var settings = await db.GatewaySettings.AsNoTracking().SingleAsync(ct);
        Assert.False(settings.SendingEnabled);
        Assert.True(settings.DryRun);
        var queue = scope.ServiceProvider.GetRequiredService<SmsQueue>();
        var blocked = await Assert.ThrowsAsync<GatewayException>(() => queue.EnqueueAsync(
            new SubmitSms(application.Id, "client-test", SmsikHandler.Recipient, "Client message"), ct));
        Assert.Equal("sending_disabled", blocked.Code);
        var dispatcher = scope.ServiceProvider.GetRequiredService<SmsDispatcher>();
        Assert.True(await dispatcher.DispatchOneAsync(ct));
        Assert.Equal((HttpMethod.Post, rotated), smsik.Requests[1]);
        var sent = await db.SmsMessages.AsNoTracking().SingleAsync(ct);
        Assert.Equal(SmsStatus.Unknown, sent.Status);
        Assert.Equal("1", sent.ProviderMessageId);

        var webhookBody = JsonSerializer.Serialize(new
        {
            @event = "sms.delivered",
            timestamp = DateTimeOffset.UtcNow,
            data = new { sms_id = 1, price_grosze = 1 }
        });
        using var badSignature = await PostSmsikWebhookAsync(client, provider.Id, webhookBody, "a-different-key", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, badSignature.StatusCode);
        Assert.False(await db.ProviderDeliveryEvents.AnyAsync(ct));
        for (var index = 0; index < 2; index++)
        {
            using var delivery = await PostSmsikWebhookAsync(client, provider.Id, webhookBody, webhookSecret, ct);
            Assert.Equal(HttpStatusCode.NoContent, delivery.StatusCode);
        }
        await scope.ServiceProvider.GetRequiredService<DeliveryReconciler>().ApplyPendingAsync(10, ct);
        var delivered = await db.SmsMessages.AsNoTracking().SingleAsync(ct);
        Assert.Equal(SmsStatus.Delivered, delivered.Status);
        Assert.NotNull(delivered.DeliveredAt);
        Assert.Equal(1, await db.ProviderDeliveryEvents.CountAsync(ct));

        var mock = await db.SmsProviders.AsNoTracking().SingleAsync(x => x.Type == "mock", ct);
        test["providerId"] = mock.Id.ToString();
        test["recipient"] = "+48 (500) 100-200";
        test.Remove("confirm");
        using var simulated = await SubmitAsync(client, "/admin/action/test-sms", page, test);
        Assert.Equal("/admin/providers", simulated.Headers.Location?.OriginalString);
        Assert.True(await dispatcher.DispatchOneAsync(ct));
        var mockMessage = await db.SmsMessages.AsNoTracking().SingleAsync(x => x.ProviderId == mock.Id, ct);
        Assert.True(mockMessage.IsSimulated);
        Assert.Equal(SmsikHandler.Recipient, mockMessage.Recipient);
        Assert.Equal(SmsStatus.Accepted, mockMessage.Status);
        Assert.Equal(2, smsik.Requests.Count);
    }

    [Fact]
    public async Task AdminSignsInWithCsrfAndCanCreateAnApplicationAndExportItsHistory()
    {
        await using var factory = new GatewayFactory();
        var password = $"Aa1!{Convert.ToHexString(RandomNumberGenerator.GetBytes(18))}";
        factory.Overrides["Gateway:Bootstrap:UserName"] = "fixture-admin";
        factory.Overrides["Gateway:Bootstrap:Password"] = password;
        factory.Overrides["Gateway:Defaults:SendingEnabled"] = "true";
        factory.Overrides["Gateway:MaxPageSize"] = "1";
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        await using (var scope = factory.Services.CreateAsyncScope())
            await AdminAuthentication.BootstrapAsync(scope.ServiceProvider, TestContext.Current.CancellationToken);

        using var anonymousExport = await client.PostAsync("/admin/messages/export", new FormUrlEncodedContent([]),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, anonymousExport.StatusCode);
        Assert.Equal("/admin/login", anonymousExport.Headers.Location?.PathAndQuery);
        using var legacyLogin = await client.GetAsync("/admin/login?ReturnUrl=%2Fadmin", TestContext.Current.CancellationToken);
        Assert.Equal("/admin/login", legacyLogin.Headers.Location?.OriginalString);
        var login = await client.GetStringAsync("/admin/login", TestContext.Current.CancellationToken);
        using var invalid = await client.PostAsync("/admin/sign-in", new FormUrlEncodedContent(new Dictionary<string, string>()),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var failed = await SubmitAsync(client, "/admin/sign-in", login, new()
        {
            ["username"] = "fixture-admin", ["password"] = "incorrect password"
        });
        Assert.Equal("/admin/login", failed.Headers.Location?.OriginalString);
        login = await client.GetStringAsync("/admin/login", TestContext.Current.CancellationToken);
        Assert.Contains("Nie udało się zalogować", WebUtility.HtmlDecode(login));
        Assert.DoesNotContain("Nie udało się zalogować", WebUtility.HtmlDecode(
            await client.GetStringAsync("/admin/login", TestContext.Current.CancellationToken)));

        using var signedIn = await SubmitAsync(client, "/admin/sign-in", login, new()
        {
            ["username"] = "fixture-admin", ["password"] = password
        });
        Assert.Equal("/admin", signedIn.Headers.Location?.OriginalString);
        Assert.Contains(signedIn.Headers.GetValues("Set-Cookie"), value => value.Contains("__Host-SmsGateway.Admin=") &&
            value.Contains("secure") && value.Contains("httponly"));

        var applications = await client.GetStringAsync("/admin/applications", TestContext.Current.CancellationToken);
        using var created = await SubmitAsync(client, "/admin/action/application", applications, new()
        {
            ["name"] = "Fixture", ["description"] = "Fixture description", ["enabled"] = "true"
        });
        Assert.Equal(HttpStatusCode.Redirect, created.StatusCode);
        Assert.Equal("/admin/applications", created.Headers.Location?.OriginalString);
        applications = await client.GetStringAsync("/admin/applications", TestContext.Current.CancellationToken);
        Assert.Contains("Fixture description", applications);
        Assert.Contains("Zapisano zmiany.", applications);
        var applicationId = Regex.Match(applications, "name=\"applicationId\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.True(Guid.TryParse(applicationId, out _));

        using var keyResult = await SubmitAsync(client, "/admin/action/api-key", applications, new()
        {
            ["applicationId"] = applicationId, ["name"] = "Integration"
        });
        var secretPage = await keyResult.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, keyResult.StatusCode);
        Assert.True(keyResult.Headers.CacheControl?.NoStore);
        var secret = Regex.Match(secretPage, @"<textarea[^>]*>\s*([a-f0-9.]{81})\s*</textarea>").Groups[1].Value;
        Assert.NotEmpty(secret);
        Assert.DoesNotContain(secret, await client.GetStringAsync("/admin/applications", TestContext.Current.CancellationToken));
        for (var index = 0; index < 3; index++)
        {
            using var enqueue = new HttpRequestMessage(HttpMethod.Post, "/api/v1/messages")
            {
                Content = JsonContent.Create(index == 2
                    ? new { recipient = "+48500100201", message = "Excluded from search" }
                    : new { recipient = "+48500100200", message = "=1+2" })
            };
            enqueue.Headers.Add("X-API-Key", secret);
            enqueue.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            using var queued = await client.SendAsync(enqueue, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        }
        foreach (var route in new[] { "/admin", "/admin/providers", "/admin/settings", "/admin/audit", "/admin/messages" })
        {
            using var response = await client.GetAsync(route, TestContext.Current.CancellationToken);
            Assert.True(response.IsSuccessStatusCode, $"{route} returned {response.StatusCode}");
        }
        var history = await client.GetStringAsync("/admin/messages", TestContext.Current.CancellationToken);
        var applicationHistory = await ReadFormAsync(client, "/admin/messages", applications, "history-filter",
            new() { ["application"] = applicationId });
        Assert.Contains("3 wiadomo", applicationHistory);
        Assert.Contains($"value=\"{applicationId}\" selected", applicationHistory);
        var filtered = await ReadFormAsync(client, "/admin/messages", history, "history-filter", new()
        {
            ["recipient"] = "+48500100200", ["text"] = "=1+2"
        });
        Assert.Contains("2 wiadomo", filtered);
        Assert.DoesNotContain("Excluded from search", filtered);
        var filter = FormValue(filtered, "filter");
        Assert.DoesNotContain("500100200", filter);
        var nextPage = await ReadFormAsync(client, "/admin/messages", filtered, "history-navigation",
            new() { ["filter"] = filter, ["page"] = "2" });
        Assert.Contains("Strona 2", nextPage);
        Assert.Contains("2 wiadomo", nextPage);
        var messageId = FormValue(nextPage, "messageId");
        Assert.DoesNotContain($"/admin/messages/{messageId}", nextPage);
        var detail = await ReadFormAsync(client, "/admin/messages", nextPage, "message-detail",
            new() { ["messageId"] = messageId });
        Assert.Contains("Treść SMS", WebUtility.HtmlDecode(detail));
        Assert.Contains(messageId, detail);

        using var exported = await SubmitAsync(client, "/admin/messages/export", filtered, new() { ["filter"] = filter });
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        var csv = await exported.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"'=1+2\"", csv);
        Assert.DoesNotContain("Excluded from search", csv);
        using var exportWithoutCsrf = await client.PostAsync("/admin/messages/export", new FormUrlEncodedContent([]),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, exportWithoutCsrf.StatusCode);

        var audit = await client.GetStringAsync("/admin/audit", TestContext.Current.CancellationToken);
        var nextAuditPage = await ReadFormAsync(client, "/admin/audit", audit, "audit-page", new() { ["page"] = "2" });
        Assert.Contains("Strona 2", nextAuditPage);
    }

    private static async Task<string> ReadFormAsync(HttpClient client, string path, string html, string handler,
        Dictionary<string, string> fields)
    {
        Assert.Contains($"name=\"_handler\" value=\"{handler}\"", html);
        fields["_handler"] = handler;
        using var response = await SubmitAsync(client, path, html, fields);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"{path} returned {response.StatusCode}: {body}");
        Assert.Null(response.Headers.Location);
        return body;
    }

    private static Task<HttpResponseMessage> SubmitAsync(HttpClient client, string path, string html, Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = FormValue(html, "__RequestVerificationToken");
        return client.PostAsync(path, new FormUrlEncodedContent(fields), TestContext.Current.CancellationToken);
    }

    private static string FormValue(string html, string name)
    {
        var value = WebUtility.HtmlDecode(Regex.Match(html, $"name=\"{Regex.Escape(name)}\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        Assert.NotEmpty(value);
        return value;
    }

    private static async Task<HttpResponseMessage> PostSmsikWebhookAsync(HttpClient client, Guid providerId,
        string body, string secret, CancellationToken ct)
    {
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/webhooks/{providerId:D}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-Webhook-Signature", "sha256=" + Convert.ToHexStringLower(signature));
        return await client.SendAsync(request, ct);
    }

    private sealed class SmsikHandler : HttpMessageHandler
    {
        public const string Recipient = "+48500100200";
        public List<(HttpMethod Method, string Key)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method, Assert.Single(request.Headers.GetValues("X-API-Key"))));
            Assert.Equal(request.Method == HttpMethod.Get ? "/api/v1/balance" : "/api/v1/sms/send",
                request.RequestUri?.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { id = 1, status = "pending", to_number = Recipient, price_grosze = 1 })
            });
        }
    }
}
