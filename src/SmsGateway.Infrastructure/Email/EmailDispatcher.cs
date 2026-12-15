using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;

namespace SmsGateway.Infrastructure.Email;

public sealed class EmailDispatcher(GatewayDbContext db, GatewayOptions options, TimeProvider clock, EmailProtection protection,
    EmailTransportClient transport)
{
    public async Task<bool> DispatchOneAsync(CancellationToken ct)
    {
        if (!await db.EmailSettings.AnyAsync(row => row.Enabled, ct))
            return false;
        var job = await ClaimAsync(ct);
        if (job is null)
            return false;
        var outcome = await DeliverAsync(job, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var next = now.AddSeconds(options.Mail.RetryDelaySeconds);
        var state = outcome.State == EmailState.Queued && (job.Attempts >= options.Mail.MaxAttempts || next >= job.ExpiresAt)
            ? EmailState.Failed : outcome.State;
        await db.EmailMessages.Where(row => row.Id == job.Id && row.State == EmailState.Sending && row.Attempts == job.Attempts)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.State, state)
                .SetProperty(row => row.ResultCode, outcome.Code)
                .SetProperty(row => row.LeaseUntil, (DateTime?)null)
                .SetProperty(row => row.NextAttemptAt, next)
                .SetProperty(row => row.ProtectedPayload, row => state == EmailState.Queued ? row.ProtectedPayload : null), ct);
        return true;
    }

    private async Task<EmailMessage?> ClaimAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await db.EmailSettings.AnyAsync(row => row.Enabled, ct))
            return null;

        await db.EmailMessages.Where(row => row.State == EmailState.Sending && row.LeaseUntil <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(row => row.State, EmailState.Unknown)
                .SetProperty(row => row.ResultCode, "interrupted")
                .SetProperty(row => row.ProtectedPayload, (byte[]?)null)
                .SetProperty(row => row.LeaseUntil, (DateTime?)null), ct);
        await db.EmailMessages.Where(row => row.State == EmailState.Queued && row.ExpiresAt <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(row => row.State, EmailState.Expired)
                .SetProperty(row => row.ResultCode, "expired")
                .SetProperty(row => row.ProtectedPayload, (byte[]?)null), ct);
        var row = await db.EmailMessages.AsNoTracking().Include(item => item.Application).Include(item => item.Transport)
            .Where(item => item.State == EmailState.Queued && item.NextAttemptAt <= now)
            .OrderBy(item => item.NextAttemptAt).ThenBy(item => item.Id).FirstOrDefaultAsync(ct);
        if (row is not null)
        {
            row.Attempts++;
            await db.EmailMessages.Where(item => item.Id == row.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(item => item.State, EmailState.Sending)
                    .SetProperty(item => item.Attempts, row.Attempts)
                    .SetProperty(item => item.LeaseUntil, now.AddSeconds(Math.Max(options.LeaseSeconds, options.Mail.TransportTimeoutSeconds * 2))), ct);
        }
        await tx.CommitAsync(ct);
        return row;
    }

    private async Task<EmailDelivery> DeliverAsync(EmailMessage job, CancellationToken ct)
    {
        if (!job.Application.Enabled || !job.Transport.Enabled)
            return new(EmailState.Failed, "disabled");
        EmailPayload? payload;
        try
        {
            payload = job.ProtectedPayload is { } content
                ? JsonSerializer.Deserialize<EmailPayload>(protection.Message(job.Id).Unprotect(content)) : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return new(EmailState.Failed, "payload_unavailable");
        }
        if (payload is null)
            return new(EmailState.Failed, "payload_unavailable");
        if (!EmailQueue.SameAddress(payload.Sender, job.Application.Sender))
            return new(EmailState.Failed, "sender_changed");
        return await transport.SendAsync(job.Transport, payload, ct);
    }
}
