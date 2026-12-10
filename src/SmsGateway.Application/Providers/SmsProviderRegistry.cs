using SmsGateway.Domain;

namespace SmsGateway.Application.Providers;

public sealed class SmsProviderRegistry(IEnumerable<ISmsProvider> providers)
{
    private readonly Dictionary<string, ISmsProvider> providersByType =
        providers.ToDictionary(provider => provider.Type, StringComparer.OrdinalIgnoreCase);

    public IEnumerable<ISmsProvider> Available => providersByType.Values;

    public ISmsProvider? Find(string type) => providersByType.GetValueOrDefault(type);
}

public sealed class SmsProviderResolver(SmsProviderRegistry registry, GatewayOptions options)
{
    public SmsProvider? Resolve(IEnumerable<SmsProvider> providers, bool dryRun)
    {
        return providers.Where(provider => Eligible(provider, dryRun))
            .OrderBy(provider => provider.Priority)
            .ThenBy(provider => provider.Id)
            .FirstOrDefault();
    }

    public bool Eligible(SmsProvider provider, bool dryRun)
    {
        var implementation = registry.Find(provider.Type);
        return provider.Enabled && implementation is not null &&
            implementation.IsSimulation == dryRun && (dryRun || options.AllowLiveProviders || provider.ProtectedApiKey is not null) &&
            implementation.Capabilities.HasFlag(SmsProviderCapabilities.Send) &&
            implementation.ConfigurationProblem(provider) is null;
    }
}
