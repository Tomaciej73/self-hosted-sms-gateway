using System.Globalization;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmsGateway.Application;
using SmsGateway.Application.Providers;
using SmsGateway.Infrastructure.Administration;
using SmsGateway.Infrastructure.Email;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Providers;
using SmsGateway.Infrastructure.Queue;
using SmsGateway.Infrastructure.Security;
using SmsGateway.Web;
using SmsGateway.Web.Admin;
using SmsGateway.Web.Api;
using SmsGateway.Web.Components;
using SmsGateway.Web.Email;

var storageCommand = args.FirstOrDefault() is "--backup" or "--restore";
if (storageCommand && args.Length != 2)
{
    Console.Error.WriteLine("Podaj jedną nazwę pliku kopii.");
    return 2;
}
var builder = WebApplication.CreateBuilder(storageCommand ? [] :
    args.Where(argument => argument is not ("--probe" or "--check-config" or "--migrate-only" or "--bootstrap-admin")).ToArray());
if (builder.Configuration["Gateway:SecretsDirectory"] is { Length: > 0 } secretsDirectory)
    builder.Configuration.AddKeyPerFile(Path.GetFullPath(secretsDirectory, builder.Environment.ContentRootPath), optional: true);
if (args.Contains("--probe"))
{
    using var client = new HttpClient
    {
        Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue<int>("Gateway:ProbeTimeoutSeconds"))
    };
    try
    {
        using var response = await client.GetAsync(builder.Configuration["Gateway:ProbeUrl"]);
        return response.IsSuccessStatusCode ? 0 : 1;
    }
    catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
    {
        return 1;
    }
}

builder.Services.AddRazorComponents();
builder.AddGatewaySecurity();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<RequestErrors>();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");
builder.Services.AddOpenApi(openApi => openApi.AddDocumentTransformer<OpenApiSecurity>());
builder.Services.ConfigureHttpJsonOptions(json =>
    json.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(services => GatewaySecurity.Validate(services.GetRequiredService<IConfiguration>()
    .GetRequiredSection("Gateway").Get<GatewayOptions>() ?? throw new InvalidOperationException("Missing Gateway configuration.")));
builder.Services.AddSingleton(services => new StoragePaths(
    services.GetRequiredService<GatewayOptions>(),
    builder.Environment.ContentRootPath,
    !builder.Environment.IsEnvironment("Testing")));
builder.Services.AddDbContext<GatewayDbContext>((services, options) =>
    options.UseSqlite(services.GetRequiredService<StoragePaths>().ConnectionString));
builder.Services.AddScoped<DatabaseBootstrap>();
builder.Services.AddSingleton<DatabaseMaintenance>();
builder.Services.AddSingleton<ISmsProvider, MockSmsProvider>();
builder.Services.AddSingleton<ISmsProvider, SmsikProvider>();
builder.Services.AddSingleton<ProviderSecrets>();
builder.Services.AddHttpClient(SmsikProvider.ClientName, (services, client) =>
{
    var config = services.GetRequiredService<GatewayOptions>();
    client.Timeout = TimeSpan.FromSeconds(config.ProviderTimeoutSeconds);
    client.MaxResponseContentBufferSize = config.ProviderMaxResponseBytes;
}).ConfigurePrimaryHttpMessageHandler(PublicHttpsTransport.CreateHandler).RemoveAllLoggers();
builder.Services.AddSingleton<SmsProviderRegistry>();
builder.Services.AddSingleton<SmsProviderResolver>();
builder.Services.AddScoped<SmsQueue>();
builder.Services.AddScoped<QuotaService>();
builder.Services.AddScoped<SmsDispatcher>();
builder.Services.AddScoped<DeliveryReconciler>();
builder.Services.AddScoped<ProviderPolling>();
builder.Services.AddScoped<MessageQueries>();
builder.Services.AddScoped<ApiCredentials>();
builder.Services.AddSingleton<PrivacyHashes>();
builder.Services.AddScoped<AdminStore>();
builder.Services.AddScoped<AdminQueries>();
builder.Services.AddSingleton<AdminFilters>();
builder.Services.AddScoped<RetentionService>();
builder.Services.AddSingleton<EmailProtection>();
builder.Services.AddSingleton<EmailCertificates>();
builder.Services.AddScoped<EmailGateway>();
builder.Services.AddScoped<EmailAdministration>();
builder.Services.AddScoped<EmailQueue>();
builder.Services.AddScoped<EmailDispatcher>();
builder.Services.AddSingleton<EmailTransportClient>();
builder.Services.AddSingleton<EmailSubmission>();
builder.Services.AddHostedService(services => services.GetRequiredService<EmailSubmission>());
builder.Services.AddHostedService<EmailWorker>();
builder.Services.AddHostedService<QueueWorker>();
builder.Services.AddHostedService<ProviderStatusWorker>();
builder.Services.AddHostedService<RetentionWorker>();
builder.Services.AddAuthentication()
    .AddScheme<AuthenticationSchemeOptions, ClientAuthentication>(ClientAuthentication.ApiScheme, _ => { })
    .AddScheme<AuthenticationSchemeOptions, ClientAuthentication>(ClientAuthentication.BasicScheme, _ => { });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(ClientAuthentication.ApiScheme, policy =>
        policy.AddAuthenticationSchemes(ClientAuthentication.ApiScheme).RequireAuthenticatedUser())
    .AddPolicy(ClientAuthentication.BasicScheme, policy =>
        policy.AddAuthenticationSchemes(ClientAuthentication.BasicScheme).RequireAuthenticatedUser());
builder.AddGatewayAdmin();
builder.Services.AddRateLimiter(rate =>
{
    rate.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    rate.AddPolicy("client", context => RateLimitPartition.GetFixedWindowLimiter(
        ClientAuthentication.ApplicationId(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = context.RequestServices.GetRequiredService<GatewayOptions>().ApiRequestsPerMinute,
            Window = TimeSpan.FromMinutes(1)
        }));
    rate.AddPolicy("admin-login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = context.RequestServices.GetRequiredService<GatewayOptions>().LoginRequestsPerMinute,
            Window = TimeSpan.FromMinutes(1)
        }));
    rate.OnRejected = (context, _) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay))
            context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(delay.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        return new ValueTask(RequestErrors.Error(context.HttpContext, 429, "rate_limit", "Zbyt wiele żądań.").ExecuteAsync(context.HttpContext));
    };
});

