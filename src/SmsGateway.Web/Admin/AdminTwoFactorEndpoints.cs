using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using SmsGateway.Infrastructure.Administration;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Web.Components.Pages;

namespace SmsGateway.Web.Admin;

internal static class AdminTwoFactorEndpoints
{
    private const string Settings = "/admin/two-factor";

    public static void Map(WebApplication app, RouteGroupBuilder admin)
    {
        app.MapPost("/admin/verify/confirm", VerifyLoginAsync).RequireRateLimiting("admin-login").ExcludeFromDescription();
        app.MapPost("/admin/verify/cancel", async (HttpContext context, IAntiforgery csrf) =>
        {
            await csrf.ValidateRequestAsync(context);
            await context.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
            return Results.Redirect("/admin/login");
        }).ExcludeFromDescription();

        var factors = admin.MapGroup("/two-factor");
        factors.MapGet("/qr", async (HttpContext context, UserManager<IdentityUser> users, AdminSecondFactor factor) =>
        {
            var user = await users.GetUserAsync(context.User);
            if (user is null || factor.PendingSetup(context, user) is not { } setup)
                return Results.NotFound();
            return Results.File(factor.QrCode(user, setup.Secret), "image/png");
        });
        factors.MapPost("/{operation}", ManageAsync).RequireRateLimiting("admin-login");
    }

    private static async Task<IResult> VerifyLoginAsync(HttpContext context, IAntiforgery csrf,
        SignInManager<IdentityUser> signIn, AdminSecondFactor factor, GatewayDbContext db,
        AdminStore audit, AdminNotices notices, CancellationToken ct)
    {
        await csrf.ValidateRequestAsync(context);
        if (signIn.IsSignedIn(context.User))
            return Results.Redirect("/admin");

        var form = await context.Request.ReadFormAsync(ct);
        var code = form.Text("code");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = await signIn.GetTwoFactorAuthenticationUserAsync();
        if (user is not { TwoFactorEnabled: true } || !await signIn.UserManager.IsInRoleAsync(user, AdminAuthentication.Role))
            return notices.Redirect(context, "/admin/login", "Potwierdzenie wygasło. Zaloguj się ponownie.");

        var result = await signIn.TwoFactorAuthenticatorSignInAsync(code, isPersistent: false, rememberClient: false);
        if (result.Succeeded)
        {
            var recovery = AdminSecondFactor.IsRecoveryCode(code);
            string[]? replacement = null;
            if (recovery)
            {
                // With a lost phone, the final backup code must still allow re-enrollment.
                if (await factor.CountAsync(user, ct) == 0)
                    replacement = await factor.ReplaceCodesAsync(user, ct);
                await audit.RecordAsync("administrator_recovery_code_used", user.Id, "account", user.Id, ct);
            }
            await audit.RecordAsync("administrator_signed_in", user.Id, "session", "", ct);
            await tx.CommitAsync(ct);
            if (replacement is not null)
                return new RazorComponentResult<RecoveryCodes>(new { Codes = replacement, LastCodeUsed = true });
            if (recovery)
                return notices.Redirect(context, Settings, "Kod odzyskiwania został wykorzystany. Sprawdź liczbę pozostałych kodów.");
            return Results.Redirect("/admin");
        }

        await audit.RecordAsync("administrator_second_factor_failed", user.Id, "session", "", ct);
        await tx.CommitAsync(ct);
        if (result.IsLockedOut || result.IsNotAllowed)
        {
            await context.SignOutAsync(IdentityConstants.TwoFactorUserIdScheme);
            return notices.Redirect(context, "/admin/login", "Nie udało się zalogować. Spróbuj później.");
        }
        return notices.Redirect(context, "/admin/verify", "Kod jest błędny, wygasł lub był już użyty. Wpisz nowy kod.");
    }

    private static async Task<IResult> ManageAsync(string operation, HttpContext context, IAntiforgery csrf,
        SignInManager<IdentityUser> signIn, AdminSecondFactor factor, GatewayDbContext db,
        AdminStore audit, AdminNotices notices, CancellationToken ct)
    {
        await csrf.ValidateRequestAsync(context);
        if (operation == "cancel")
        {
            AdminSecondFactor.EndSetup(context);
            return Results.Redirect("/admin/settings");
        }
        if (operation is not ("start" or "confirm" or "disable" or "regenerate"))
            return Results.NotFound();

        var form = await context.Request.ReadFormAsync(ct);
        var users = signIn.UserManager;
        var user = await users.GetUserAsync(context.User);
        if (user is null || await users.IsLockedOutAsync(user))
            return notices.Redirect(context, Settings, "Spróbuj ponownie później.");
        if (user.TwoFactorEnabled != (operation is "disable" or "regenerate"))
            return Results.Redirect(Settings);

        // A short-lived setup cookie proves the password was checked in the previous step.
        if (operation != "confirm" &&
            !(await signIn.CheckPasswordSignInAsync(user, form.Text("password"), lockoutOnFailure: true)).Succeeded)
            return await InvalidAsync();
        if (operation == "start")
        {
            factor.BeginSetup(context, user);
            return Results.Redirect(Settings);
        }

        var code = form.Text("code");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (operation == "confirm")
        {
            var setup = factor.PendingSetup(context, user);
            if (setup is null)
                return notices.Redirect(context, Settings, "Konfiguracja wygasła. Zacznij ponownie od podania hasła.");
            if (!factor.ConfirmSetup(user, setup.Secret, code))
                return notices.Redirect(context, Settings, "Sprawdź kod z aplikacji i spróbuj ponownie.");
        }
        else if (!await factor.ConsumeAsync(user, code, ct))
        {
            await users.AccessFailedAsync(user);
            var failure = await InvalidAsync();
            await tx.CommitAsync(ct);
            return failure;
        }

        if (!(await users.ResetAccessFailedCountAsync(user)).Succeeded)
            return Results.Redirect(Settings);
        var change = operation == "regenerate"
            ? await users.UpdateSecurityStampAsync(user)
            : await users.SetTwoFactorEnabledAsync(user, operation == "confirm");
        if (!change.Succeeded)
            return notices.Redirect(context, Settings, "Nie zapisano zmiany. Odśwież stronę i spróbuj ponownie.");

        string[]? codes = null;
        if (operation == "disable")
            await factor.ClearAsync(user, ct);
        else
            codes = await factor.ReplaceCodesAsync(user, ct);
        var action = operation switch
        {
            "confirm" => "administrator_totp_enabled",
            "disable" => "administrator_totp_disabled",
            _ => "administrator_recovery_codes_replaced"
        };
        await audit.RecordAsync(action, user.Id, "account", user.Id, ct);
        await tx.CommitAsync(ct);

        AdminSecondFactor.EndSetup(context);
        await signIn.RefreshSignInAsync(user);
        return codes is null
            ? notices.Redirect(context, Settings, "Logowanie dwuskładnikowe zostało wyłączone.")
            : new RazorComponentResult<RecoveryCodes>(new { Codes = codes });

        async Task<IResult> InvalidAsync()
        {
            await audit.RecordAsync("administrator_totp_change_failed", user.Id, "account", user.Id, ct);
            return notices.Redirect(context, Settings, "Nie udało się potwierdzić danych. Sprawdź je lub spróbuj później.");
        }
    }
}
