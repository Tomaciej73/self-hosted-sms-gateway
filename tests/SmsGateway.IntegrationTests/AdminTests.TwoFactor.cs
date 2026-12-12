using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Web.Admin;

namespace SmsGateway.IntegrationTests;

public sealed partial class AdminTests
{
    private sealed class FactorClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Account : IAsyncDisposable
    {
        public GatewayFactory Factory { get; } = new();
        public FactorClock Clock { get; } = new();
        public string Password { get; } = $"Aa1!{Convert.ToHexString(RandomNumberGenerator.GetBytes(18))}";
        public HttpClient Client { get; }

        public Account()
        {
            Factory.Overrides["Gateway:Bootstrap:UserName"] = "admin-2fa";
            Factory.Overrides["Gateway:Bootstrap:Password"] = Password;
            Factory.Overrides["Gateway:LoginRequestsPerMinute"] = "60";
            Factory.Overrides["Gateway:AdminRecoveryCodeCount"] = "3";
            Factory.ConfigureFixtureServices = services => services.AddSingleton<TimeProvider>(Clock);
            Client = NewClient();
        }

        public HttpClient NewClient() => Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });

        public async Task InitializeAsync()
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            await AdminAuthentication.BootstrapAsync(scope.ServiceProvider, TestContext.Current.CancellationToken);
            await SignInAsync(Client, "/admin");
        }

        public async Task SignInAsync(HttpClient client, string target)
        {
            var login = await client.GetStringAsync("/admin/login", TestContext.Current.CancellationToken);
            using var response = await SubmitAsync(client, "/admin/sign-in", login,
                new() { ["username"] = "admin-2fa", ["password"] = Password });
            Assert.Equal(target, response.Headers.Location?.OriginalString);
            if (target == "/admin/verify")
            {
                var cookies = response.Headers.GetValues("Set-Cookie");
                Assert.DoesNotContain(cookies, c => c.Contains("__Host-SmsGateway.Admin="));
                Assert.Contains(cookies, c => c.Contains("__Host-SmsGateway.Pending=") &&
                    c.Contains("secure") && c.Contains("httponly") && c.Contains("samesite=strict"));
            }
        }

        public async Task<string> StartAsync()
        {
            var page = await Client.GetStringAsync("/admin/two-factor", TestContext.Current.CancellationToken);
            using var start = await SubmitAsync(Client, "/admin/two-factor/start", page, new() { ["password"] = Password });
            Assert.Equal("/admin/two-factor", start.Headers.Location?.OriginalString);
            return await Client.GetStringAsync("/admin/two-factor", TestContext.Current.CancellationToken);
        }

        public static string Secret(string page)
        {
            var key = Regex.Match(page, "data-secret[^>]*value=\"([A-Z2-7]{32})\"").Groups[1].Value;
            Assert.NotEmpty(key);
            return key;
        }

        public string Code(string secret) => new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp(Clock.Now.UtcDateTime);

        public async Task<(string Secret, string[] Codes)> EnableAsync()
        {
            var setup = await StartAsync();
            var secret = Secret(setup);
            using var result = await SubmitAsync(Client, "/admin/two-factor/confirm", setup, new() { ["code"] = Code(secret) });
            var codes = await ReadCodesAsync(result);
            return (secret, codes);
        }

        public static async Task<string[]> ReadCodesAsync(HttpResponseMessage result)
        {
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            Assert.True(result.Headers.CacheControl?.NoStore);
            var body = await result.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            var codes = Regex.Matches(body, "[A-F0-9]{6}(?:-[A-F0-9]{6}){3}").Select(m => m.Value).ToArray();
            Assert.Equal(3, codes.Distinct().Count());
            return codes;
        }

        public async Task VerifyAsync(string code, string target)
        {
            var page = await Client.GetStringAsync("/admin/verify", TestContext.Current.CancellationToken);
            using var result = await SubmitAsync(Client, "/admin/verify/confirm", page, new() { ["code"] = code });
            Assert.Equal(target, result.Headers.Location?.OriginalString);
        }

        public async Task LogoutAsync()
        {
            var settings = await Client.GetStringAsync("/admin/settings", TestContext.Current.CancellationToken);
            using var response = await SubmitAsync(Client, "/admin/logout", settings, new());
            Assert.Equal("/admin/login", response.Headers.Location?.OriginalString);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }

    [Fact]
    public async Task SetupRequiresPasswordAndConfirmationAndDoesNotExposeTheKeyAfterEnrollment()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var account = new Account();
        await account.InitializeAsync();
        using var other = account.NewClient();
        await account.SignInAsync(other, "/admin");
        var client = account.Client;
        var page = await client.GetStringAsync("/admin/two-factor", ct);
        using var wrong = await SubmitAsync(client, "/admin/two-factor/start", page, new() { ["password"] = "wrong" });
        Assert.DoesNotContain("data-secret", await client.GetStringAsync("/admin/two-factor", ct));
        using var noCsrf = await client.PostAsync("/admin/two-factor/start", new FormUrlEncodedContent([]), ct);
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        var setup = await account.StartAsync();
        using var qr = await client.GetAsync("/admin/two-factor/qr", ct);
        Assert.Equal("image/png", qr.Content.Headers.ContentType?.MediaType);
        Assert.True(qr.Headers.CacheControl?.NoStore);
        using var foreign = await other.GetAsync("/admin/two-factor/qr", ct);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var bad = await SubmitAsync(client, "/admin/two-factor/confirm", setup, new() { ["code"] = "invalid" });
        Assert.Equal("/admin/two-factor", bad.Headers.Location?.OriginalString);
        using var cancel = await SubmitAsync(client, "/admin/two-factor/cancel", setup, new());
        Assert.DoesNotContain("data-secret", await client.GetStringAsync("/admin/two-factor", ct));

        var (secret, codes) = await account.EnableAsync();
        var active = await client.GetStringAsync("/admin/two-factor", ct);
        Assert.DoesNotContain(secret, active);
        Assert.DoesNotContain(codes[0], active);
        using var stale = await other.GetAsync("/admin", ct);
        Assert.Equal("/admin/login", stale.Headers.Location?.PathAndQuery);
        await using var scope = account.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.True((await db.Users.SingleAsync(ct)).TwoFactorEnabled);
        var stored = string.Join(" ", await db.UserTokens.Select(x => x.Name + x.Value).ToArrayAsync(ct));
        Assert.DoesNotContain(secret, stored);
        Assert.DoesNotContain(codes[0].Replace("-", ""), stored);
        Assert.True(await db.AuditEvents.AnyAsync(row => row.EventType == "administrator_totp_enabled", ct));
    }

    [Fact]
    public async Task PasswordAloneCannotOpenPanelAndUsedTimeStepsAndCancelledChallengesAreRejected()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var account = new Account();
        await account.InitializeAsync();
        var (secret, _) = await account.EnableAsync();
        var client = account.Client;
        await account.LogoutAsync();
        await account.SignInAsync(client, "/admin/verify");
        using var blocked = await client.GetAsync("/admin/settings", ct);
        Assert.Equal("/admin/login", blocked.Headers.Location?.PathAndQuery);
        using var noCsrf = await client.PostAsync("/admin/verify/confirm", new FormUrlEncodedContent([]), ct);
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        await account.VerifyAsync(account.Code(secret), "/admin/verify");
        var page = await client.GetStringAsync("/admin/verify", ct);
        using var cancel = await SubmitAsync(client, "/admin/verify/cancel", page, new());
        Assert.Equal("/admin/login", cancel.Headers.Location?.OriginalString);
        account.Clock.Now = account.Clock.Now.AddMinutes(1);
        using var expired = await SubmitAsync(client, "/admin/verify/confirm", page, new() { ["code"] = account.Code(secret) });
        Assert.Equal("/admin/login", expired.Headers.Location?.OriginalString);

        await account.SignInAsync(client, "/admin/verify");
        await account.VerifyAsync(account.Code(secret), "/admin");
        await account.LogoutAsync();
        await account.SignInAsync(client, "/admin/verify");
        await account.VerifyAsync(account.Code(secret), "/admin/verify");
        account.Clock.Now = account.Clock.Now.AddMinutes(1);
        await account.VerifyAsync(account.Code(secret), "/admin");
    }

    [Fact]
    public async Task LastRecoveryLoginIssuesFreshCodesWithoutTurningOffTwoFactor()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var account = new Account();
        await account.InitializeAsync();
        var (_, codes) = await account.EnableAsync();
        var client = account.Client;
        foreach (var code in codes[..^1])
        {
            await account.LogoutAsync();
            await account.SignInAsync(client, "/admin/verify");
            await account.VerifyAsync(code, "/admin/two-factor");
        }
        await account.LogoutAsync();
        await account.SignInAsync(client, "/admin/verify");
        var page = await client.GetStringAsync("/admin/verify", ct);
        using var last = await SubmitAsync(client, "/admin/verify/confirm", page, new() { ["code"] = codes[^1] });
        var replacement = await Account.ReadCodesAsync(last);
        Assert.Empty(codes.Intersect(replacement));
        await account.LogoutAsync();
        await account.SignInAsync(client, "/admin/verify");
        await account.VerifyAsync(codes[^1], "/admin/verify");
        await account.VerifyAsync(replacement[0], "/admin/two-factor");
    }

    [Fact]
    public async Task FailedSecondFactorAttemptsLockAccountAndCancelPendingLogin()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var account = new Account();
        await account.InitializeAsync();
        var (_, codes) = await account.EnableAsync();
        var client = account.Client;
        await account.LogoutAsync();
        await account.SignInAsync(client, "/admin/verify");
        await using var scope = account.Factory.Services.CreateAsyncScope();
        var limit = scope.ServiceProvider.GetRequiredService<SmsGateway.Application.GatewayOptions>().AdminFailedAttempts;
        for (var i = 1; i < limit; i++)
            await account.VerifyAsync("invalid", "/admin/verify");
        var page = await client.GetStringAsync("/admin/verify", ct);
        await account.VerifyAsync("invalid", "/admin/login");
        using var expired = await SubmitAsync(client, "/admin/verify/confirm", page, new() { ["code"] = codes[0] });
        Assert.Equal("/admin/login", expired.Headers.Location?.OriginalString);
        await account.SignInAsync(client, "/admin/login");
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.True((await db.Users.SingleAsync(ct)).LockoutEnd > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task RecoveryCodesAreSingleUseAndCanBeRotatedAndRemovedWithReauthentication()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var account = new Account();
        await account.InitializeAsync();
        var (_, codes) = await account.EnableAsync();
        var client = account.Client;
        await account.LogoutAsync();
        await account.SignInAsync(client, "/admin/verify");
        await account.VerifyAsync(codes[0].ToLowerInvariant(), "/admin/two-factor");
        await account.LogoutAsync();
        await account.SignInAsync(client, "/admin/verify");
        await account.VerifyAsync(codes[0], "/admin/verify");
        await account.VerifyAsync(codes[1], "/admin/two-factor");
        var page = await client.GetStringAsync("/admin/two-factor", ct);
        using var denied = await SubmitAsync(client, "/admin/two-factor/disable", page,
            new() { ["password"] = "wrong", ["code"] = codes[2] });
        using var rotate = await SubmitAsync(client, "/admin/two-factor/regenerate", page,
            new() { ["password"] = account.Password, ["code"] = codes[2] });
        var next = await Account.ReadCodesAsync(rotate);
        await account.LogoutAsync();
        await account.SignInAsync(client, "/admin/verify");
        await account.VerifyAsync(codes[2], "/admin/verify");
        await account.VerifyAsync(next[0], "/admin/two-factor");
        page = await client.GetStringAsync("/admin/two-factor", ct);
        using var disable = await SubmitAsync(client, "/admin/two-factor/disable", page,
            new() { ["password"] = account.Password, ["code"] = next[1] });
        Assert.Equal("/admin/two-factor", disable.Headers.Location?.OriginalString);
        await account.LogoutAsync();
        await account.SignInAsync(client, "/admin");
        await using var scope = account.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.False((await db.Users.SingleAsync(ct)).TwoFactorEnabled);
        Assert.Empty(await db.UserTokens.ToListAsync(ct));
    }
}
