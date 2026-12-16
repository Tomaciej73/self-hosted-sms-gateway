using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;
using SmsGateway.Application.Providers;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Administration;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Queue;
using SmsGateway.Infrastructure.Security;
using SmsGateway.Web.Components.Layout;
using SmsGateway.Web.Components.Pages;
using SmsGateway.Web.Email;

namespace SmsGateway.Web.Admin;

public static class AdminEndpoints
{
    public static void MapGatewayAdmin(this WebApplication app)
    {
        app.MapPost("/admin/sign-in", SignInAsync).RequireRateLimiting("admin-login").ExcludeFromDescription();
        app.MapPost("/admin/logout", async (HttpContext context, IAntiforgery csrf, SignInManager<IdentityUser> signIn) =>
        {
            await csrf.ValidateRequestAsync(context);
            AdminSecondFactor.EndSetup(context);
            await signIn.SignOutAsync();
            return Results.Redirect("/admin/login");
        }).RequireAuthorization(AdminAuthentication.Policy).ExcludeFromDescription();
        var group = app.MapGroup("/admin").RequireAuthorization(AdminAuthentication.Policy).ExcludeFromDescription();
        group.MapGet("/dashboard-fragment", async (AdminQueries queries, CancellationToken ct) =>
            new RazorComponentResult<DashboardContent>(new { View = await queries.DashboardAsync(ct) }));
        AdminTwoFactorEndpoints.Map(app, group);
        group.MapEmailAdministration();
        group.MapPost("/action/{action}", HandleActionAsync);
        group.MapPost("/messages/export", ExportAsync);
    }

    private static async Task<IResult> SignInAsync(HttpContext context, IAntiforgery csrf,
        UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, AdminStore audit, AdminNotices notices,
        CancellationToken ct)
    {
        await csrf.ValidateRequestAsync(context);
        if (signIn.IsSignedIn(context.User))
            return Results.Redirect("/admin");
        var form = await context.Request.ReadFormAsync(ct);
        var name = form.Text("username");
        var password = form.Text("password");
        var user = name.Length is > 0 and <= 256 ? await users.FindByNameAsync(name) : null;
        if (user is not null && await users.IsInRoleAsync(user, AdminAuthentication.Role))
        {
            var result = await signIn.PasswordSignInAsync(user, password, isPersistent: false, lockoutOnFailure: true);
            if (result.RequiresTwoFactor)
                return Results.Redirect("/admin/verify");
            if (result.Succeeded)
            {
                await audit.RecordAsync("administrator_signed_in", user.Id, "session", "", ct);
                return Results.Redirect("/admin");
            }
        }
        await audit.RecordAsync("administrator_sign_in_failed", user?.Id, "session", "", ct);
        return notices.Redirect(context, "/admin/login", "Nie udało się zalogować. Sprawdź dane lub spróbuj później.");
    }

