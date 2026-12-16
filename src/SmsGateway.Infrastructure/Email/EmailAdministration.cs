using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using SmsGateway.Application;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.Infrastructure.Email;

public sealed record EmailIdentity(Guid Id, string Sender, string KeyHash);

public sealed class EmailAdministration(GatewayDbContext db, TimeProvider clock, EmailProtection protection)
{
    public static bool IsAddress(string address) =>
        address.Length is > 0 and <= 254 && address.Contains('@') &&
        address.All(c => char.IsAscii(c) && !char.IsControl(c) && !char.IsWhiteSpace(c)) &&
        MailboxAddress.TryParse(address, out var mailbox) && mailbox.Address == address;

    public async Task<EmailTransport> SaveTransportAsync(EmailTransport input, string password, string actor, CancellationToken ct)
    {
        input.Host = input.Host.Trim();
        input.Name = input.Name.Trim();
        if (input.Name.Length is 0 or > 100 || input.Host.Length > 253 ||
            Uri.CheckHostName(input.Host) == UriHostNameType.Unknown || input.Port is < 1 or > 65535 ||
            input.Username?.Length > 256 || password.Length > 1024 ||
            input.Username is null && password.Length > 0)
            throw SubmissionRules.Invalid("invalid_email_transport", "Sprawdź nazwę, adres, port i dane logowania SMTP.");

        string? trustedAuthority = null;
        if (input.TrustedAuthority is { } pem)
        {
            try
            {
                if (pem.Length > EmailTransport.MaxAuthorityLength)
                    throw new CryptographicException();
                using var certificate = X509Certificate2.CreateFromPem(pem);
                if (!certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(extension => extension.CertificateAuthority))
                    throw new CryptographicException();
                trustedAuthority = certificate.ExportCertificatePem();
            }
            catch (CryptographicException)
            {
                throw SubmissionRules.Invalid("invalid_email_transport_ca", "Wklej publiczny certyfikat CA dostawcy w formacie PEM.");
            }
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var existing = input.Id == Guid.Empty ? null : await TransportAsync(input.Id, ct);
        if (await db.EmailTransports.AnyAsync(row => row.Id != input.Id && row.Name == input.Name, ct))
            throw SubmissionRules.Invalid("duplicate_email_transport", "Dostawca SMTP o tej nazwie już istnieje.");

        var id = existing?.Id ?? Guid.NewGuid();
        var sameEndpoint = existing is not null && existing.Host == input.Host && existing.Port == input.Port &&
            existing.ImplicitTls == input.ImplicitTls && existing.Username == input.Username;
        var savedPassword = password.Length > 0 ? protection.Transport(id).Protect(password)
            : sameEndpoint ? existing!.ProtectedPassword : null;
        if (input.Username is not null && savedPassword is null)
            throw SubmissionRules.Invalid("smtp_password_required", "Wpisz hasło SMTP dla tego połączenia.");

        var transport = existing ?? new EmailTransport { Id = id };
        transport.Name = input.Name;
        transport.Host = input.Host;
        transport.Port = input.Port;
        transport.ImplicitTls = input.ImplicitTls;
        transport.Enabled = input.Enabled;
        transport.Username = input.Username;
        transport.ProtectedPassword = input.Username is null ? null : savedPassword;
        transport.TrustedAuthority = trustedAuthority;
        if (existing is null)
            db.EmailTransports.Add(transport);
        Audit("email_transport_saved", actor, "email_transport", id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return transport;
    }

    public async Task SaveApplicationAsync(EmailApplication input, string actor, CancellationToken ct)
    {
        var login = input.Login.Trim().ToLowerInvariant();
        if (login.Length is < 2 or > 64 || !char.IsAsciiLetterOrDigit(login[0]) ||
            !login.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') ||
            !IsAddress(input.Sender) || input.DailyRecipientLimit is < 1 or > EmailSettings.MaxDailyRecipientLimit)
            throw SubmissionRules.Invalid("invalid_email_application",
                "Sprawdź login, pojedynczy adres nadawcy i dzienny limit odbiorców.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await db.EmailTransports.AnyAsync(row => row.Id == input.TransportId, ct))
            throw Missing("Dostawca SMTP nie istnieje.");
        var existing = input.Id == Guid.Empty ? null : await ApplicationAsync(input.Id, ct);
        if (await db.EmailApplications.AnyAsync(row => row.Id != input.Id && row.Login == login, ct))
            throw SubmissionRules.Invalid("duplicate_email_application", "Aplikacja z takim loginem już istnieje.");
        var app = existing ?? new EmailApplication { Id = Guid.NewGuid() };
        app.Login = login;
        app.Sender = input.Sender;
        app.TransportId = input.TransportId;
        app.DailyRecipientLimit = input.DailyRecipientLimit;
        app.Enabled = input.Enabled;
        if (existing is null)
            db.EmailApplications.Add(app);
        Audit("email_application_saved", actor, "email_application", app.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<(EmailApplication App, string Secret)> ReplaceKeyAsync(Guid id, string actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var app = await ApplicationAsync(id, ct);
        var secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        app.KeyHash = Convert.ToHexStringLower(Hash(secret));
        Audit("email_key_replaced", actor, "email_application", id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (app, secret);
    }

    public async Task SetTransportEnabledAsync(Guid id, bool enabled, string actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var transport = await TransportAsync(id, ct);
        transport.Enabled = enabled;
        Audit(enabled ? "email_transport_enabled" : "email_transport_disabled", actor, "email_transport", id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task SetApplicationEnabledAsync(Guid id, bool enabled, string actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var app = await ApplicationAsync(id, ct);
        app.Enabled = enabled;
        Audit(enabled ? "email_application_enabled" : "email_application_disabled", actor, "email_application", id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteTransportAsync(Guid id, string actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var transport = await TransportAsync(id, ct);
        if (await db.EmailApplications.AnyAsync(row => row.TransportId == id, ct))
            throw SubmissionRules.Invalid("email_transport_assigned",
                "Dostawca SMTP jest przypisany do aplikacji. Zmień dostawcę w tych aplikacjach albo wyłącz tego dostawcę.");
        if (await db.EmailMessages.AnyAsync(row => row.TransportId == id, ct))
            throw SubmissionRules.Invalid("email_transport_has_messages",
                "Dostawca SMTP ma wpisy w kolejce lub historii. Możesz go wyłączyć.");
        db.EmailTransports.Remove(transport);
        Audit("email_transport_deleted", actor, "email_transport", id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteApplicationAsync(Guid id, string actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var app = await ApplicationAsync(id, ct);
        if (await db.EmailMessages.AnyAsync(row => row.ApplicationId == id, ct))
            throw SubmissionRules.Invalid("email_application_has_messages",
                "Aplikacja e-mail ma wpisy w kolejce lub historii. Możesz ją wyłączyć.");
        db.EmailApplications.Remove(app);
        Audit("email_application_deleted", actor, "email_application", id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task RevokeKeyAsync(Guid id, string actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var app = await ApplicationAsync(id, ct);
        app.KeyHash = null;
        Audit("email_key_revoked", actor, "email_application", id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<EmailIdentity?> AuthenticateAsync(string login, string secret, CancellationToken ct)
    {
        if (login.Length is < 2 or > 64 || secret.Length != 64 || !secret.All(char.IsAsciiHexDigit))
            return null;
        login = login.ToLowerInvariant();
        var app = await db.EmailApplications.AsNoTracking().SingleOrDefaultAsync(row => row.Login == login && row.Enabled, ct);
        var expected = app?.KeyHash is { } hash ? Convert.FromHexString(hash) : new byte[32];
        return CryptographicOperations.FixedTimeEquals(Hash(secret), expected) && app?.KeyHash is not null
            ? new EmailIdentity(app.Id, app.Sender, app.KeyHash) : null;
    }

    public async Task<EmailTransport> TransportAsync(Guid id, CancellationToken ct) =>
        await db.EmailTransports.SingleOrDefaultAsync(row => row.Id == id, ct) ?? throw Missing("Dostawca SMTP nie istnieje.");

    private async Task<EmailApplication> ApplicationAsync(Guid id, CancellationToken ct) =>
        await db.EmailApplications.SingleOrDefaultAsync(row => row.Id == id, ct) ?? throw Missing("Aplikacja e-mail nie istnieje.");

    private static byte[] Hash(string secret) => SHA256.HashData(Encoding.ASCII.GetBytes(secret));

    private void Audit(string action, string actor, string resource, Guid id) =>
        QueueTransitions.Audit(db, "admin", actor, action, resource, id.ToString(), clock.GetUtcNow().UtcDateTime);

    private static GatewayException Missing(string message) => new(GatewayError.NotFound, "email_resource_not_found", message);
}
