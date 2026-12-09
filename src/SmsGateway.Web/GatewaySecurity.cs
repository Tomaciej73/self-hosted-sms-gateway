using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using SmsGateway.Application;
using SmsGateway.Web.Api;

namespace SmsGateway.Web;

public static class GatewaySecurity
{
    public static void AddGatewaySecurity(this WebApplicationBuilder builder)
    {
        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole();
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
                headers.CacheControl = "no-store";
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";
                headers.ContentSecurityPolicy = "default-src 'self'; base-uri 'self'; frame-ancestors 'none'; object-src 'none'; form-action 'self'";
                headers["X-Frame-Options"] = "DENY";
                return Task.CompletedTask;
            });
            if (!app.Environment.IsDevelopment() && !context.Request.IsHttps && context.Request.Path.StartsWithSegments("/admin"))
            {
                await RequestErrors.Error(context, 403, "https_required", "Panel administratora wymaga HTTPS.").ExecuteAsync(context);
                return;
            }

            var options = context.RequestServices.GetRequiredService<GatewayOptions>();
            if (context.Request.ContentLength > options.MaxRequestBytes)
            {
                await RequestErrors.Error(context, 413, "request_too_large", "Żądanie przekracza dozwolony rozmiar.").ExecuteAsync(context);
                return;
            }

            var path = context.Request.Path;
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
        if (new[] { options.DatabaseTimeoutSeconds, options.WorkerPollSeconds, options.LeaseSeconds,
            options.ProviderTimeoutSeconds, options.ProviderMaxResponseBytes, options.PollStatusSeconds,
            options.WebhookMaxAgeSeconds, options.RetentionCheckSeconds, options.HistoryRetentionDays, options.BatchSize,
            options.MaxPageSize, options.DashboardDays, options.MaxExportRows, options.MaxRequestBytes,
            options.ApiRequestsPerMinute, options.IpRequestsPerMinute, options.LoginRequestsPerMinute, options.AdminSessionMinutes,
            options.AdminLockoutMinutes, options.AdminFailedAttempts, options.AdminMinimumPasswordLength,
            options.LastUsedWriteIntervalSeconds }.Any(value => value <= 0) ||
            options.LeaseSeconds <= options.ProviderTimeoutSeconds || options.WebhookClockSkewSeconds < 0 ||
            options.MockSendDelayMilliseconds < 0 || options.MockSendDelayMilliseconds >= options.LeaseSeconds * 1000L ||
            options.Currency.Length != 3 || !options.Currency.All(char.IsAsciiLetterUpper) ||
            options.CurrencyMinorDigits is < 0 or > 6 ||
            options.TrustedProxies.Any(address => !IPAddress.TryParse(address, out _)) ||
            string.IsNullOrWhiteSpace(options.DataDirectory) || string.IsNullOrWhiteSpace(options.KeyDirectory) ||
            string.IsNullOrWhiteSpace(options.BackupDirectory))
            throw new InvalidOperationException("Gateway configuration contains invalid limits, paths, currency or proxy addresses.");

        var initial = options.Defaults;
        if (initial.RetentionDays <= 0 || initial.RetentionDays > options.HistoryRetentionDays ||
            initial.MaxQueueSize <= 0 || initial.MaxMessageLength <= 0 || initial.DefaultTtlSeconds <= 0 ||
            initial.MaxTtlSeconds < initial.DefaultTtlSeconds || initial.MaxAttempts <= 0 ||
            initial.RetryBaseSeconds <= 0 || initial.RetryMaxSeconds < initial.RetryBaseSeconds ||
            options.GlobalPolicy.RecipientRateLimitWindowSeconds <= 0 ||
            options.InitialProviders.Any(provider => provider.SegmentPriceMinorUnits < 0))
            throw new InvalidOperationException("Gateway settings contain invalid initial retention, pricing or queue values.");

        return options;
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
