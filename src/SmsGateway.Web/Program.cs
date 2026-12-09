using SmsGateway.Web.Components;

var builder = WebApplication.CreateBuilder(args.Where(argument => argument != "--probe").ToArray());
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
builder.Services.AddHealthChecks();
builder.Services.AddOpenApi();

var app = builder.Build();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAntiforgery();
app.MapHealthChecks("/health/live");
app.MapHealthChecks("/health/ready");
app.MapOpenApi();
app.MapRazorComponents<App>();
await app.RunAsync();
return 0;

public partial class Program;
