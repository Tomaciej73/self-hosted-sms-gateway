using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using SmsGateway.Infrastructure.Security;

namespace SmsGateway.Web.Api;

public sealed class ClientAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    ApiCredentials credentials, IHostEnvironment environment)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string ApiScheme = "GatewayApiKey";
    public const string BasicScheme = "GatewayBasic";
    public const string ApiKeyHeader = "X-API-Key";
    private const string CredentialClaim = "gateway_credential";

    public static Guid ApplicationId(HttpContext context) => Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var basic = Scheme.Name == BasicScheme;
        if (!Request.IsHttps && (basic || !environment.IsDevelopment()))
            return AuthenticateResult.Fail("HTTPS required.");

        string key;
        string? prefix = null;
        if (basic)
        {
            if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var header) ||
                !header.Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase) || header.Parameter is not { Length: <= 256 } encoded)
                return AuthenticateResult.NoResult();
            try
            {
                var value = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
                var separator = value.IndexOf(':');
                if (separator <= 0)
                    return AuthenticateResult.Fail("Invalid credentials.");
                prefix = value[..separator];
                key = value[(separator + 1)..];
            }
            catch (FormatException)
            {
                return AuthenticateResult.Fail("Invalid credentials.");
            }
        }
        else
        {
            if (!Request.Headers.TryGetValue(ApiKeyHeader, out var supplied) || supplied.Count != 1)
                return AuthenticateResult.NoResult();
            key = supplied.ToString();
        }

        var client = await credentials.AuthenticateAsync(key, prefix, Context.RequestAborted);
        if (client is null)
            return AuthenticateResult.Fail("Invalid credentials.");
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, client.ApplicationId.ToString()),
            new Claim(CredentialClaim, client.CredentialId.ToString())
        ], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (Scheme.Name == BasicScheme)
            Response.Headers.WWWAuthenticate = "Basic realm=\"sms-gateway\", charset=\"UTF-8\"";
        return base.HandleChallengeAsync(properties);
    }
}
