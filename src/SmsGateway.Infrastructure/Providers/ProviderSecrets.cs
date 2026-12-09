using Microsoft.Extensions.Configuration;
using SmsGateway.Application.Providers;

namespace SmsGateway.Infrastructure.Providers;

public sealed class ProviderSecrets(IConfiguration configuration)
{
    public string? Get(string? reference, string name) => ProviderIdentity.IsCredentialReference(reference)
        ? configuration[$"Gateway:Credentials:{reference}:{name}"]
        : null;
}
