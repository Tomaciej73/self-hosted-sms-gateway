using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.Infrastructure.Security;

public sealed record NewApiCredential(Guid Id, string Prefix, string Secret);
public sealed record ClientIdentity(Guid ApplicationId, Guid CredentialId);

public sealed class ApiCredentials(GatewayDbContext db, GatewayOptions options, TimeProvider clock)
{
    public async Task<NewApiCredential> CreateAsync(
        Guid applicationId, string name, DateTime? expires, string actor, CancellationToken cancellationToken)
    {
        name = name.Trim();
        var now = clock.GetUtcNow().UtcDateTime;
        if (name.Length is 0 or > 100 || expires <= now)
            throw SubmissionRules.Invalid("invalid_credential", "Podaj nazwę i przyszłą datę wygaśnięcia klucza.");
        if (!await db.ClientApplications.AnyAsync(x => x.Id == applicationId, cancellationToken))
            throw new GatewayException(GatewayError.NotFound, "application_not_found", "Aplikacja nie istnieje.");
        var prefix = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var secret = $"{prefix}.{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))}";
        var credential = new ApiCredential
        {
            Id = Guid.NewGuid(), ClientApplicationId = applicationId, Name = name, KeyPrefix = prefix,
            KeyHash = Convert.ToHexStringLower(Hash(secret)), Enabled = true, CreatedAt = now, ExpiresAt = expires
        };
        db.ApiCredentials.Add(credential);
        QueueTransitions.Audit(db, "admin", actor, "api_key_created", "credential", credential.Id.ToString(), now);
        await db.SaveChangesAsync(cancellationToken);
        return new NewApiCredential(credential.Id, prefix, secret);
    }

    public async Task RevokeAsync(Guid credentialId, string actor, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var credential = await db.ApiCredentials.SingleOrDefaultAsync(x => x.Id == credentialId, cancellationToken) ??
            throw new GatewayException(GatewayError.NotFound, "credential_not_found", "Klucz nie istnieje.");
        if (credential.RevokedAt is not null)
            return;
        var now = clock.GetUtcNow().UtcDateTime;
        credential.RevokedAt = now;
        credential.Enabled = false;
        QueueTransitions.Audit(db, "admin", actor, "api_key_revoked", "credential", credential.Id.ToString(), now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<ClientIdentity?> AuthenticateAsync(string secret, string? basicUserName, CancellationToken cancellationToken)
    {
        if (secret.Length != 81 || secret[16] != '.' || !secret[..16].All(Uri.IsHexDigit) ||
            !secret[17..].All(Uri.IsHexDigit))
            return null;
        var prefix = secret[..16];
        if (basicUserName is not null && !string.Equals(prefix, basicUserName, StringComparison.Ordinal))
            return null;
        var now = clock.GetUtcNow().UtcDateTime;
        var credential = await db.ApiCredentials.AsNoTracking().SingleOrDefaultAsync(x =>
            x.KeyPrefix == prefix && x.Enabled && x.RevokedAt == null &&
            (x.ExpiresAt == null || x.ExpiresAt > now) && x.ClientApplication.Enabled, cancellationToken);

        var expected = credential is null ? new byte[32] : Convert.FromHexString(credential.KeyHash);
        if (!CryptographicOperations.FixedTimeEquals(Hash(secret), expected) || credential is null)
            return null;

        var stale = now.AddSeconds(-options.LastUsedWriteIntervalSeconds);
        if (credential.LastUsedAt is null || credential.LastUsedAt <= stale)
        {
            await db.ApiCredentials.Where(x => x.Id == credential.Id && x.RevokedAt == null &&
                (x.LastUsedAt == null || x.LastUsedAt <= stale))
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.LastUsedAt, now), cancellationToken);
        }
        return new ClientIdentity(credential.ClientApplicationId, credential.Id);
    }

    private static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));
}
