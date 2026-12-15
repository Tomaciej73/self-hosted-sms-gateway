using System.Buffers;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using SmsGateway.Application;
using SmsGateway.Application.Queue;
using SmsGateway.Infrastructure.Email;
using SmtpServer;
using SmtpServer.Authentication;
using SmtpServer.Mail;
using SmtpServer.Protocol;
using SmtpServer.Storage;

namespace SmsGateway.Web.Email;

internal sealed class EmailSubmission(GatewayOptions options, IHostEnvironment environment, IServiceScopeFactory scopes,
    ILogger<EmailSubmission> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var mail = options.Mail;
        if (!mail.Enabled)
            return;

        var file = Path.GetFullPath(mail.CertificatePath, environment.ContentRootPath);
        var certificates = X509CertificateLoader.LoadPkcs12CollectionFromFile(file, mail.CertificatePassword,
            X509KeyStorageFlags.EphemeralKeySet);
        try
        {
            var certificate = certificates.OfType<X509Certificate2>().FirstOrDefault(item => item.HasPrivateKey);
            if (certificate is null || certificate.NotBefore.ToUniversalTime() > DateTime.UtcNow ||
                certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
                throw new InvalidOperationException("Certyfikat SMTP musi być ważny i zawierać klucz prywatny.");
            await ListenAsync(mail, certificate, certificates, stoppingToken);
        }
        finally
        {
            foreach (var item in certificates)
                item.Dispose();
        }
    }

    private async Task ListenAsync(MailOptions mail, X509Certificate2 certificate, X509Certificate2Collection certificates, CancellationToken ct)
    {
        var chain = new X509Certificate2Collection(certificates);
        chain.Remove(certificate);
        var tls = SslStreamCertificateContext.Create(certificate, chain, offline: true);
        var serverOptions = new SmtpServerOptionsBuilder().ServerName(mail.Hostname)
            .MaxAuthenticationAttempts(3).MaxMessageSize(mail.MaxMessageBytes, MaxMessageSizeHandling.Strict)
            .CommandWaitTimeout(TimeSpan.FromSeconds(mail.SessionTimeoutSeconds))
            .Endpoint(endpoint => endpoint.Endpoint(new IPEndPoint(IPAddress.Parse(mail.BindAddress), mail.Port))
                .IsSecure(false).Certificate(certificate).SupportedSslProtocols(SslProtocols.Tls12 | SslProtocols.Tls13)
                .AuthenticationRequired().AllowUnsecureAuthentication(false)
                .SessionTimeout(TimeSpan.FromSeconds(mail.SessionTimeoutSeconds))).Build();
        var services = new SmtpServer.ComponentModel.ServiceProvider();
        services.Add(new EmailSubmissionListener(tls, mail.MaxConnections));
        services.Add(new AppAuthenticator(scopes));
        services.Add(new AddressFilter(mail));
        services.Add(new SubmissionStore(scopes, mail, logger));
        var server = new SmtpServer.SmtpServer(serverOptions, services);

        await server.StartAsync(ct);
    }

    private const string Identity = "Mail.Application";
    private const string AcceptedRecipients = "Mail.RecipientCount";

    private sealed class AppAuthenticator(IServiceScopeFactory scopes) : UserAuthenticator
    {
        public override async Task<bool> AuthenticateAsync(ISessionContext context, string user, string password, CancellationToken ct)
        {
            context.Properties.Remove(Identity);
            if (!context.Pipe.IsSecure)
                return false;
            await using var scope = scopes.CreateAsyncScope();
            var app = await scope.ServiceProvider.GetRequiredService<EmailAdministration>().AuthenticateAsync(user, password, ct);
            if (app is null)
                return false;
            context.Properties[Identity] = app;
            return true;
        }
    }

    private sealed class AddressFilter(MailOptions options) : MailboxFilter
    {
        public override Task<bool> CanAcceptFromAsync(ISessionContext context, IMailbox from, int size, CancellationToken ct)
        {
            context.Properties[AcceptedRecipients] = 0;
            return Task.FromResult(GetIdentity(context) is { } app &&
                app.Sender.Equals(Address(from), StringComparison.OrdinalIgnoreCase));
        }

        public override Task<bool> CanDeliverToAsync(ISessionContext context, IMailbox to, IMailbox from, CancellationToken ct)
        {
            if (GetIdentity(context) is null || !EmailAdministration.IsAddress(Address(to)) ||
                !context.Properties.TryGetValue(AcceptedRecipients, out var value) ||
                value is not int count || count >= options.MaxRecipients)
                return Task.FromResult(false);
            context.Properties[AcceptedRecipients] = count + 1;
            return Task.FromResult(true);
        }
    }

    private sealed class SubmissionStore(IServiceScopeFactory scopes, MailOptions options, ILogger<EmailSubmission> logger) : MessageStore
    {
        public override async Task<SmtpResponse> SaveAsync(ISessionContext context, IMessageTransaction transaction,
            ReadOnlySequence<byte> buffer, CancellationToken ct)
        {
            if (GetIdentity(context) is not { } identity)
                return SmtpResponse.AuthenticationRequired;
            if (buffer.Length > options.MaxMessageBytes)
                return SmtpResponse.MaxMessageSizeExceeded;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var id = await scope.ServiceProvider.GetRequiredService<EmailQueue>()
                    .EnqueueAsync(identity, Address(transaction.From), transaction.To.Select(Address).ToArray(), buffer.ToArray(), ct);
                return new(SmtpReplyCode.Ok, $"Queued as {id:N}");
            }
            catch (GatewayException ex)
            {
                return ex.Kind is GatewayError.Limit or GatewayError.Unavailable
                    ? new(SmtpReplyCode.InsufficientStorage, ex.Code)
                    : new(SmtpReplyCode.TransactionFailed, ex.Code);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Nie zapisano wiadomości e-mail ({ErrorType}).", ex.GetType().Name);
                return new(SmtpReplyCode.InsufficientStorage, "queue_unavailable");
            }
        }
    }

    private static EmailIdentity? GetIdentity(ISessionContext context) =>
        context.Pipe.IsSecure && context.Authentication.IsAuthenticated && context.Properties.TryGetValue(Identity, out var app)
            ? app as EmailIdentity : null;

    private static string Address(IMailbox mailbox) => $"{mailbox.User}@{mailbox.Host}";
}
