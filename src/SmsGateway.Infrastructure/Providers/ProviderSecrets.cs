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
    public const int WebhookSecretMaxLength = 512;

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

    public string? GetApiKey(SmsProvider provider) => provider.ProtectedApiKey is { } encrypted
        ? TryUnprotect(Protector(provider), encrypted)
        : Get(provider.CredentialReference, "ApiKey");

    public void SetWebhookSecret(SmsProvider provider, string secret)
    {
        if (secret.Length is 0 or > WebhookSecretMaxLength || secret.Any(character => character is < '!' or > '~'))
            throw SubmissionRules.Invalid("invalid_webhook_secret", "Wklej prawidłowy sekret webhooka z SMSIK.");
        provider.ProtectedWebhookSecret = WebhookProtector(provider).Protect(secret);
    }

    public string? GetWebhookSecret(SmsProvider provider) => provider.ProtectedWebhookSecret is { } encrypted
        ? TryUnprotect(WebhookProtector(provider), encrypted)
        : Get(provider.CredentialReference, "WebhookSecret");

    private static string? TryUnprotect(IDataProtector protector, string encrypted)
    {
        try
        {
            return protector.Unprotect(encrypted);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private IDataProtector Protector(SmsProvider provider) =>
        protection.CreateProtector("SmsGateway.ProviderApiKey.v1", provider.Id.ToString("N"));

    private IDataProtector WebhookProtector(SmsProvider provider) =>
        protection.CreateProtector("SmsGateway.ProviderWebhookSecret.v1", provider.Id.ToString("N"));
}
