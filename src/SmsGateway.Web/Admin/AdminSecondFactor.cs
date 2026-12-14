using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OtpNet;
using QRCoder;
using SmsGateway.Application;
using SmsGateway.Infrastructure.Persistence;

namespace SmsGateway.Web.Admin;

internal sealed class AdminSecondFactor(
    GatewayDbContext db, IDataProtectionProvider protection, GatewayOptions options, TimeProvider clock)
    : IUserTwoFactorTokenProvider<IdentityUser>
{
    private const string Provider = "SmsGateway.Totp.v1";
    private const string Authenticator = "authenticator";
    private const string Recovery = "recovery-";
    private const string SetupCookie = "SmsGateway.TotpSetup";
    internal sealed record Enrollment(string Secret, DateTimeOffset ExpiresAt);
    private sealed record Credential(string Secret, long LastStep);

    // Keep Identity's password-only branch closed even if the key store is unavailable.
    public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<IdentityUser> manager, IdentityUser user) =>
        Task.FromResult(user.TwoFactorEnabled);

    public Task<string> GenerateAsync(string purpose, UserManager<IdentityUser> manager, IdentityUser user) =>
        throw new NotSupportedException("Kody generuje aplikacja uwierzytelniająca.");

    public Task<bool> ValidateAsync(string purpose, string token, UserManager<IdentityUser> manager, IdentityUser user) =>
        ConsumeAsync(user, token, CancellationToken.None);

    private IDataProtector Keys(IdentityUser user) => protection.CreateProtector(Provider, user.Id);

    private ITimeLimitedDataProtector Setup(IdentityUser user) =>
        Keys(user).CreateProtector("setup", user.SecurityStamp!).ToTimeLimitedDataProtector();

    private static CookieOptions SetupOptions(HttpContext context) => new()
    {
        Path = "/admin/two-factor", Secure = context.Request.IsHttps, HttpOnly = true, SameSite = SameSiteMode.Strict
    };

    public void BeginSetup(HttpContext context, IdentityUser user)
    {
        var lifetime = TimeSpan.FromMinutes(options.AdminTwoFactorMinutes);
        var secret = Base32Encoding.ToString(KeyGeneration.GenerateRandomKey(20));
        var cookie = SetupOptions(context);
        cookie.MaxAge = lifetime;
        context.Response.Cookies.Append(SetupCookie, Setup(user).Protect(secret, lifetime), cookie);
    }

    public Enrollment? PendingSetup(HttpContext context, IdentityUser user)
    {
        if (user.TwoFactorEnabled || !context.Request.Cookies.TryGetValue(SetupCookie, out var value))
            return null;
        try
        {
            var secret = Setup(user).Unprotect(value, out var expiresAt);
            return new Enrollment(secret, expiresAt);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public static void EndSetup(HttpContext context) =>
        context.Response.Cookies.Delete(SetupCookie, SetupOptions(context));

    public byte[] QrCode(IdentityUser user, string secret)
    {
        var uri = new OtpUri(OtpType.Totp, secret, user.UserName!, options.AdminTotpIssuer).ToString();
        return PngByteQRCodeHelper.GetQRCode(uri, QRCodeGenerator.ECCLevel.M, 6);
    }

    private IQueryable<IdentityUserToken<string>> Tokens(IdentityUser user) =>
        db.UserTokens.Where(row => row.UserId == user.Id && row.LoginProvider == Provider);

    private IQueryable<IdentityUserToken<string>> RecoveryCodes(IdentityUser user) =>
        Tokens(user).Where(row => row.Name.StartsWith(Recovery));

    public Task<int> CountAsync(IdentityUser user, CancellationToken ct) => RecoveryCodes(user).CountAsync(ct);

    public Task<int> ClearAsync(IdentityUser user, CancellationToken ct) => Tokens(user).ExecuteDeleteAsync(ct);

    private void AddToken(IdentityUser user, string name, string? value = null) =>
        db.UserTokens.Add(new IdentityUserToken<string> { UserId = user.Id, LoginProvider = Provider, Name = name, Value = value });

    private static string Normalize(string code) => code.Trim().Replace(" ", "").Replace("-", "").ToUpperInvariant();

    public static bool IsRecoveryCode(string input) =>
        Normalize(input) is { Length: 24 } code && code.All(Uri.IsHexDigit);

    private static string RecoveryName(string code) =>
        Recovery + Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(code)));

    public async Task<string[]> ReplaceCodesAsync(IdentityUser user, CancellationToken ct)
    {
        await RecoveryCodes(user).ExecuteDeleteAsync(ct);
        var codes = new string[options.AdminRecoveryCodeCount];
        for (var i = 0; i < codes.Length; i++)
        {
            var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
            AddToken(user, RecoveryName(code));
            codes[i] = $"{code[..6]}-{code[6..12]}-{code[12..18]}-{code[18..]}";
        }
        return codes;
    }

    private bool Verify(string secret, string code, out long step)
    {
        step = -1;
        return code.Length == 6 && code.All(char.IsAsciiDigit) &&
            new Totp(Base32Encoding.ToBytes(secret)).VerifyTotp(clock.GetUtcNow().UtcDateTime, code, out step,
                VerificationWindow.RfcSpecifiedNetworkDelay);
    }

    public bool ConfirmSetup(IdentityUser user, string secret, string code)
    {
        if (user.TwoFactorEnabled || !Verify(secret, Normalize(code), out var step))
            return false;
        AddToken(user, Authenticator, Keys(user).Protect(JsonSerializer.Serialize(new Credential(secret, step))));
        return true;
    }

    public async Task<bool> ConsumeAsync(IdentityUser user, string input, CancellationToken ct)
    {
        if (!user.TwoFactorEnabled || input.Length > 40)
            return false;
        var code = Normalize(input);
        if (IsRecoveryCode(code))
        {
            var name = RecoveryName(code);
            return await Tokens(user).Where(row => row.Name == name).ExecuteDeleteAsync(ct) == 1;
        }

        var tokens = Tokens(user).Where(row => row.Name == Authenticator);
        var old = await tokens.Select(row => row.Value).SingleOrDefaultAsync(ct);
        if (old is null)
            return false;
        var protector = Keys(user);
        Credential? credential;
        try
        {
            credential = JsonSerializer.Deserialize<Credential>(protector.Unprotect(old));
        }
        catch (CryptographicException)
        {
            return false;
        }
        if (credential is null || !Verify(credential.Secret, code, out var step) || step <= credential.LastStep)
            return false;

        // Compare and swap so two simultaneous requests cannot use the same time step.
        var next = protector.Protect(JsonSerializer.Serialize(credential with { LastStep = step }));
        return await tokens.Where(row => row.Value == old)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Value, next), ct) == 1;
    }
}
