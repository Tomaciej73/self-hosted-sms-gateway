using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.StaticAssets;
using Microsoft.Extensions.Options;
using SmsGateway.Application;
using SmsGateway.Web.Api;

namespace SmsGateway.Web;

public static class GatewaySecurity
{
    public static void AddGatewaySecurity(this WebApplicationBuilder builder)
    {
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole();
        builder.WebHost.ConfigureKestrel((context, server) =>
        {
            server.AddServerHeader = false;
            server.Limits.MaxRequestBodySize = context.Configuration.GetValue<long>("Gateway:MaxRequestBytes");
        });
        builder.Services.AddOptions<FormOptions>().Configure<GatewayOptions>((limits, options) =>
            limits.ValueLengthLimit = options.MaxRequestBytes);
        builder.Services.AddOptions<ForwardedHeadersOptions>().Configure<GatewayOptions>((headers, options) =>
        {
            headers.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            headers.RequireHeaderSymmetry = true;
            headers.ForwardLimit = 1;
            foreach (var address in options.TrustedProxies)
                headers.KnownProxies.Add(IPAddress.Parse(address));
        });
        builder.Services.AddSingleton<IpRequestLimit>();
    }

    public static void UseGatewaySecurity(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;
            context.Response.OnStarting(() =>
            {
                headers["X-Correlation-ID"] = context.TraceIdentifier;
                if (context.GetEndpoint()?.Metadata.GetMetadata<StaticAssetDescriptor>() is null ||
                    context.Response.StatusCode >= StatusCodes.Status400BadRequest)
                    headers.CacheControl = "no-store";
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";
                headers.ContentSecurityPolicy = "default-src 'self'; base-uri 'self'; frame-ancestors 'none'; object-src 'none'; form-action 'self'";
                headers["X-Frame-Options"] = "DENY";
                return Task.CompletedTask;
            });
            if (!app.Environment.IsDevelopment() && !context.Request.IsHttps && context.Request.Path.StartsWithSegments("/admin"))
            {
                app.Logger.LogWarning(
                    "Panel zwrócił 403 (https_required). Nagłówki pozostałe po obsłudze proxy X-Forwarded-Proto={ProtoPresent}, X-Forwarded-For={ForPresent}. Żądanie {RequestId}.",
                    context.Request.Headers.ContainsKey("X-Forwarded-Proto"),
                    context.Request.Headers.ContainsKey("X-Forwarded-For"),
                    context.TraceIdentifier);
                await RequestErrors.Error(context, 403, "https_required", "Bramka nie rozpoznała HTTPS dla tego żądania do panelu.")
                    .ExecuteAsync(context);
                return;
            }

            var options = context.RequestServices.GetRequiredService<GatewayOptions>();
            if (context.Request.ContentLength > options.MaxRequestBytes)
            {
                await RequestErrors.Error(context, 413, "request_too_large", "Żądanie przekracza dozwolony rozmiar.").ExecuteAsync(context);
                return;
            }

            var path = context.Request.Path;
            if (path.StartsWithSegments("/admin") && context.Request.QueryString.HasValue &&
                (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
            {
                context.Response.Redirect(context.Request.PathBase.Add(path).ToUriComponent());
                return;
            }

            if (path.StartsWithSegments("/api") || path.StartsWithSegments(AndroidEndpoints.Prefix) || path.StartsWithSegments("/webhooks"))
            {
                using var lease = context.RequestServices.GetRequiredService<IpRequestLimit>().Acquire(context);
                if (!lease.IsAcquired)
                {
                    if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
                        headers.RetryAfter = Math.Ceiling(retry.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                    await RequestErrors.Error(context, 429, "rate_limit", "Zbyt wiele żądań.").ExecuteAsync(context);
                    return;
                }
            }

            await next();
        });
    }

    public static GatewayOptions Validate(GatewayOptions options)
    {
        var failures = new List<string>();
        var initial = options.Defaults;
        (string Key, int Value)[] positiveLimits =
        [
            (nameof(options.DatabaseTimeoutSeconds), options.DatabaseTimeoutSeconds),
            (nameof(options.WorkerPollSeconds), options.WorkerPollSeconds),
            (nameof(options.LeaseSeconds), options.LeaseSeconds),
            (nameof(options.ProviderTimeoutSeconds), options.ProviderTimeoutSeconds),
            (nameof(options.ProviderMaxResponseBytes), options.ProviderMaxResponseBytes),
            (nameof(options.PollStatusSeconds), options.PollStatusSeconds),
            (nameof(options.WebhookMaxAgeSeconds), options.WebhookMaxAgeSeconds),
            (nameof(options.RetentionCheckSeconds), options.RetentionCheckSeconds),
            (nameof(options.HistoryRetentionDays), options.HistoryRetentionDays),
            (nameof(options.BatchSize), options.BatchSize),
            (nameof(options.MaxPageSize), options.MaxPageSize),
            (nameof(options.DashboardDays), options.DashboardDays),
            (nameof(options.MaxExportRows), options.MaxExportRows),
            (nameof(options.MaxRequestBytes), options.MaxRequestBytes),
            (nameof(options.ApiRequestsPerMinute), options.ApiRequestsPerMinute),
            (nameof(options.IpRequestsPerMinute), options.IpRequestsPerMinute),
            (nameof(options.LoginRequestsPerMinute), options.LoginRequestsPerMinute),
            (nameof(options.AdminSessionMinutes), options.AdminSessionMinutes),
            (nameof(options.AdminLockoutMinutes), options.AdminLockoutMinutes),
            (nameof(options.AdminFailedAttempts), options.AdminFailedAttempts),
            (nameof(options.AdminMinimumPasswordLength), options.AdminMinimumPasswordLength),
            (nameof(options.LastUsedWriteIntervalSeconds), options.LastUsedWriteIntervalSeconds),
            ($"Defaults:{nameof(initial.RetentionDays)}", initial.RetentionDays),
            ($"Defaults:{nameof(initial.MaxQueueSize)}", initial.MaxQueueSize),
            ($"Defaults:{nameof(initial.MaxMessageLength)}", initial.MaxMessageLength),
            ($"Defaults:{nameof(initial.DefaultTtlSeconds)}", initial.DefaultTtlSeconds),
            ($"Defaults:{nameof(initial.MaxAttempts)}", initial.MaxAttempts),
            ($"Defaults:{nameof(initial.RetryBaseSeconds)}", initial.RetryBaseSeconds),
            ($"GlobalPolicy:{nameof(options.GlobalPolicy.RecipientRateLimitWindowSeconds)}", options.GlobalPolicy.RecipientRateLimitWindowSeconds)
        ];
        foreach (var (key, value) in positiveLimits)
            Require(value > 0, key, "ustaw wartość większą od zera.");

        Require(options.LeaseSeconds > options.ProviderTimeoutSeconds, nameof(options.LeaseSeconds),
            "ustaw wartość większą od Gateway:ProviderTimeoutSeconds.");
        Require(options.AdminTwoFactorMinutes is >= 1 and <= 15, nameof(options.AdminTwoFactorMinutes),
            "ustaw czas potwierdzenia od 1 do 15 minut.");
        Require(options.AdminRecoveryCodeCount is >= 2 and <= 20, nameof(options.AdminRecoveryCodeCount),
            "ustaw liczbę kodów od 2 do 20.");
        Require(!string.IsNullOrWhiteSpace(options.AdminTotpIssuer) && options.AdminTotpIssuer.Length <= 64 &&
            !options.AdminTotpIssuer.Contains(':') && !options.AdminTotpIssuer.Any(char.IsControl),
            nameof(options.AdminTotpIssuer), "podaj nazwę do 64 znaków bez dwukropka i znaków sterujących.");
        Require(options.WebhookClockSkewSeconds >= 0, nameof(options.WebhookClockSkewSeconds), "ustaw wartość nieujemną.");
        Require(options.MockSendDelayMilliseconds >= 0 && options.MockSendDelayMilliseconds < options.LeaseSeconds * 1000L,
            nameof(options.MockSendDelayMilliseconds), "ustaw nieujemne opóźnienie krótsze od dzierżawy kolejki.");
        Require(options.Currency.Length == 3 && options.Currency.All(char.IsAsciiLetterUpper), nameof(options.Currency),
            "podaj trzyliterowy kod waluty wielkimi literami.");
        Require(options.CurrencyMinorDigits is >= 0 and <= 6, nameof(options.CurrencyMinorDigits), "ustaw wartość od 0 do 6.");
        var testCountryCode = options.AdminTestCountryCode;
        Require(testCountryCode.Length is >= 2 and <= 4 && testCountryCode[0] == '+' &&
            testCountryCode[1] is >= '1' and <= '9' && testCountryCode[1..].All(char.IsAsciiDigit),
            nameof(options.AdminTestCountryCode), "podaj znak + i kod kraju.");
        Require(options.AdminTestNationalNumberLength > 0 && options.AdminTestNationalNumberLength <= 16 - testCountryCode.Length,
            nameof(options.AdminTestNationalNumberLength), "podaj długość numeru krajowego zgodną z E.164.");
        Require(!string.IsNullOrWhiteSpace(options.DataDirectory), nameof(options.DataDirectory), "podaj katalog bazy.");
        Require(!string.IsNullOrWhiteSpace(options.KeyDirectory), nameof(options.KeyDirectory), "podaj katalog kluczy.");
        Require(!string.IsNullOrWhiteSpace(options.BackupDirectory), nameof(options.BackupDirectory), "podaj katalog kopii.");

        for (var index = 0; index < options.TrustedProxies.Length; index++)
            Require(options.TrustedProxies[index] == string.Empty || IPAddress.TryParse(options.TrustedProxies[index], out _),
                $"TrustedProxies:{index}", "podaj pojedynczy adres IPv4 albo IPv6.");

        Require(initial.RetentionDays <= options.HistoryRetentionDays, $"Defaults:{nameof(initial.RetentionDays)}",
            "ustaw wartość nie większą od Gateway:HistoryRetentionDays.");
        Require(initial.MaxTtlSeconds >= initial.DefaultTtlSeconds, $"Defaults:{nameof(initial.MaxTtlSeconds)}",
            "ustaw wartość co najmniej równą Gateway:Defaults:DefaultTtlSeconds.");
        Require(initial.RetryMaxSeconds >= initial.RetryBaseSeconds, $"Defaults:{nameof(initial.RetryMaxSeconds)}",
            "ustaw wartość co najmniej równą Gateway:Defaults:RetryBaseSeconds.");
        for (var index = 0; index < options.InitialProviders.Length; index++)
            Require(options.InitialProviders[index].SegmentPriceMinorUnits is not < 0,
                $"InitialProviders:{index}:SegmentPriceMinorUnits", "ustaw nieujemną stawkę segmentu.");

        if (options.Mail.Enabled)
        {
            var mail = options.Mail;
            Require(IPAddress.TryParse(mail.BindAddress, out _), "Mail:BindAddress", "podaj poprawny adres IP nasłuchu.");
            Require(mail.Hostname.Length <= 253 && Uri.CheckHostName(mail.Hostname) == UriHostNameType.Dns,
                "Mail:Hostname", "podaj nazwę hosta SMTP.");
            Require(!string.IsNullOrWhiteSpace(mail.CertificatePath), "Mail:CertificatePath", "podaj plik PKCS#12 dla SMTP.");
            Require(mail.Port is > 0 and <= 65535, "Mail:Port", "podaj port od 1 do 65535.");
            Require(mail.MaxMessageBytes is >= 16384 and <= 10485760, "Mail:MaxMessageBytes", "podaj rozmiar od 16 KiB do 10 MiB.");
            Require(mail.MaxRecipients is >= 1 and <= 100, "Mail:MaxRecipients", "podaj limit od 1 do 100.");
            Require(mail.MaxQueuedMessages is >= 1 and <= 10000, "Mail:MaxQueuedMessages", "podaj limit od 1 do 10000.");
            Require(mail.MaxConnections is >= 1 and <= 100, "Mail:MaxConnections", "podaj limit od 1 do 100.");
            Require(mail.SessionTimeoutSeconds is >= 5 and <= 300, "Mail:SessionTimeoutSeconds", "podaj od 5 do 300 sekund.");
            Require(mail.TransportTimeoutSeconds is >= 1 and <= 120, "Mail:TransportTimeoutSeconds", "podaj od 1 do 120 sekund.");
            Require(mail.MessageTtlSeconds is >= 60 and <= 86400, "Mail:MessageTtlSeconds", "podaj od 60 do 86400 sekund.");
            Require(mail.RetryDelaySeconds is >= 1 and <= 3600, "Mail:RetryDelaySeconds", "podaj od 1 do 3600 sekund.");
            Require(mail.MaxAttempts is >= 1 and <= 10, "Mail:MaxAttempts", "podaj limit od 1 do 10.");
            Require(mail.DailyRecipientLimit is >= 1 and <= 100000, "Mail:DailyRecipientLimit", "podaj limit od 1 do 100000.");
        }

        if (failures.Count > 0)
            throw new OptionsValidationException("Gateway", typeof(GatewayOptions), failures);

        options.TrustedProxies = options.TrustedProxies.Where(address => address.Length != 0).ToArray();
        return options;

        void Require(bool valid, string key, string requirement)
        {
            if (!valid)
                failures.Add($"Gateway:{key} - {requirement}");
        }
    }
}

public sealed class IpRequestLimit(GatewayOptions options) : IDisposable
{
    private readonly PartitionedRateLimiter<HttpContext> limiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = options.IpRequestsPerMinute,
                Window = TimeSpan.FromMinutes(1)
            }));

    public RateLimitLease Acquire(HttpContext context) => limiter.AttemptAcquire(context);
    public void Dispose() => limiter.Dispose();
}