    private static async Task<IResult> HandleActionAsync(string action, HttpContext context, IAntiforgery csrf,
        AdminStore admin, ApiCredentials credentials, SmsQueue queue, GatewayDbContext db, GatewayOptions options,
        SmsProviderRegistry registry, RetentionService retention, AdminNotices notices, CancellationToken ct)
    {
        await csrf.ValidateRequestAsync(context);
        var form = await context.Request.ReadFormAsync(ct);
        var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        try
        {
            switch (action)
            {
                case "application":
                    await admin.SaveApplicationAsync(form.OptionalId("id"), form.Text("name"), form.Text("description"),
                        form.Flag("enabled"), actor, ct);
                    break;
                case "api-key":
                    var key = await credentials.CreateAsync(form.Id("applicationId"), form.Text("name"),
                        form.OptionalUtcDate("expires"), actor, ct);
                    return new RazorComponentResult<KeyCreated>(new { key.Prefix, key.Secret });
                case "revoke-key":
                    await credentials.RevokeAsync(form.Id("credentialId"), actor, ct);
                    break;
                case "policy":
                    var applicationId = form.OptionalId("applicationId");
                    await admin.SavePolicyAsync(applicationId, ReadPolicy(form), actor, ct);
                    return Notice(applicationId is null ? "policy" : "application", "Zapisano limity.");
                case "provider":
                    await admin.SaveProviderAsync(new SmsProvider
                    {
                        Id = form.OptionalId("id") ?? Guid.Empty, Name = form.Text("name"), Type = form.Text("type"),
                        Enabled = form.Flag("enabled"), Priority = form.Number("priority"), BaseUrl = form.Optional("baseUrl"),
                        CredentialReference = form.Optional("credentialReference"), SegmentPriceMinorUnits = form.OptionalAmount("segmentPrice")
                    }, actor, ct, form.Optional("apiKey"), form.Optional("webhookSecret"));
                    break;
                case "provider-health":
                    var provider = await db.SmsProviders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == form.Id("providerId"), ct) ??
                        throw new GatewayException(GatewayError.NotFound, "provider_not_found", "Dostawca nie istnieje.");
                    var adapter = registry.Find(provider.Type);
                    if (adapter is null || !adapter.Capabilities.HasFlag(SmsProviderCapabilities.Health))
                        return Notice(action, "Dostawca nie udostępnia sprawdzenia połączenia.");
                    var health = await adapter.CheckHealthAsync(provider, ct);
                    await admin.RecordAsync("provider_health_checked", actor, "provider", provider.Id.ToString(), ct);
                    return Notice(action, health.Ready is true ? (adapter.IsSimulation ? "Mock jest gotowy do symulacji." : "Połączenie z SMSIK działa.") :
                        health.Ready is false ? "Sprawdzenie połączenia nie powiodło się." : "Dostawca wymaga konfiguracji.");
                case "test-sms":
                    var testProvider = await db.SmsProviders.AsNoTracking()
                        .SingleOrDefaultAsync(x => x.Id == form.Id("providerId"), ct) ??
                        throw new GatewayException(GatewayError.NotFound, "provider_not_found", "Dostawca nie istnieje.");
                    var testAdapter = registry.Find(testProvider.Type) ??
                        throw SubmissionRules.Invalid("invalid_provider", "Typ dostawcy nie jest obsługiwany.");
                    var standalone = testAdapter.IsSimulation || testProvider.ProtectedApiKey is not null;
                    var recipient = form.TestPhoneNumber(options);
                    if (!testAdapter.IsSimulation && !form.Flag("confirm"))
                        throw SubmissionRules.Invalid("live_test_confirmation_required", "Potwierdź płatną wysyłkę testową.");
                    if (!standalone && (!options.AllowLiveTest ||
                        !string.Equals(recipient, options.AdminTestRecipient, StringComparison.Ordinal)))
                        throw SubmissionRules.Invalid("live_test_forbidden", "Wklej klucz SMSIK w panelu lub użyj numeru zatwierdzonego w konfiguracji serwera.");
                    await queue.EnqueueAsync(new SubmitSms(form.Id("applicationId"), Guid.NewGuid().ToString(),
                        recipient, form.Text("message")), ct, new AdminSubmission(testProvider.Id, actor, testAdapter.IsSimulation, standalone));
                    return Notice(action, "Wiadomość testowa została przyjęta do kolejki.");
                case "settings":
                    await admin.SaveSettingsAsync(ReadSettings(form), actor, ct);
                    break;
                case "retention":
                    var result = await retention.ApplyAsync(actor, ct);
                    return Notice(action, $"Usunięto treść i numer z {result.Redacted} wiadomości. Wyczyszczono {result.Removed} wpisów historii.");
                default:
                    return Results.NotFound();
            }
            return Notice(action, "Zapisano zmiany.");
        }
        catch (GatewayException error)
        {
            return Notice(action, error.Message);
        }
        catch (SmsProviderException)
        {
            return Notice(action, "Sprawdzenie dostawcy nie powiodło się.");
        }

