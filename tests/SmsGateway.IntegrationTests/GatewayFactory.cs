using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace SmsGateway.IntegrationTests;

public sealed class GatewayFactory : WebApplicationFactory<Program>
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("sms-gateway-tests-");
    public string DirectoryPath => directory.FullName;
    public Dictionary<string, string?> Overrides { get; } = new(StringComparer.OrdinalIgnoreCase);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>(Overrides, StringComparer.OrdinalIgnoreCase)
            {
                ["Gateway:DataDirectory"] = directory.FullName,
                ["Gateway:KeyDirectory"] = Path.Combine(directory.FullName, "keys"),
                ["Gateway:BackupDirectory"] = Path.Combine(directory.FullName, "backups"),
                ["Gateway:ApplyMigrationsOnStartup"] = "true",
                ["Gateway:WorkerEnabled"] = "false"
            }));
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (directory.Exists)
            directory.Delete(recursive: true);
    }
}
