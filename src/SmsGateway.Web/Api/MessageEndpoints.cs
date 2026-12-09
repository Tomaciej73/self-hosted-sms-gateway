using Microsoft.AspNetCore.Mvc;
using SmsGateway.Application;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.Web.Api;

public sealed record SendMessageBody(string? Recipient, string? Message, int? TtlSeconds,
    DateTimeOffset? ScheduledAt, DateTimeOffset? ExpiresAt, bool Transliterate = false);

public sealed record MessageView(
    Guid Id, string IdempotencyKey, string? Recipient, string? Message, SmsStatus Status, SmsEncoding Encoding,
    int EstimatedSegmentCount, int? ActualSegmentCount, long? EstimatedCostMinorUnits, long? ActualCostMinorUnits,
    string Currency, Guid ProviderId, string? ProviderMessageId, int AttemptCount, bool IsSimulated, DateTime CreatedAt,
    DateTime ScheduledAt, DateTime? AcceptedAt, DateTime? SentAt, DateTime? DeliveredAt, DateTime? FailedAt,
    DateTime ExpiresAt, DateTime? NextRetryAt, string? LastErrorCode, string? LastErrorMessage)
{
    public static MessageView From(SmsMessage message) => new(message.Id, message.IdempotencyKey, message.Recipient,
        message.Message, message.Status, message.Encoding, message.EstimatedSegmentCount, message.ActualSegmentCount,
        message.EstimatedCostMinorUnits, message.ActualCostMinorUnits, message.Currency, message.ProviderId,
        message.ProviderMessageId, message.AttemptCount, message.IsSimulated, message.CreatedAt, message.ScheduledAt,
        message.AcceptedAt, message.SentAt, message.DeliveredAt, message.FailedAt, message.ExpiresAt,
        message.NextRetryAt, message.LastErrorCode, message.LastErrorMessage);
}

public static class MessageEndpoints
{
    public const string IdempotencyHeader = "Idempotency-Key";

    public static void MapMessages(this WebApplication app)
    {
        var api = app.MapGroup(GatewayContract.ApiPrefix).WithTags("Gateway")
            .RequireAuthorization(ClientAuthentication.ApiScheme).RequireRateLimiting("client");

        api.MapPost("/messages", async (
            HttpContext context, [FromHeader(Name = IdempotencyHeader)] string? idempotencyKey,
            SendMessageBody body, SmsQueue queue, CancellationToken ct) =>
        {
            var receipt = await queue.EnqueueAsync(new SubmitSms(ClientAuthentication.ApplicationId(context),
                idempotencyKey, body.Recipient, body.Message, body.TtlSeconds, body.ScheduledAt, body.ExpiresAt, body.Transliterate), ct);
            var view = MessageView.From(receipt.Message);
            return receipt.AlreadyExisted
                ? Results.Ok(view)
                : Results.Accepted($"{GatewayContract.ApiPrefix}/messages/{view.Id}", view);
        }).Produces<MessageView>(200).Produces<MessageView>(202).ProducesProblem(400).ProducesProblem(409)
            .ProducesProblem(429).ProducesProblem(503);

        api.MapGet("/messages/{id:guid}", async (Guid id, HttpContext context, MessageQueries messages, CancellationToken ct) =>
            MessageView.From(await messages.GetAsync(ClientAuthentication.ApplicationId(context), id, ct)));

        api.MapGet("/messages", async (HttpContext context, MessageQueries messages, int? page, int? pageSize,
            SmsStatus? status, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct) =>
        {
            var result = await messages.ListAsync(ClientAuthentication.ApplicationId(context), page, pageSize, status, from, to, ct);
            return new Page<MessageView>(result.PageNumber, result.PageSize, result.Total, result.Items.Select(MessageView.From).ToArray());
        });

        api.MapPost("/messages/{id:guid}/cancel", async (Guid id, HttpContext context, SmsQueue queue, CancellationToken ct) =>
            MessageView.From(await queue.CancelAsync(ClientAuthentication.ApplicationId(context), id, ct)));

        api.MapGet("/usage", (HttpContext context, MessageQueries messages, CancellationToken ct) =>
            messages.UsageAsync(ClientAuthentication.ApplicationId(context), ct));
        api.MapGet("/balance", (HttpContext context, MessageQueries messages, CancellationToken ct) =>
            messages.BalanceAsync(ClientAuthentication.ApplicationId(context), ct));
        api.MapGet("/health", () => TypedResults.Ok(new { status = "available" }));
    }
}