var app = builder.Build();
GatewayOptions gatewayOptions;
try
{
    gatewayOptions = app.Services.GetRequiredService<GatewayOptions>();
}
catch (OptionsValidationException validation)
{
    foreach (var failure in validation.Failures)
        app.Logger.LogError("Błąd konfiguracji. {GatewaySetting}", failure);
    return 1;
}

if (args.Contains("--check-config"))
{
    app.Logger.LogInformation("Walidacja ustawień bramki zakończona pomyślnie.");
    return 0;
}

if (storageCommand)
{
    try
    {
        var maintenance = app.Services.GetRequiredService<DatabaseMaintenance>();
        await (args[0] == "--backup"
            ? maintenance.BackupAsync(args[1], app.Lifetime.ApplicationStopping)
            : maintenance.RestoreAsync(args[1], app.Lifetime.ApplicationStopping));
        app.Logger.LogInformation("Operacja kopii SQLite zakończyła się prawidłowo.");
        return 0;
    }
    catch (InvalidOperationException failure)
    {
        app.Logger.LogError("Operacja kopii SQLite przerwana. {Reason}", failure.Message);
        return 1;
    }
    catch (Exception failure)
    {
        app.Logger.LogError("Operacja kopii SQLite przerwana. Typ błędu {ErrorType}", failure.GetType().Name);
        return 1;
    }
}
if (args.Contains("--migrate-only") || args.Contains("--bootstrap-admin") || gatewayOptions.ApplyMigrationsOnStartup)
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<DatabaseBootstrap>().InitializeAsync(app.Lifetime.ApplicationStopping);
}
if (args.Contains("--migrate-only"))
    return 0;
if (args.Contains("--bootstrap-admin"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await AdminAuthentication.BootstrapAsync(scope.ServiceProvider, app.Lifetime.ApplicationStopping);
    app.Logger.LogInformation("Utworzono administratora bramki.");
    return 0;
}

app.UseGatewaySecurity();
app.UseExceptionHandler(new ExceptionHandlerOptions { SuppressDiagnosticsCallback = _ => true });
app.UseStatusCodePages(context => RequestErrors.Error(context.HttpContext, context.HttpContext.Response.StatusCode,
    "http_error", "Żądanie nie zostało obsłużone.").ExecuteAsync(context.HttpContext));
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready");
app.MapOpenApi();
app.MapMessages();
app.MapAndroidMessages();
app.MapProviderWebhooks();
app.MapGatewayAdmin();
app.MapRazorComponents<App>();
await app.RunAsync();
return 0;

public partial class Program;
