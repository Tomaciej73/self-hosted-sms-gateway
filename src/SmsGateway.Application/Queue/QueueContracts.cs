using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SmsGateway.Application.Providers;
using SmsGateway.Domain;

namespace SmsGateway.Application.Queue;

public enum GatewayError { Validation, NotFound, Conflict, Limit, Unavailable }

public sealed class GatewayException(GatewayError kind, string code, string message) : Exception(message)
{
    public GatewayError Kind { get; } = kind;
    public string Code { get; } = code;
}

public sealed record SubmitSms(
    Guid ClientApplicationId, string? Key, string? Recipient, string? Text, int? TtlSeconds = null,
    DateTimeOffset? ScheduledAt = null, DateTimeOffset? ExpiresAt = null, bool Transliterate = false);

public sealed record QueueReceipt(SmsMessage Message, bool AlreadyExisted);
public sealed record AdminSubmission(Guid ProviderId, string ActorId, bool ExpectedSimulation, bool Standalone = false);

public sealed record DispatchLease(
    Guid MessageId, Guid Token, SmsProvider Provider, SmsProviderSendRequest Request);

public static partial class SubmissionRules
{
    public static bool IsValidKey(string? value) => value is not null && IdempotencyPattern().IsMatch(value);

    public static void Validate(SubmitSms submission)
    {
        if (!IsValidKey(submission.Key))
            throw Invalid("invalid_idempotency_key", "Podaj prawidłowy klucz idempotencji.");
        if (!ProviderIdentity.IsE164(submission.Recipient))
            throw Invalid("invalid_recipient", "Podaj numer w formacie E.164.");
        if (string.IsNullOrWhiteSpace(submission.Text) || submission.Text.Contains('\0'))
            throw Invalid("invalid_message", "Wiadomość musi zawierać treść.");
        if (submission.TtlSeconds is <= 0 || submission.TtlSeconds is not null && submission.ExpiresAt is not null)
            throw Invalid("invalid_ttl", "Ustaw dodatni TTL albo czas wygaśnięcia.");
    }

    public static string Fingerprint(SubmitSms submission)
    {
        var canonical = JsonSerializer.SerializeToUtf8Bytes(new
        {
            submission.Recipient, submission.Text, submission.TtlSeconds, submission.Transliterate,
            ScheduledAt = submission.ScheduledAt?.UtcDateTime,
            ExpiresAt = submission.ExpiresAt?.UtcDateTime
        });
        return Convert.ToHexStringLower(SHA256.HashData(canonical));
    }

    public static (DateTime Scheduled, DateTime Expires) ResolveTimes(SubmitSms command, GatewaySettings settings, DateTime now)
    {
        var deadline = now.AddSeconds(settings.MaxTtlSeconds);
        var ttl = command.TtlSeconds ?? settings.DefaultTtlSeconds;
        if (command.ExpiresAt is null && ttl > settings.MaxTtlSeconds)
            throw Invalid("invalid_ttl", "Termin ważności przekracza dozwolony zakres.");
        var expires = command.ExpiresAt?.UtcDateTime ?? now.AddSeconds(ttl);
        var schedule = command.ScheduledAt?.UtcDateTime ?? now;
        if (schedule < now)
            schedule = now;

        if (expires > deadline || expires <= schedule)
            throw Invalid("invalid_expiration", "Termin ważności musi obejmować zaplanowaną wysyłkę.");
        return (schedule, expires);
    }

    public static GatewayException Invalid(string code, string message) => new(GatewayError.Validation, code, message);

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._:-]{0,127}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdempotencyPattern();
}
