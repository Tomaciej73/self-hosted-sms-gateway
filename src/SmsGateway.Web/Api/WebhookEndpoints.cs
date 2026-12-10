using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;
using SmsGateway.Application.Providers;
using SmsGateway.Application.Queue;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Providers;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.Web.Api;

public static class WebhookEndpoints
{
    public static void MapProviderWebhooks(this WebApplication app) =>
        app.MapPost("/webhooks/{providerId:guid}", async (
            Guid providerId, HttpContext context, GatewayDbContext db, SmsProviderRegistry registry, ProviderSecrets secrets,
            GatewayOptions options, DeliveryReconciler reconciler, TimeProvider clock, CancellationToken ct) =>
        {
            if (!context.Request.IsHttps)
                return Results.NotFound();
            var provider = await db.SmsProviders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == providerId && x.Enabled, ct);
            if (provider is null || registry.Find(provider.Type) is not { } implementation ||
                !implementation.Capabilities.HasFlag(SmsProviderCapabilities.Webhook) || implementation is not ISmsWebhookProvider decoder)
                return Results.NotFound();

            var request = context.Request;
            var signature = request.Headers["X-Webhook-Signature"];
            if (signature.Count != 1)
                return Results.Unauthorized();
            var now = clock.GetUtcNow();
            var currentSecret = secrets.GetWebhookSecret(provider);
            var previousExpiry = secrets.Get(provider.CredentialReference, "PreviousWebhookSecretUntil");
            var previousSecret = provider.ProtectedWebhookSecret is null &&
                DateTimeOffset.TryParse(previousExpiry, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var expiresAt) && expiresAt > now
                ? secrets.Get(provider.CredentialReference, "PreviousWebhookSecret")
                : null;

            var body = await ReadLimitedAsync(request, options.MaxRequestBytes, ct);
            if (!WebhookSignature.Verify(body, signature.ToString(), currentSecret, previousSecret))
                return Results.Unauthorized();
            IReadOnlyList<ProviderStatusItem> items;
            try
            {
                items = decoder.DecodeWebhook(body);
            }
            catch (JsonException)
            {
                throw SubmissionRules.Invalid("invalid_webhook", "Treść webhooka ma nieprawidłowy format.");
            }
            if (decoder.HasSignedEventTimestamp && items.Any(item =>
                    item.OccurredAt < now.UtcDateTime.AddSeconds(-options.WebhookMaxAgeSeconds) ||
                    item.OccurredAt > now.UtcDateTime.AddSeconds(options.WebhookClockSkewSeconds)))
                throw SubmissionRules.Invalid("webhook_timestamp", "Czas webhooka wykracza poza dozwolony zakres.");
            await reconciler.StoreAsync(provider.Id, items, ct);
            return Results.NoContent();
        }).WithTags("Provider webhooks");

    private static async Task<byte[]> ReadLimitedAsync(HttpRequest request, int limit, CancellationToken cancellationToken)
    {
        if (request.ContentLength > limit)
            throw new BadHttpRequestException("Request too large.", StatusCodes.Status413PayloadTooLarge);
        using var body = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (body.Length + read > limit)
                throw new BadHttpRequestException("Request too large.", StatusCodes.Status413PayloadTooLarge);
            body.Write(buffer, 0, read);
        }
        return body.ToArray();
    }
}
