using System.Security.Cryptography;
using System.Text;
using SmsGateway.Application;
using SmsGateway.Infrastructure.Persistence;

namespace SmsGateway.Infrastructure.Security;

public sealed class PrivacyHashes
{
    private readonly byte[] key;

    public PrivacyHashes(StoragePaths paths, GatewayOptions options)
    {
        var file = options.FingerprintKeyFile;
        if (file != Path.GetFileName(file) || file is "" or "." or "..")
            throw new InvalidOperationException("Gateway:FingerprintKeyFile must be a file name.");
        Directory.CreateDirectory(paths.KeyDirectory);
        var path = Path.Combine(paths.KeyDirectory, file);
        if (!File.Exists(path))
            CreateKey(path);
        key = File.ReadAllBytes(path);
        if (key.Length != 32)
            throw new InvalidOperationException("The gateway fingerprint key must contain 32 bytes.");
    }

    public string Protect(string purpose, string value) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{purpose}\0{value}")));

    public static string LegacyRecipient(string recipient) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(recipient)));

    private static void CreateKey(string path)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        var options = new FileStreamOptions
        {
            Access = FileAccess.Write, Mode = FileMode.CreateNew, Share = FileShare.None
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(RandomNumberGenerator.GetBytes(32));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path);
        }
        catch (IOException) when (File.Exists(path))
        {
            // A second instance initialized the key first.
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
