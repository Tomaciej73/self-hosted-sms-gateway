using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using SmsGateway.Application;

namespace SmsGateway.Web.Admin;

public sealed class AdminNotices(IDataProtectionProvider protection, GatewayOptions options)
{
    private const string CookieName = "SmsGateway.AdminNotice";

    public IResult Redirect(HttpContext context, string path, string message)
    {
        var lifetime = TimeSpan.FromMinutes(options.AdminSessionMinutes);
        var cookie = Cookie(context, path);
        cookie.MaxAge = lifetime;
        context.Response.Cookies.Append(CookieName, Protector(context, path).Protect(message, lifetime), cookie);
        return Results.LocalRedirect(path);
    }

    public string? Read(HttpContext context)
    {
        if (!context.Request.Cookies.TryGetValue(CookieName, out var value))
            return null;

        var path = context.Request.Path.Value!;
        context.Response.Cookies.Delete(CookieName, Cookie(context, path));
        try
        {
            return Protector(context, path).Unprotect(value);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private ITimeLimitedDataProtector Protector(HttpContext context, string path) =>
        protection.CreateProtector("SmsGateway.AdminNotice.v1", path,
            context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous").ToTimeLimitedDataProtector();

    private static CookieOptions Cookie(HttpContext context, string path) => new()
    {
        Path = path,
        HttpOnly = true,
        Secure = context.Request.IsHttps,
        SameSite = SameSiteMode.Lax
    };
}
