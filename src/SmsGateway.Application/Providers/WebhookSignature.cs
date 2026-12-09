using System.Security.Cryptography;
using System.Text;

namespace SmsGateway.Application.Providers;

public interface ISmsWebhookProvider
{
    bool HasSignedEventTimestamp { get; }
    IReadOnlyList<ProviderStatusItem> DecodeWebhook(ReadOnlyMemory<byte> signedBody);
}

public static class WebhookSignature
{
    private const string Prefix = "sha256=";

    public static bool Verify(ReadOnlySpan<byte> body, string signature, string? currentSecret, string? previousSecret = null)
    {
        if (string.IsNullOrEmpty(currentSecret) || !signature.StartsWith(Prefix, StringComparison.Ordinal) ||
            signature.Length != Prefix.Length + 64)
            return false;
        byte[] supplied;
        try
        {
            supplied = Convert.FromHexString(signature.AsSpan(Prefix.Length));
        }
        catch (FormatException)
        {
            return false;
        }

        var current = HMACSHA256.HashData(Encoding.UTF8.GetBytes(currentSecret), body);
        var previous = HMACSHA256.HashData(Encoding.UTF8.GetBytes(previousSecret ?? currentSecret), body);
        return CryptographicOperations.FixedTimeEquals(current, supplied) |
            (CryptographicOperations.FixedTimeEquals(previous, supplied) & previousSecret is not null);
    }
}
