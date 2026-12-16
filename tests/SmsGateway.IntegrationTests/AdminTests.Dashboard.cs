using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Web.Admin;

namespace SmsGateway.IntegrationTests;

public sealed partial class AdminTests
{
    [Fact]
    public async Task DashboardFragmentRequiresAdminAndReturnsCurrentUncachedData()
    {
        const string fragmentPath = "/admin/dashboard-fragment";
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new GatewayFactory();
        var password = $"Aa1!{Convert.ToHexString(RandomNumberGenerator.GetBytes(18))}";
        factory.Overrides["Gateway:Bootstrap:UserName"] = "fixture-admin";
        factory.Overrides["Gateway:Bootstrap:Password"] = password;
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
        using var anonymous = await client.GetAsync(fragmentPath, ct);
        Assert.EndsWith("/admin/login", anonymous.Headers.Location?.OriginalString);

        await using var scope = factory.Services.CreateAsyncScope();
        await AdminAuthentication.BootstrapAsync(scope.ServiceProvider, ct);
        var login = await client.GetStringAsync("/admin/login", ct);
        using var signedIn = await SubmitAsync(client, "/admin/sign-in", login,
            new() { ["username"] = "fixture-admin", ["password"] = password });
        Assert.Equal("/admin", signedIn.Headers.Location?.OriginalString);

        var page = await client.GetStringAsync("/admin", ct);
        Assert.Contains("data-dashboard-url=\"/admin/dashboard-fragment\"", page);
        var before = WebUtility.HtmlDecode(await client.GetStringAsync(fragmentPath, ct));
        Assert.Contains("Wysyłka wyłączona", before);

        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        await db.GatewaySettings.ExecuteUpdateAsync(update => update.SetProperty(row => row.SendingEnabled, true), ct);

        using var refreshed = await client.GetAsync(fragmentPath, ct);
        refreshed.EnsureSuccessStatusCode();
        Assert.True(refreshed.Headers.CacheControl?.NoStore);
        Assert.False(refreshed.Headers.Contains("Set-Cookie"));
        var content = WebUtility.HtmlDecode(await refreshed.Content.ReadAsStringAsync(ct));
        Assert.Contains("data-dashboard-snapshot", content);
        Assert.Contains("Wysyłka włączona", content);
        Assert.DoesNotContain("Panel administracyjny", content);
    }
}
