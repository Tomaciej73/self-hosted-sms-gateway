using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Web.Admin;

namespace SmsGateway.IntegrationTests;

public sealed partial class AdminTests
{
    [Fact]
    public async Task AdminKeyQueuesMailOnlyAfterTlsAuthenticationAndEnforcesSenderAndLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = new GatewayFactory();
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        var certFile = Path.Combine(gateway.DirectoryPath, "smtp-fixture.pfx");
        await File.WriteAllBytesAsync(certFile, certificate.Export(X509ContentType.Pfx), ct);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var password = $"Aa1!{Convert.ToHexString(RandomNumberGenerator.GetBytes(18))}";
        gateway.Overrides["Gateway:Bootstrap:UserName"] = "fixture-admin";
        gateway.Overrides["Gateway:Bootstrap:Password"] = password;
        gateway.Overrides["Gateway:Mail:Enabled"] = "true";
        gateway.Overrides["Gateway:Mail:BindAddress"] = IPAddress.Loopback.ToString();
        gateway.Overrides["Gateway:Mail:Hostname"] = "localhost";
        gateway.Overrides["Gateway:Mail:Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        gateway.Overrides["Gateway:Mail:CertificatePath"] = certFile;
        using var http = gateway.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
        using var unauthenticated = await http.GetAsync("/admin/email", ct);
        Assert.EndsWith("/admin/login", unauthenticated.Headers.Location?.OriginalString);
        await using var scope = gateway.Services.CreateAsyncScope();
        await AdminAuthentication.BootstrapAsync(scope.ServiceProvider, ct);
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var login = await http.GetStringAsync("/admin/login", ct);
        using var signedIn = await SubmitAsync(http, "/admin/sign-in", login, new() { ["username"] = "fixture-admin", ["password"] = password });
        Assert.Equal("/admin", signedIn.Headers.Location?.OriginalString);

        var routeSecret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var page = await http.GetStringAsync("/admin/email", ct);
        using var route = await SubmitAsync(http, "/admin/email/transport", page, new()
        {
            ["name"] = "Fixture SMTP", ["host"] = "localhost", ["port"] = "587", ["enabled"] = "on",
            ["username"] = "upstream", ["password"] = routeSecret
        });
        Assert.Equal("/admin/email", route.Headers.Location?.OriginalString);
        var storedTransport = await db.EmailTransports.AsNoTracking().SingleAsync(ct);
        Assert.NotEqual(routeSecret, storedTransport.ProtectedPassword);

        const string sender = "alerts@example.test";
        const string recipient = "inbox@example.test";
        const string secretBody = "Fixture message private content";
        page = await http.GetStringAsync("/admin/email", ct);
        using var application = await SubmitAsync(http, "/admin/email/application", page, new()
        {
            ["login"] = "koleowatch", ["sender"] = sender, ["transportId"] = storedTransport.Id.ToString(),
            ["limit"] = "1", ["enabled"] = "on"
        });
        Assert.Equal("/admin/email", application.Headers.Location?.OriginalString);
        var appId = (await db.EmailApplications.AsNoTracking().SingleAsync(ct)).Id;
        page = await http.GetStringAsync("/admin/email", ct);
        using var keyPage = await SubmitAsync(http, "/admin/email/key", page, new() { ["id"] = appId.ToString(), ["confirm"] = "on" });
        Assert.True(keyPage.Headers.CacheControl?.NoStore);
        var secret = Regex.Match(await keyPage.Content.ReadAsStringAsync(ct), @">([a-f0-9]{64})</textarea>").Groups[1].Value;
        Assert.Equal(64, secret.Length);
        Assert.NotEqual(secret, (await db.EmailApplications.AsNoTracking().SingleAsync(ct)).KeyHash);

        using var mail = new MimeMessage();
        mail.From.Add(MailboxAddress.Parse(sender));
        mail.To.Add(MailboxAddress.Parse(recipient));
        mail.Subject = "Fixture alert";
        mail.Body = new TextPart("plain") { Text = secretBody };
        using (var plain = new SmtpClient())
        {
            await plain.ConnectAsync("localhost", port, SecureSocketOptions.None, ct);
            Assert.Empty(plain.AuthenticationMechanisms);
            await Assert.ThrowsAsync<SmtpServiceNotAuthenticatedException>(() => plain.SendAsync(new SmtpSendRequest(mail), ct));
        }

        using var client = new SmtpClient { ServerCertificateValidationCallback = (_, peer, _, _) =>
            peer?.GetCertHashString() == certificate.GetCertHashString() };
        await client.ConnectAsync("localhost", port, SecureSocketOptions.StartTls, ct);
        await client.AuthenticateAsync(new SaslMechanismLogin("koleowatch", secret), ct);
        mail.From.Clear();
        mail.From.Add(MailboxAddress.Parse("other@example.test"));
        await Assert.ThrowsAsync<SmtpCommandException>(() =>
            client.SendAsync(new SmtpSendRequest(mail, MailboxAddress.Parse(sender), mail.To.Mailboxes), ct));
        Assert.False(await db.EmailMessages.AnyAsync(ct));
        mail.From.Clear();
        mail.From.Add(MailboxAddress.Parse(sender));
        await client.SendAsync(new SmtpSendRequest(mail), ct);
        var queued = await db.EmailMessages.AsNoTracking().SingleAsync(ct);
        Assert.Equal(EmailState.Queued, queued.State);
        Assert.Equal(1, queued.RecipientCount);
        Assert.DoesNotContain(secretBody, Encoding.UTF8.GetString(queued.ProtectedPayload!));
        var overLimit = await Assert.ThrowsAsync<SmtpCommandException>(() => client.SendAsync(new SmtpSendRequest(mail), ct));
        Assert.Equal(452, (int)overLimit.StatusCode);

        page = await http.GetStringAsync("/admin/email", ct);
        Assert.DoesNotContain(recipient, page);
        Assert.DoesNotContain(secretBody, page);
        Assert.DoesNotContain(secret, page);
        Assert.DoesNotContain(routeSecret, page);
        using var revoked = await SubmitAsync(http, "/admin/email/revoke", page, new() { ["id"] = appId.ToString() });
        var afterRevocation = await Assert.ThrowsAsync<SmtpCommandException>(() => client.SendAsync(new SmtpSendRequest(mail), ct));
        Assert.Equal(554, (int)afterRevocation.StatusCode);
        Assert.Equal(1, await db.EmailMessages.CountAsync(ct));
    }
}
