using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Identity;
using SmsGateway.Application;
using SmsGateway.Infrastructure.Persistence;

namespace SmsGateway.Web.Admin;

public static class AdminAuthentication
{
    public const string Role = "Administrator";
    public const string Policy = "GatewayAdministrator";

    public static void AddGatewayAdmin(this WebApplicationBuilder builder)
    {
        builder.Services.AddDataProtection().SetApplicationName("SmsGateway");
        builder.Services.AddOptions<KeyManagementOptions>().Configure<StoragePaths, ILoggerFactory>((options, paths, loggerFactory) =>
        {
            Directory.CreateDirectory(paths.KeyDirectory);
            options.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(paths.KeyDirectory), loggerFactory);
        });

        builder.Services.AddIdentity<IdentityUser, IdentityRole>()
            .AddEntityFrameworkStores<GatewayDbContext>()
            .AddTokenProvider<AdminSecondFactor>(TokenOptions.DefaultAuthenticatorProvider);
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<LoginTickets>();
        builder.Services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme)
            .Configure<GatewayOptions, LoginTickets>((cookie, options, tickets) =>
            {
                cookie.Cookie.Name = builder.Environment.IsDevelopment() ? "SmsGateway.Pending" : "__Host-SmsGateway.Pending";
                cookie.Cookie.Path = "/";
                cookie.Cookie.HttpOnly = true;
                cookie.Cookie.SameSite = SameSiteMode.Strict;
                cookie.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
                    ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                cookie.ExpireTimeSpan = TimeSpan.FromMinutes(options.AdminTwoFactorMinutes);
                cookie.SlidingExpiration = false;
                cookie.SessionStore = tickets;
                cookie.Events.OnSigningIn = async context =>
                {
                    // The temporary Identity principal carries the user ID as its name.
                    var users = context.HttpContext.RequestServices.GetRequiredService<UserManager<IdentityUser>>();
                    var user = await users.FindByIdAsync(context.Principal!.Identity!.Name!);
                    context.Properties.SetString("stamp", user?.SecurityStamp);
                };
                cookie.Events.OnValidatePrincipal = async context =>
                {
                    var users = context.HttpContext.RequestServices.GetRequiredService<UserManager<IdentityUser>>();
                    var user = await users.FindByIdAsync(context.Principal!.Identity!.Name!);
                    if (user is not { TwoFactorEnabled: true, SecurityStamp: not null } ||
                        user.SecurityStamp != context.Properties.GetString("stamp"))
                        context.RejectPrincipal();
                };
            });
        builder.Services.AddOptions<IdentityOptions>().Configure<GatewayOptions>((identity, options) =>
        {
            identity.Password.RequiredLength = options.AdminMinimumPasswordLength;
            identity.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(options.AdminLockoutMinutes);
            identity.Lockout.MaxFailedAccessAttempts = options.AdminFailedAttempts;
        });
        builder.Services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .Configure<GatewayOptions>((cookie, options) =>
            {
                cookie.LoginPath = "/admin/login";
                cookie.AccessDeniedPath = "/admin/login";
                cookie.Cookie.Name = builder.Environment.IsDevelopment() ? "SmsGateway.Admin" : "__Host-SmsGateway.Admin";
                cookie.Cookie.Path = "/";
                cookie.Cookie.HttpOnly = true;
                cookie.Cookie.SameSite = SameSiteMode.Lax;
                cookie.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                cookie.ExpireTimeSpan = TimeSpan.FromMinutes(options.AdminSessionMinutes);
                cookie.SlidingExpiration = false;
                // Invalidate other sessions immediately on changes to the second factor,
                // without refreshing the fixed administrator session lifetime.
                cookie.Events.OnValidatePrincipal = async context =>
                {
                    if (!context.Request.Path.StartsWithSegments("/admin"))
                        return;
                    var signIn = context.HttpContext.RequestServices.GetRequiredService<SignInManager<IdentityUser>>();
                    if (await signIn.ValidateSecurityStampAsync(context.Principal) is null)
                        context.RejectPrincipal();
                };
                cookie.Events.OnRedirectToLogin = WithoutQuery(cookie.Events.OnRedirectToLogin);
                cookie.Events.OnRedirectToAccessDenied = WithoutQuery(cookie.Events.OnRedirectToAccessDenied);
            });
        builder.Services.AddAntiforgery(antiforgery =>
        {
            antiforgery.Cookie.HttpOnly = true;
            antiforgery.Cookie.SameSite = SameSiteMode.Strict;
            antiforgery.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
                ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        });
        builder.Services.AddAuthorizationBuilder().AddPolicy(Policy, policy => policy
            .AddAuthenticationSchemes(IdentityConstants.ApplicationScheme).RequireRole(Role));
        builder.Services.AddCascadingAuthenticationState();
        builder.Services.AddSingleton<AdminNotices>();
    }

    private static Func<RedirectContext<CookieAuthenticationOptions>, Task> WithoutQuery(
        Func<RedirectContext<CookieAuthenticationOptions>, Task> redirect) => context =>
    {
        context.RedirectUri = context.RedirectUri.Split('?', 2)[0];
        return redirect(context);
    };

    public static async Task BootstrapAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var config = services.GetRequiredService<IConfiguration>();
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        var db = services.GetRequiredService<GatewayDbContext>();
        var name = config["Gateway:Bootstrap:UserName"];
        var password = config["Gateway:Bootstrap:Password"];
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("Set Gateway:Bootstrap:UserName and Gateway:Bootstrap:Password.");

        // Identity uses the same scoped DbContext and transaction.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if ((await users.GetUsersInRoleAsync(Role)).Count > 0)
            throw new InvalidOperationException("Administrator bootstrap was already completed.");
        if (!await roles.RoleExistsAsync(Role))
            EnsureSuccess(await roles.CreateAsync(new IdentityRole(Role)));
        var user = new IdentityUser { UserName = name, LockoutEnabled = true, EmailConfirmed = true };
        EnsureSuccess(await users.CreateAsync(user, password));
        EnsureSuccess(await users.AddToRoleAsync(user, Role));
        await transaction.CommitAsync(cancellationToken);
    }

    private static void EnsureSuccess(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException($"Administrator provisioning failed ({string.Join(", ", result.Errors.Select(x => x.Code))}).");
    }
}
