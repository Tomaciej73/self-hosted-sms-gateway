using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using SmsGateway.Application.Providers;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;

namespace SmsGateway.Infrastructure.Providers;

public sealed class ProviderSecrets(IConfiguration configuration, IDataProtectionProvider protection)
{
    public const int ApiKeyMaxLength = 512;

    public string? Get(string? reference, string name) => ProviderIdentity.IsCredentialReference(reference)
        ? configuration[$"Gateway:Credentials:{reference}:{name}"]
        : null;

    public void SetApiKey(SmsProvider provider, string apiKey)
    {
        if (apiKey.Length is 0 or > ApiKeyMaxLength || apiKey.Any(character => character is < '!' or > '~'))
            throw SubmissionRules.Invalid("invalid_provider_key", "Wklej prawidłowy klucz API SMSIK.");

        provider.ProtectedApiKey = Protector(provider).Protect(apiKey);
        provider.ApiKeyPreview = apiKey.Length > 10 ? apiKey[..Math.Min(10, apiKey.Length - 4)] : null;
    }

    public string? GetApiKey(SmsProvider provider)
    {
        if (provider.ProtectedApiKey is not { } encrypted)
            return Get(provider.CredentialReference, "ApiKey");

        try
        {
            return Protector(provider).Unprotect(encrypted);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private IDataProtector Protector(SmsProvider provider) =>
        protection.CreateProtector("SmsGateway.ProviderApiKey.v1", provider.Id.ToString("N"));
}
