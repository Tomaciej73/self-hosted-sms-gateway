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
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        await using (var scope = factory.Services.CreateAsyncScope())
            await AdminAuthentication.BootstrapAsync(scope.ServiceProvider, TestContext.Current.CancellationToken);

        var anonymousExport = await client.GetAsync("/admin/messages/export", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, anonymousExport.StatusCode);
        var login = await client.GetStringAsync("/admin/login", TestContext.Current.CancellationToken);
        using var invalid = await client.PostAsync("/admin/sign-in", new FormUrlEncodedContent(new Dictionary<string, string>()),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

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
        applications = await client.GetStringAsync("/admin/applications", TestContext.Current.CancellationToken);
        Assert.Contains("Fixture description", applications);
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
        using var enqueue = new HttpRequestMessage(HttpMethod.Post, "/api/v1/messages")
        {
            Content = JsonContent.Create(new { recipient = "+48500100200", message = "=1+2" })
        };
        enqueue.Headers.Add("X-API-Key", secret);
        enqueue.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var queued = await client.SendAsync(enqueue, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
        foreach (var route in new[] { "/admin", "/admin/providers", "/admin/settings", "/admin/audit", "/admin/messages?application=&provider=&page=" })
        {
            using var response = await client.GetAsync(route, TestContext.Current.CancellationToken);
            Assert.True(response.IsSuccessStatusCode, $"{route} returned {response.StatusCode}");
        }
        var exported = await client.GetStringAsync("/admin/messages/export", TestContext.Current.CancellationToken);
        Assert.Contains("\"'=1+2\"", exported);
        var history = await client.GetStringAsync("/admin/messages", TestContext.Current.CancellationToken);
        using var filtered = await SubmitAsync(client, "/admin/message-filter", history, new()
        {
            ["recipient"] = "+48500100200", ["text"] = "=1+2"
        });
        Assert.Equal(HttpStatusCode.Redirect, filtered.StatusCode);
        var location = Assert.IsType<Uri>(filtered.Headers.Location);
        Assert.DoesNotContain("500100200", location.OriginalString);
        Assert.DoesNotContain("1%2B2", location.OriginalString);
        var filteredHistory = await client.GetStringAsync(location, TestContext.Current.CancellationToken);
        Assert.Contains("1 wiadomości", filteredHistory);
    }

    private static Task<HttpResponseMessage> SubmitAsync(HttpClient client, string path, string html, Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(
            Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        Assert.NotEmpty(fields["__RequestVerificationToken"]);
        return client.PostAsync(path, new FormUrlEncodedContent(fields), TestContext.Current.CancellationToken);
    }
}
