using System.Globalization;
using System.Net;
using System.Net.Security;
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
using SmsGateway.Infrastructure.Email;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Web.Admin;

namespace SmsGateway.IntegrationTests;

public sealed partial class AdminTests
{
    [Fact]
    public async Task AdminCanChangeSmtpStatesAndRemoveUnusedEntries()
    {
        var ct = TestContext.Current.CancellationToken;
        const string pagePath = "/admin/email";
        const string storedSecret = "fixture-protected-secret";
        await using var gateway = new GatewayFactory();
        var password = $"Aa1!{Convert.ToHexString(RandomNumberGenerator.GetBytes(18))}";
        gateway.Overrides["Gateway:Bootstrap:UserName"] = "fixture-admin";
        gateway.Overrides["Gateway:Bootstrap:Password"] = password;
        using var http = gateway.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
        await using var scope = gateway.Services.CreateAsyncScope();
        await AdminAuthentication.BootstrapAsync(scope.ServiceProvider, ct);
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var transport = new EmailTransport
        {
            Id = Guid.NewGuid(), Name = "Fixture SMTP", Host = "localhost", Port = 587,
            Enabled = true, ProtectedPassword = storedSecret
        };
        var app = new EmailApplication
        {
            Id = Guid.NewGuid(), Login = "koleowatch", Sender = "alerts@example.test",
            TransportId = transport.Id, DailyRecipientLimit = 10, Enabled = true, KeyHash = "fixture-hash"
        };
        db.AddRange(transport, app);
        await db.SaveChangesAsync(ct);
        var login = await http.GetStringAsync("/admin/login", ct);
        using var signedIn = await SubmitAsync(http, "/admin/sign-in", login,
            new() { ["username"] = "fixture-admin", ["password"] = password });
        Assert.Equal("/admin", signedIn.Headers.Location?.OriginalString);

        var page = await http.GetStringAsync(pagePath, ct);
        Assert.Contains("Dostawcy SMS", WebUtility.HtmlDecode(page));

        await SubmitAction("transport-state", transport.Id, "enabled", "false");
        var savedTransport = await db.EmailTransports.AsNoTracking().SingleAsync(ct);
        Assert.False(savedTransport.Enabled);
        Assert.Equal(storedSecret, savedTransport.ProtectedPassword);
        await SubmitAction("transport-state", transport.Id, "enabled", "true");
        Assert.True((await db.EmailTransports.AsNoTracking().SingleAsync(ct)).Enabled);

        await SubmitAction("application-state", app.Id, "enabled", "false");
        var savedApp = await db.EmailApplications.AsNoTracking().SingleAsync(ct);
        Assert.False(savedApp.Enabled);
        Assert.Equal(app.KeyHash, savedApp.KeyHash);
        await SubmitAction("application-state", app.Id, "enabled", "true");
        Assert.True((await db.EmailApplications.AsNoTracking().SingleAsync(ct)).Enabled);

        await SubmitAction("application-delete", app.Id, "confirm", "false");
        Assert.Contains("Potwierdź usunięcie aplikacji e-mail", WebUtility.HtmlDecode(page));
        await SubmitAction("transport-delete", transport.Id, "confirm", "true");
        Assert.Contains("przypisany do aplikacji", WebUtility.HtmlDecode(page));

        var message = new EmailMessage
        {
            Id = Guid.NewGuid(), ApplicationId = app.Id, TransportId = transport.Id, State = EmailState.Accepted,
            EnqueuedAt = DateTime.UtcNow, RecipientCount = 1
        };
        db.EmailMessages.Add(message);
        await db.SaveChangesAsync(ct);
        await SubmitAction("application-delete", app.Id, "confirm", "true");
        Assert.Contains("w kolejce lub historii", WebUtility.HtmlDecode(page));
        Assert.True(await db.EmailMessages.AnyAsync(ct));

        db.EmailMessages.Remove(message);
        await db.SaveChangesAsync(ct);
        await SubmitAction("application-delete", app.Id, "confirm", "true");
        await SubmitAction("transport-delete", transport.Id, "confirm", "true");
        Assert.False(await db.EmailApplications.AnyAsync(ct));
        Assert.False(await db.EmailTransports.AnyAsync(ct));

        async Task SubmitAction(string action, Guid id, string field, string value)
        {
            using var response = await SubmitAsync(http, $"{pagePath}/{action}", page,
                new() { ["id"] = id.ToString(), [field] = value });
            Assert.Equal(pagePath, response.Headers.Location?.OriginalString);
            page = await http.GetStringAsync(pagePath, ct);
        }
    }