        IResult Notice(string destination, string message)
        {
            var path = destination switch
            {
                "provider" or "provider-health" or "test-sms" => "/admin/providers",
                "settings" or "policy" or "retention" => "/admin/settings",
                _ => "/admin/applications"
            };
            return notices.Redirect(context, path, message);
        }
    }

    private static async Task<IResult> ExportAsync(
        HttpContext context, IAntiforgery csrf, AdminQueries queries, AdminStore admin, GatewayOptions options,
        AdminFilters filters, CancellationToken ct)
    {
        await csrf.ValidateRequestAsync(context);
        var form = await context.Request.ReadFormAsync(ct);
        var selection = filters.Read(context.User, form.Optional("filter"));
        var rows = await queries.History(selection)
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(options.MaxExportRows).ToListAsync(ct);
        var csv = new StringBuilder("id,utworzono_utc,aplikacja,odbiorca,tresc,dostawca,status,segmenty,koszt,waluta,proby\r\n");
        foreach (var row in rows)
            csv.AppendJoin(',', new[] { row.Id.ToString(), row.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
                row.ClientApplication.Name, row.Recipient, row.Message, row.Provider.Name, row.Status.ToString(),
                row.ActualSegmentCount?.ToString(CultureInfo.InvariantCulture),
                row.ActualCostMinorUnits?.ToString(CultureInfo.InvariantCulture), row.Currency,
                row.AttemptCount.ToString(CultureInfo.InvariantCulture) }.Select(CsvCell)).Append("\r\n");
        await admin.RecordAsync("sms_csv_exported", context.User.FindFirstValue(ClaimTypes.NameIdentifier),
            "message", "history", ct);
        return Results.File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv; charset=utf-8", "sms-history.csv");
    }

    internal static string CsvCell(string? value)
    {
        var contents = value ?? "";
        var trimmed = contents.TrimStart();
        if (trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@' ||
            contents.Length > 0 && contents[0] is '\t' or '\r' or '\n')
            contents = "'" + contents;
        return "\"" + contents.Replace("\"", "\"\"") + "\"";
    }

    private static UsagePolicy ReadPolicy(IFormCollection form) => new()
    {
        Enabled = form.Flag("enabled"),
        DailyMessageLimit = form.OptionalNumber("dailyMessages"), MonthlyMessageLimit = form.OptionalNumber("monthlyMessages"),
        DailySegmentLimit = form.OptionalNumber("dailySegments"), MonthlySegmentLimit = form.OptionalNumber("monthlySegments"),
        DailyBudgetMinorUnits = form.OptionalAmount("dailyBudget"), MonthlyBudgetMinorUnits = form.OptionalAmount("monthlyBudget"),
        MaxSegmentsPerMessage = form.OptionalNumber("maxSegments"), MaxMessagesPerRecipient = form.OptionalNumber("perRecipient"),
        RecipientRateLimitWindowSeconds = form.Number("recipientWindow")
    };

    private static GatewaySettings ReadSettings(IFormCollection form) => new()
    {
        SendingEnabled = form.Flag("sending"), DryRun = form.Flag("dryRun"), AllowTransliteration = form.Flag("transliteration"),
        RetentionDays = form.Number("retention"), MaxQueueSize = form.Number("queueSize"), MaxMessageLength = form.Number("messageLength"),
        DefaultTtlSeconds = form.Number("ttl"), MaxTtlSeconds = form.Number("maxTtl"), MaxAttempts = form.Number("attempts"),
        RetryBaseSeconds = form.Number("retryBase"), RetryMaxSeconds = form.Number("retryMax"),
        AllowedRecipientPrefixes = form.Text("allowedPrefixes"), BlockedRecipientPrefixes = form.Text("blockedPrefixes")
    };
}
