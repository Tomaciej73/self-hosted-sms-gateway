using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using MimeKit;
using SmsGateway.Application;
using SmsGateway.Domain;

namespace SmsGateway.Infrastructure.Email;

internal sealed record EmailDelivery(EmailState State, string? Code);

public sealed class EmailTransportClient(GatewayOptions options, EmailProtection protection)
{
    public async Task<bool> CheckAsync(EmailTransport route, CancellationToken ct)
    {
        using var timeout = Deadline(ct);
        using var client = new SmtpClient();
        try
        {
            await ConnectAsync(client, route, timeout.Token);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ConnectionFailure(ex))
        {
            return false;
        }
    }

    internal async Task<EmailDelivery> SendAsync(EmailTransport route, EmailPayload payload, CancellationToken ct)
    {
        using var timeout = Deadline(ct);
        using var client = new SmtpClient();
        var submissionStarted = false;
        try
        {
            using var input = new MemoryStream(payload.Mime, writable: false);
            using var message = await MimeMessage.LoadAsync(input, timeout.Token);
            message.Bcc.Clear();
            message.ResentBcc.Clear();
            message.Headers.RemoveAll(HeaderId.ReturnPath);
            var sender = MailboxAddress.Parse(payload.Sender);
            var recipients = payload.Recipients.Select(address => MailboxAddress.Parse(address)).ToArray();
            await ConnectAsync(client, route, timeout.Token);
            submissionStarted = true;
            await client.SendAsync(new SmtpSendRequest(message, sender, recipients), timeout.Token);
            return new(EmailState.Accepted, null);
        }
        catch (SmtpCommandException exception) when ((int)exception.StatusCode is >= 400 and < 600)
        {
            var code = (int)exception.StatusCode;
            return new(code < 500 ? EmailState.Queued : EmailState.Failed, $"smtp_{code}");
        }
        catch (Exception exception) when (exception is MailKit.Security.AuthenticationException or SslHandshakeException or
            CryptographicException or NotSupportedException or FormatException)
        {
            return new(EmailState.Failed, "smtp_configuration");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ConnectionFailure(ex))
        {
            // After a submission begins, losing the connection may hide the final 250 response.
            return submissionStarted ? new(EmailState.Unknown, "smtp_uncertain") : new(EmailState.Queued, "smtp_unavailable");
        }
    }

    private async Task ConnectAsync(SmtpClient client, EmailTransport route, CancellationToken ct)
    {
        if (route.TrustedAuthority is { } authority)
        {
            client.CheckCertificateRevocation = false;
            client.ServerCertificateValidationCallback = (_, peer, chain, errors) =>
                ValidatePrivateAuthority(authority, peer, chain, errors);
        }
        await client.ConnectAsync(route.Host, route.Port,
            route.ImplicitTls ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls, ct);
        if (route.Username is { } username)
        {
            var password = protection.Transport(route.Id).Unprotect(route.ProtectedPassword ??
                throw new CryptographicException("Missing SMTP credentials."));
            await client.AuthenticateAsync(username, password, ct);
        }
    }

    private static bool ValidatePrivateAuthority(string authority, X509Certificate? peer, X509Chain? presentedChain, SslPolicyErrors errors)
    {
        if (peer is not X509Certificate2 leaf || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
            return false;

        using var root = X509Certificate2.CreateFromPem(authority);
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        if (presentedChain is not null)
            foreach (var element in presentedChain.ChainElements.Cast<X509ChainElement>().Skip(1))
                chain.ChainPolicy.ExtraStore.Add(element.Certificate);
        return chain.Build(leaf);
    }

    private CancellationTokenSource Deadline(CancellationToken ct)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.Mail.TransportTimeoutSeconds));
        return timeout;
    }

    private static bool ConnectionFailure(Exception ex) => ex is IOException or SocketException or TimeoutException or
        OperationCanceledException or SmtpCommandException or SmtpProtocolException or MailKit.Security.AuthenticationException or
        SslHandshakeException or CryptographicException or NotSupportedException or InvalidOperationException;
}