    [Fact]
    public async Task AdminKeyQueuesMailOnlyAfterTlsAuthenticationAndEnforcesSenderAndLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = new GatewayFactory();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var password = $"Aa1!{Convert.ToHexString(RandomNumberGenerator.GetBytes(18))}";
        gateway.Overrides["Gateway:Bootstrap:UserName"] = "fixture-admin";
        gateway.Overrides["Gateway:Bootstrap:Password"] = password;
        gateway.Overrides["Gateway:Mail:BindAddress"] = IPAddress.Loopback.ToString();
        gateway.Overrides["Gateway:Mail:Port"] = port.ToString(CultureInfo.InvariantCulture);
        using var http = gateway.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });
        using var unauthenticated = await http.GetAsync("/admin/email", ct);
        Assert.EndsWith("/admin/login", unauthenticated.Headers.Location?.OriginalString);
        using var unauthenticatedDownload = await http.GetAsync("/admin/email/ca", ct);
        Assert.EndsWith("/admin/login", unauthenticatedDownload.Headers.Location?.OriginalString);
        await using var scope = gateway.Services.CreateAsyncScope();
        await AdminAuthentication.BootstrapAsync(scope.ServiceProvider, ct);
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var login = await http.GetStringAsync("/admin/login", ct);
        using var signedIn = await SubmitAsync(http, "/admin/sign-in", login, new() { ["username"] = "fixture-admin", ["password"] = password });
        Assert.Equal("/admin", signedIn.Headers.Location?.OriginalString);

        var page = await http.GetStringAsync("/admin/email", ct);
        Assert.Contains("Wyłączony", WebUtility.HtmlDecode(page));
        using (var closed = new TcpClient())
            await Assert.ThrowsAsync<SocketException>(() => closed.ConnectAsync(IPAddress.Loopback, port, ct).AsTask());
        using var saved = await SubmitAsync(http, "/admin/email/settings", page, new()
        {
            ["hostname"] = "localhost", ["limit"] = "1", ["enabled"] = "on"
        });
        Assert.Equal("/admin/email", saved.Headers.Location?.OriginalString);
        var settings = await db.EmailSettings.AsNoTracking().SingleAsync(ct);
        Assert.True(settings.Enabled);
        Assert.NotEmpty(settings.ProtectedAuthority!);
        using var download = await http.GetAsync("/admin/email/ca", ct);
        download.EnsureSuccessStatusCode();
        Assert.Equal("smtp-gateway-ca.pem", download.Content.Headers.ContentDisposition?.FileName);
        var ca = await download.Content.ReadAsStringAsync(ct);
        Assert.Equal(settings.PublicAuthority, ca);
        Assert.DoesNotContain("PRIVATE KEY", ca);
        using var authority = X509Certificate2.CreateFromPem(ca);

        var routeSecret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        page = await http.GetStringAsync("/admin/email", ct);
        using var route = await SubmitAsync(http, "/admin/email/transport", page, new()
        {
            ["name"] = "Fixture SMTP", ["host"] = "localhost", ["port"] = "587", ["enabled"] = "on",
            ["username"] = "upstream", ["password"] = routeSecret, ["trustedAuthority"] = ca
        });
        Assert.Equal("/admin/email", route.Headers.Location?.OriginalString);
        var storedTransport = await db.EmailTransports.AsNoTracking().SingleAsync(ct);
        Assert.NotEqual(routeSecret, storedTransport.ProtectedPassword);
        Assert.Equal(ca, storedTransport.TrustedAuthority);

        const string sender = "alerts@example.test";
        const string recipient = "inbox@example.test";
        const string secretBody = "Fixture message private content";
        page = await http.GetStringAsync("/admin/email", ct);
        using var application = await SubmitAsync(http, "/admin/email/application", page, new()
        {
            ["login"] = "koleowatch", ["sender"] = sender, ["transportId"] = storedTransport.Id.ToString(),
            ["limit"] = "2", ["enabled"] = "on"
        });
        Assert.Equal("/admin/email", application.Headers.Location?.OriginalString);
        var appId = (await db.EmailApplications.AsNoTracking().SingleAsync(ct)).Id;
        page = await http.GetStringAsync("/admin/email", ct);
        using var keyPage = await SubmitAsync(http, "/admin/email/key", page, new() { ["id"] = appId.ToString(), ["confirm"] = "on" });
        Assert.True(keyPage.Headers.CacheControl?.NoStore);
        var clientConfiguration = WebUtility.HtmlDecode(await keyPage.Content.ReadAsStringAsync(ct));
        var secret = Regex.Match(clientConfiguration, @"(?m)^SMTP_PASSWORD=([a-f0-9]{64})\r?$").Groups[1].Value;
        Assert.Equal(64, secret.Length);
        Assert.Contains("SMTP_HOST=localhost", clientConfiguration);
        Assert.Contains($"SMTP_PORT={port}", clientConfiguration);
        Assert.Contains("SMTP_REQUIRE_TLS=true", clientConfiguration);
        Assert.Contains("SMTP_REJECT_UNAUTHORIZED=true", clientConfiguration);
        Assert.Contains("SMTP_CA_FILE=smtp-gateway-ca.pem", clientConfiguration);
        Assert.NotEqual(secret, (await db.EmailApplications.AsNoTracking().SingleAsync(ct)).KeyHash);

        for (var attempt = 0; attempt < 30 && !WebUtility.HtmlDecode(page).Contains("Nasłuchuje", StringComparison.Ordinal); attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
            page = await http.GetStringAsync("/admin/email", ct);
        }
        Assert.Contains("Nasłuchuje", WebUtility.HtmlDecode(page));

        var outgoing = gateway.Services.GetRequiredService<EmailTransportClient>();
        var upstream = new EmailTransport { Host = "localhost", Port = port, TrustedAuthority = storedTransport.TrustedAuthority };
        Assert.True(await outgoing.CheckAsync(upstream, ct));
        upstream.Host = IPAddress.Loopback.ToString();
        Assert.False(await outgoing.CheckAsync(upstream, ct));
        upstream.Host = "localhost";
        upstream.TrustedAuthority = null;
        Assert.False(await outgoing.CheckAsync(upstream, ct));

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

        using var client = new SmtpClient
        {
            ServerCertificateValidationCallback = (_, peer, _, errors) =>
            {
                if (peer is not X509Certificate2 leaf || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != SslPolicyErrors.None)
                    return false;
                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(authority);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                return chain.Build(leaf);
            }
        };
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

        await client.DisconnectAsync(true, ct);
        using var disabled = await SubmitAsync(http, "/admin/email/settings", page, new()
        {
            ["hostname"] = "localhost", ["limit"] = "1"
        });
        Assert.False((await db.EmailSettings.AsNoTracking().SingleAsync(ct)).Enabled);
        Assert.Equal(ca, await http.GetStringAsync("/admin/email/ca", ct));
        var stopped = false;
        for (var attempt = 0; attempt < 30 && !stopped; attempt++)
        {
            using var connection = new TcpClient();
            try
            {
                await connection.ConnectAsync(IPAddress.Loopback, port, ct);
                await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                stopped = true;
            }
        }
        Assert.True(stopped);
    }
}
