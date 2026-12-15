using System.Security.Claims;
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

    public static void MapEmailAdministration(this RouteGroupBuilder admin) =>
        admin.MapPost("/email/{action}", HandleAsync);

    private static async Task<IResult> HandleAsync(string action, HttpContext context, IAntiforgery csrf,
        EmailAdministration email, EmailQueue queue, EmailTransportClient smtp, AdminStore audit, AdminNotices notices, CancellationToken ct)
    {
        await csrf.ValidateRequestAsync(context);
        var form = await context.Request.ReadFormAsync(ct);
        var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        try
        {
            switch (action)
            {
                case "transport":
                    await email.SaveTransportAsync(new EmailTransport
                    {
                        Id = form.OptionalId("id") ?? Guid.Empty, Name = form.Text("name"), Host = form.Text("host"),
                        Port = form.Number("port"), ImplicitTls = form.Flag("implicitTls"), Username = form.Optional("username"),
                        Enabled = form.Flag("enabled")
                    }, form.Text("password"), actor, ct);
                    return Notice("Zapisano dostawcę SMTP.");
                case "check":
                    var configured = await email.TransportAsync(form.Id("id"), ct);
                    var success = await smtp.CheckAsync(configured, ct);
                    await audit.RecordAsync("email_transport_checked", actor, "email_transport", configured.Id.ToString(), ct);
                    return Notice(success ? "Połączenie SMTP i TLS działa." : "Połączenie nie działa. Sprawdź host, port, TLS i dane logowania.");
                case "application":
                    await email.SaveApplicationAsync(new EmailApplication
                    {
                        Id = form.OptionalId("id") ?? Guid.Empty, Login = form.Text("login"), Sender = form.Text("sender").Trim(),
                        TransportId = form.Id("transportId"), Enabled = form.Flag("enabled"), DailyRecipientLimit = form.Number("limit")
                    }, actor, ct);
                    return Notice("Zapisano aplikację e-mail.");
                case "key":
                    if (!form.Flag("confirm"))
                        return Notice("Potwierdź wygenerowanie klucza. Poprzedni klucz zostanie unieważniony.");
                    var (app, secret) = await email.ReplaceKeyAsync(form.Id("id"), actor, ct);
                    return new RazorComponentResult<EmailKeyCreated>(new { app.Login, app.Sender, Secret = secret });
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
