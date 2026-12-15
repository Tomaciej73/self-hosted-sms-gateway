using System.Buffers;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Email;
using SmsGateway.Infrastructure.Persistence;
using SmtpServer;
using SmtpServer.Authentication;
using SmtpServer.Mail;
using SmtpServer.Protocol;
using SmtpServer.Storage;

namespace SmsGateway.Web.Email;

internal sealed class EmailSubmission(GatewayOptions options, EmailCertificates certificates, TimeProvider clock,
    IServiceScopeFactory scopes, ILogger<EmailSubmission> logger) : BackgroundService
{
    private sealed record ListenerStatus(Guid Revision, string? Error);
    private volatile ListenerStatus? status;

    public string StatusFor(EmailSettings settings)
    {
        var current = status;
        if (!settings.Enabled)
            return "Wyłączony";
        return current?.Revision == settings.ListenerRevision ? current.Error ?? "Nasłuchuje" : "Uruchamianie";
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(options.WorkerPollSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            EmailSettings? settings = null;
            try
            {
                await using (var scope = scopes.CreateAsyncScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                    settings = await db.EmailSettings.AsNoTracking().SingleOrDefaultAsync(row => row.Enabled, stoppingToken);
                }
                if (settings is not null)
                {
                    await ListenUntilChangedAsync(settings, interval, stoppingToken);
                    continue;
                }
                status = null;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                var error = ex switch
                {
                    CryptographicException => "Certyfikat zaufania jest niedostępny lub wygasł.",
                    SocketException => "Nie można otworzyć portu SMTP.",
                    _ => "Nie udało się uruchomić nasłuchu SMTP."
                };
                var failed = new ListenerStatus(settings?.ListenerRevision ?? Guid.Empty, error);
                if (failed != status)
                    logger.LogError("Błąd nasłuchu SMTP ({ErrorType}).", ex.GetType().Name);
                status = failed;
            }
            await Task.Delay(interval, stoppingToken);
        }
    }

    private async Task ListenUntilChangedAsync(EmailSettings settings, TimeSpan interval, CancellationToken stoppingToken)
    {
        using var certificate = certificates.IssueServerCertificate(settings);
        var expiresAt = certificate.NotAfter.ToUniversalTime();
        var renewAt = expiresAt == settings.AuthorityExpiresAt ? expiresAt : expiresAt.AddDays(-7);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var running = ListenAsync(settings.Hostname, certificate, cancellation.Token);
        try
        {
            if (!running.IsCompleted)
                status = new ListenerStatus(settings.ListenerRevision, null);
            while (await Task.WhenAny(running, Task.Delay(interval, stoppingToken)) != running)
            {
                stoppingToken.ThrowIfCancellationRequested();
                if (clock.GetUtcNow().UtcDateTime >= renewAt)
                    return;
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                if (!await db.EmailSettings.AnyAsync(row => row.Enabled && row.ListenerRevision == settings.ListenerRevision,
                    stoppingToken))
                    return;
            }
            await running;
            if (!stoppingToken.IsCancellationRequested)
                throw new InvalidOperationException("Nasłuch SMTP zakończył się niespodziewanie.");
        }
        finally
        {
            await cancellation.CancelAsync();
            await running;
        }
    }

    private async Task ListenAsync(string hostname, X509Certificate2 certificate, CancellationToken ct)
    {
        var mail = options.Mail;
        var tls = SslStreamCertificateContext.Create(certificate, additionalCertificates: null, offline: true);
        var serverOptions = new SmtpServerOptionsBuilder().ServerName(hostname)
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
