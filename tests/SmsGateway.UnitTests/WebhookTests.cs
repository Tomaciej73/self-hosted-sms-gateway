using System.Security.Cryptography;
using SmsGateway.Application.Providers;

namespace SmsGateway.UnitTests;

public sealed class WebhookTests
{
    [Fact]
    public void ValidatesExactBytesAndSupportsPreviousSecretDuringRotation()
    {
        var body = """{"status": "delivered"}"""u8.ToArray();
        const string oldKey = "fixture-old";
        const string currentKey = "fixture-current";
        var signature = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData("fixture-old"u8, body));

        Assert.True(WebhookSignature.Verify(body, signature, currentKey, oldKey));
        Assert.False(WebhookSignature.Verify(body, signature, currentKey));
        Assert.False(WebhookSignature.Verify("""{"status":"delivered"}"""u8, signature, currentKey, oldKey));
        Assert.False(WebhookSignature.Verify(body, "sha256=" + new string('b', 64), currentKey, oldKey));
    }
}
