using System.Net;
using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.Infrastructure.Email;

public sealed class EmailGateway(GatewayDbContext db, GatewayOptions options, EmailCertificates certificates, TimeProvider clock)
{
    public async Task<EmailSettings> GetAsync(CancellationToken ct) =>
        await db.EmailSettings.AsNoTracking().SingleOrDefaultAsync(ct) ??
        new EmailSettings { DailyRecipientLimit = options.Mail.DefaultDailyRecipientLimit };

    public async Task SaveAsync(string hostname, int dailyLimit, bool enabled, bool replaceTrust, string actor, CancellationToken ct)
    {
        hostname = hostname.Trim().TrimEnd('.').ToLowerInvariant();
        if (hostname.Length > 253 || !hostname.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or ':' or '-') ||
            Uri.CheckHostName(hostname) == UriHostNameType.Unknown || dailyLimit is < 1 or > EmailSettings.MaxDailyRecipientLimit)
            throw SubmissionRules.Invalid("invalid_email_settings", "Podaj nazwę hosta lub adres IP bez portu i poprawny limit odbiorców.");
        if (IPAddress.TryParse(hostname, out var address))
            hostname = address.ToString();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var settings = await db.EmailSettings.SingleOrDefaultAsync(ct);
        if (settings is null)
        {
            settings = new EmailSettings();
            db.EmailSettings.Add(settings);
        }

        var generate = replaceTrust || enabled && settings.ProtectedAuthority is null;
        if (generate)
            certificates.GenerateAuthority(settings);
        else if (enabled && settings.AuthorityExpiresAt <= clock.GetUtcNow().UtcDateTime)
            throw SubmissionRules.Invalid("email_authority_expired", "Certyfikat zaufania wygasł. Zaznacz utworzenie nowego certyfikatu zaufania.");

        if (generate || settings.Enabled != enabled || settings.Hostname != hostname)
            settings.ListenerRevision = Guid.NewGuid();
        settings.Enabled = enabled;
        settings.Hostname = hostname;
        settings.DailyRecipientLimit = dailyLimit;
        QueueTransitions.Audit(db, "admin", actor, replaceTrust ? "email_authority_replaced" : "email_settings_saved",
            "email_settings", "global", clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
