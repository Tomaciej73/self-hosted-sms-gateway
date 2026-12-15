using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using SmsGateway.Application;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.Infrastructure.Email;

internal sealed record EmailPayload(string Sender, string[] Recipients, byte[] Mime);

public sealed class EmailQueue(GatewayDbContext db, GatewayOptions options, TimeProvider clock, EmailProtection protection)
{
    public Task<Guid> EnqueueAsync(EmailIdentity identity, string sender, string[] recipients, byte[] mime, CancellationToken ct) =>
        EnqueueAsync(identity.Id, identity.KeyHash, sender, recipients, mime, null, ct);

    public async Task<Guid> EnqueueTestAsync(Guid applicationId, string recipient, string actor, CancellationToken ct)
    {
        if (!EmailAdministration.IsAddress(recipient))
            throw SubmissionRules.Invalid("email_invalid_recipient", "Podaj poprawny adres odbiorcy testu.");
        var sender = await db.EmailApplications.Where(row => row.Id == applicationId).Select(row => row.Sender)
            .SingleOrDefaultAsync(ct) ?? throw new GatewayException(GatewayError.NotFound, "email_application_not_found", "Aplikacja e-mail nie istnieje.");
        using var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(sender));
        message.To.Add(MailboxAddress.Parse(recipient));
        message.Subject = "Test bramki e-mail";
        message.Body = new TextPart("plain") { Text = "To jest wiadomość testowa wysłana z panelu bramki." };
        using var stream = new MemoryStream();
        await message.WriteToAsync(stream, ct);
        return await EnqueueAsync(applicationId, null, sender, [recipient], stream.ToArray(), actor, ct);
    }

    private async Task<Guid> EnqueueAsync(Guid applicationId, string? keyHash, string sender, string[] recipients, byte[] mime,
        string? actor, CancellationToken ct)
    {
        if (mime.Length == 0 || mime.Length > options.Mail.MaxMessageBytes)
            throw SubmissionRules.Invalid("email_size", "Wiadomość przekracza dozwolony rozmiar.");
        if (!EmailAdministration.IsAddress(sender) || recipients.Length == 0 || recipients.Length > options.Mail.MaxRecipients ||
            !recipients.All(EmailAdministration.IsAddress))
            throw SubmissionRules.Invalid("email_address", "Sprawdź adresy i liczbę odbiorców.");

        using var input = new MemoryStream(mime, writable: false);
        try
        {
            using var parsed = await MimeMessage.LoadAsync(input, ct);
            if (parsed.From.Count != 1 || parsed.From[0] is not MailboxAddress from || !SameAddress(from.Address, sender) ||
                parsed.Sender is { } author && !SameAddress(author.Address, sender) ||
                parsed.ResentFrom.Count != 0 || parsed.ResentSender is not null)
                throw SubmissionRules.Invalid("email_sender_forbidden", "Adres w nagłówku Od musi odpowiadać nadawcy aplikacji.");
        }
        catch (FormatException)
        {
            throw SubmissionRules.Invalid("email_invalid_mime", "Nieprawidłowy format wiadomości e-mail.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var dailyLimit = await db.EmailSettings.Where(row => row.Enabled)
            .Select(row => (int?)row.DailyRecipientLimit).SingleOrDefaultAsync(ct);
        if (dailyLimit is null)
            throw new GatewayException(GatewayError.Unavailable, "email_disabled", "Poczta SMTP jest wyłączona.");

        var app = await db.EmailApplications.AsNoTracking().Include(row => row.Transport)
            .SingleOrDefaultAsync(row => row.Id == applicationId && row.Enabled, ct);
        if (app is null || keyHash is not null && app.KeyHash != keyHash)
            throw SubmissionRules.Invalid("email_application_disabled", "Aplikacja e-mail jest nieaktywna lub klucz został zmieniony.");
        if (!SameAddress(sender, app.Sender))
            throw SubmissionRules.Invalid("email_sender_forbidden", "Nadawca SMTP musi być zgodny z adresem przypisanym aplikacji.");
        if (!app.Transport.Enabled)
            throw new GatewayException(GatewayError.Unavailable, "email_transport_disabled", "Dostawca SMTP jest wyłączony.");

        var now = clock.GetUtcNow().UtcDateTime;
        var today = db.EmailMessages.Where(row => row.EnqueuedAt >= now.Date);
        var applicationUsed = await today.Where(row => row.ApplicationId == app.Id).SumAsync(row => (long)row.RecipientCount, ct);
        var totalUsed = await today.SumAsync(row => (long)row.RecipientCount, ct);
        if (applicationUsed + recipients.Length > app.DailyRecipientLimit ||
            totalUsed + recipients.Length > dailyLimit.Value)
            throw new GatewayException(GatewayError.Limit, "email_daily_limit", "Osiągnięto dzienny limit odbiorców SMTP.");
        if (await db.EmailMessages.CountAsync(row => row.ProtectedPayload != null, ct) >= options.Mail.MaxQueuedMessages)
            throw new GatewayException(GatewayError.Limit, "email_queue_full", "Kolejka e-mail jest pełna.");

        var id = Guid.NewGuid();
        var content = new EmailPayload(sender, recipients, mime);
        db.EmailMessages.Add(new EmailMessage
        {
            Id = id, ApplicationId = applicationId, TransportId = app.TransportId, RecipientCount = recipients.Length,
            EnqueuedAt = now, ExpiresAt = now.AddSeconds(options.Mail.MessageTtlSeconds), NextAttemptAt = now,
            State = EmailState.Queued, ProtectedPayload = protection.Message(id).Protect(JsonSerializer.SerializeToUtf8Bytes(content))
        });
        if (actor is not null)
            QueueTransitions.Audit(db, "admin", actor, "email_test_enqueued", "email_message", id.ToString(), now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return id;
    }

    internal static bool SameAddress(string left, string right) => left.Equals(right, StringComparison.OrdinalIgnoreCase);
}
