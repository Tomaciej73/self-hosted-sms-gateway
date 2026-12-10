using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using SmsGateway.Web.Admin;

namespace SmsGateway.IntegrationTests;

public sealed class AdminTests
{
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
}
