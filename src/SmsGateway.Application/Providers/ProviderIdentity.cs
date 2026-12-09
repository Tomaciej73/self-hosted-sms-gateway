using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SmsGateway.Application.Providers;

public static partial class ProviderIdentity
{
    public static string DeliveryKey(Guid applicationId, Guid messageId) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{applicationId:N}:{messageId:N}")));

    public static bool IsE164(string? value) => value is not null && E164Pattern().IsMatch(value);

    public static bool IsCredentialReference(string? value) => value is not null && ReferencePattern().IsMatch(value);

    [GeneratedRegex(@"\A\+[1-9][0-9]{1,14}\z", RegexOptions.CultureInvariant)]
    private static partial Regex E164Pattern();

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReferencePattern();
}
