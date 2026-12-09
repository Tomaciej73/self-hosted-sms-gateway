using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;
using SmsGateway.Application.Providers;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Providers;
using SmsGateway.Infrastructure.Queue;
using SmsGateway.Web;
using SmsGateway.Web.Components;

var builder = WebApplication.CreateBuilder(args.Where(argument => argument is not ("--probe" or "--migrate-only")).ToArray());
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
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database");
builder.Services.AddOpenApi();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(services => services.GetRequiredService<IConfiguration>()
    .GetRequiredSection("Gateway").Get<GatewayOptions>() ?? throw new InvalidOperationException("Missing Gateway configuration."));
builder.Services.AddSingleton(services => new StoragePaths(
    services.GetRequiredService<GatewayOptions>(),
    builder.Environment.ContentRootPath,
    !builder.Environment.IsEnvironment("Testing")));
builder.Services.AddDbContext<GatewayDbContext>((services, options) =>
    options.UseSqlite(services.GetRequiredService<StoragePaths>().ConnectionString));
builder.Services.AddScoped<DatabaseBootstrap>();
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
builder.Services.AddScoped<SmsDispatcher>();
builder.Services.AddHostedService<QueueWorker>();

var app = builder.Build();
if (args.Contains("--migrate-only") || app.Services.GetRequiredService<GatewayOptions>().ApplyMigrationsOnStartup)
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<DatabaseBootstrap>().InitializeAsync(app.Lifetime.ApplicationStopping);
}
if (args.Contains("--migrate-only"))
    return 0;

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAntiforgery();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready");
app.MapOpenApi();
app.MapRazorComponents<App>();
await app.RunAsync();
return 0;

public partial class Program;
