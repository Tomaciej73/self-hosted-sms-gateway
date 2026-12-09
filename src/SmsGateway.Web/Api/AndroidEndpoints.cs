using System.Text.Json.Serialization;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.Web.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AndroidText(string? Text);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AndroidSendBody(string? Id, AndroidText? TextMessage, string[]? PhoneNumbers, int? Ttl);

public sealed record AndroidError(int Code, string Message);
public sealed record AndroidRecipient(string PhoneNumber, string State, string? Error = null);
public sealed record AndroidState(string Id, string DeviceId, string State, DateTime CreatedAt,
    DateTime ScheduleAt, AndroidRecipient[] Recipients);

public static class AndroidEndpoints
{
    public const string Prefix = "/3rdparty/v1";

    public static void MapAndroidMessages(this WebApplication app)
    {
        var group = app.MapGroup(Prefix).WithTags("SMSGate compatibility")
            .RequireAuthorization(ClientAuthentication.BasicScheme).RequireRateLimiting("client");

        group.MapPost("/messages", async (HttpContext context, AndroidSendBody body, SmsQueue queue, CancellationToken ct) =>
        {
            if (body.PhoneNumbers is not { Length: 1 } || body.TextMessage is null || body.Id?.Length > 36 ||
                body.Ttl is < 5)
                throw SubmissionRules.Invalid("unsupported_smsgate_payload", "Podaj jednego odbiorcę, treść, ID do 36 znaków i TTL co najmniej 5 s.");
            var id = body.Id ?? Guid.NewGuid().ToString();
            var receipt = await queue.EnqueueAsync(new SubmitSms(
                ClientAuthentication.ApplicationId(context), id, body.PhoneNumbers[0], body.TextMessage.Text, body.Ttl), ct);
            if (receipt.AlreadyExisted)
                return RequestErrors.Error(context, 409, "duplicate_message", "Wiadomość o tym identyfikatorze już istnieje.");
            return Results.Accepted($"{Prefix}/messages/{Uri.EscapeDataString(id)}", ToLegacyState(receipt.Message));
        }).Produces<AndroidState>(202).Produces<AndroidError>(409);

        group.MapGet("/messages/{id}", async (string id, HttpContext context, MessageQueries messages, CancellationToken ct) =>
            ToLegacyState(await messages.GetByClientKeyAsync(ClientAuthentication.ApplicationId(context), id, ct)));
    }

    private static AndroidState ToLegacyState(SmsMessage message)
    {
        var state = message.Status switch
        {
            SmsStatus.Accepted => "Processed",
            SmsStatus.Sent => "Sent",
            SmsStatus.Delivered => "Delivered",
            SmsStatus.Cancelled => "Cancelled",
            SmsStatus.Expired or SmsStatus.Failed => "Failed",
            _ => "Pending"
        };
        var recipient = message.Recipient ?? message.RecipientFingerprint[..Math.Min(message.RecipientFingerprint.Length, 16)];
        return new AndroidState(message.IdempotencyKey, message.ProviderId.ToString("N")[..21], state,
            message.CreatedAt, message.ScheduledAt, [new AndroidRecipient(recipient, state, message.LastErrorCode)]);
    }
}
