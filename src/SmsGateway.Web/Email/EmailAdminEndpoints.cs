using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Administration;
using SmsGateway.Infrastructure.Email;
using SmsGateway.Web.Admin;
using SmsGateway.Web.Components.Pages;

namespace SmsGateway.Web.Email;

internal static class EmailAdminEndpoints
{
    private const string Page = "/admin/email";
    public const string AuthorityFileName = "smtp-gateway-ca.pem";

    public static void MapEmailAdministration(this RouteGroupBuilder admin)
    {
        admin.MapPost("/email/{action}", HandleAsync);
        admin.MapGet("/email/ca", DownloadAuthorityAsync);
    }

    private static async Task<IResult> DownloadAuthorityAsync(EmailGateway gateway, CancellationToken ct)
    {
        var settings = await gateway.GetAsync(ct);
        return settings.PublicAuthority is { } pem
            ? Results.File(Encoding.ASCII.GetBytes(pem), "application/pem-certificate-chain", AuthorityFileName)
            : Results.NotFound();
    }

    private static async Task<IResult> HandleAsync(string action, HttpContext context, IAntiforgery csrf,
        EmailGateway gateway, EmailAdministration email, EmailQueue queue, EmailTransportClient smtp,
        AdminStore audit, AdminNotices notices, CancellationToken ct)
    {
        await csrf.ValidateRequestAsync(context);
        var form = await context.Request.ReadFormAsync(ct);
        var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        try
        {
            switch (action)
            {
                case "settings":
                    await gateway.SaveAsync(form.Text("hostname"), form.Number("limit"), form.Flag("enabled"),
                        form.Flag("replaceTrust"), actor, ct);
                    return Notice("Zapisano ustawienia poczty SMTP.");
                case "transport":
                    await email.SaveTransportAsync(new EmailTransport
                    {
                        Id = form.OptionalId("id") ?? Guid.Empty, Name = form.Text("name"), Host = form.Text("host"),
                        Port = form.Number("port"), ImplicitTls = form.Flag("implicitTls"), Username = form.Optional("username"),
                        Enabled = form.Flag("enabled"), TrustedAuthority = form.Optional("trustedAuthority")
                    }, form.Text("password"), actor, ct);
                    return Notice("Zapisano dostawcę SMTP.");
                case "check":
                    var configured = await email.TransportAsync(form.Id("id"), ct);
                    var success = await smtp.CheckAsync(configured, ct);
                    await audit.RecordAsync("email_transport_checked", actor, "email_transport", configured.Id.ToString(), ct);
                    return Notice(success ? "Połączenie SMTP i TLS działa." : "Połączenie nie działa. Sprawdź host, port, TLS i dane logowania.");
                case "transport-state":
                    var transportEnabled = form.Flag("enabled");
                    await email.SetTransportEnabledAsync(form.Id("id"), transportEnabled, actor, ct);
                    return Notice(transportEnabled ? "Włączono dostawcę SMTP." : "Wyłączono dostawcę SMTP.");
                case "transport-delete":
                    if (!form.Flag("confirm"))
                        return Notice("Potwierdź usunięcie dostawcy SMTP.");
                    await email.DeleteTransportAsync(form.Id("id"), actor, ct);
                    return Notice("Usunięto dostawcę SMTP.");
                case "application":
                    await email.SaveApplicationAsync(new EmailApplication
                    {
                        Id = form.OptionalId("id") ?? Guid.Empty, Login = form.Text("login"), Sender = form.Text("sender").Trim(),
                        TransportId = form.Id("transportId"), Enabled = form.Flag("enabled"), DailyRecipientLimit = form.Number("limit")
                    }, actor, ct);
                    return Notice("Zapisano aplikację e-mail.");
                case "application-state":
                    var applicationEnabled = form.Flag("enabled");
                    await email.SetApplicationEnabledAsync(form.Id("id"), applicationEnabled, actor, ct);
                    return Notice(applicationEnabled ? "Włączono aplikację e-mail." : "Wyłączono aplikację e-mail.");
                case "application-delete":
                    if (!form.Flag("confirm"))
                        return Notice("Potwierdź usunięcie aplikacji e-mail.");
                    await email.DeleteApplicationAsync(form.Id("id"), actor, ct);
                    return Notice("Usunięto aplikację e-mail.");
                case "key":
                    if (!form.Flag("confirm"))
                        return Notice("Potwierdź wygenerowanie klucza. Poprzedni klucz zostanie unieważniony.");
                    var settings = await gateway.GetAsync(ct);
                    var (app, secret) = await email.ReplaceKeyAsync(form.Id("id"), actor, ct);
                    return new RazorComponentResult<EmailKeyCreated>(new
                    {
                        app.Login, app.Sender, Secret = secret, settings.Hostname,
                        HasCertificate = settings.PublicAuthority is not null
                    });
                case "revoke":
                    await email.RevokeKeyAsync(form.Id("id"), actor, ct);
                    return Notice("Unieważniono klucz SMTP.");
                case "test":
                    if (!form.Flag("confirm"))
                        return Notice("Potwierdź wysłanie wiadomości testowej.");
                    await queue.EnqueueTestAsync(form.Id("id"), form.Text("recipient").Trim(), actor, ct);
                    return Notice("Zapisano test w kolejce. Sprawdź jego status w historii.");
                default:
                    return Results.NotFound();
            }
        }
        catch (GatewayException ex)
        {
            return Notice(ex.Message);
        }

        IResult Notice(string message) => notices.Redirect(context, Page, message);
    }
}
