using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SmsGateway.Domain;

namespace SmsGateway.Infrastructure.Email;

public sealed class EmailCertificates(EmailProtection protection, TimeProvider clock)
{
    public void GenerateAuthority(EmailSettings settings)
    {
        var now = clock.GetUtcNow();
        using var key = RSA.Create(3072);
        var request = new CertificateRequest("CN=SMS Gateway SMTP CA", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var authority = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(5));

        var pfx = authority.Export(X509ContentType.Pkcs12);
        try
        {
            settings.ProtectedAuthority = protection.Authority.Protect(pfx);
            settings.PublicAuthority = authority.ExportCertificatePem();
            settings.AuthorityExpiresAt = authority.NotAfter.ToUniversalTime();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    public X509Certificate2 IssueServerCertificate(EmailSettings settings)
    {
        var now = clock.GetUtcNow();
        if (settings.ProtectedAuthority is not { } encrypted || settings.AuthorityExpiresAt is not { } expiration || expiration <= now.UtcDateTime)
            throw new CryptographicException("Brak ważnego certyfikatu zaufania SMTP.");

        var pfx = protection.Authority.Unprotect(encrypted);
        try
        {
            using var authority = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.EphemeralKeySet);
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=SMS Gateway SMTP", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
            var names = new SubjectAlternativeNameBuilder();
            if (IPAddress.TryParse(settings.Hostname, out var address))
                names.AddIpAddress(address);
            else
                names.AddDnsName(settings.Hostname);
            request.CertificateExtensions.Add(names.Build());

            var expires = new DateTimeOffset(authority.NotAfter);
            var lifetime = now.AddDays(90);
            var serial = RandomNumberGenerator.GetBytes(16);
            serial[0] |= 0x01;
            using var certificate = request.Create(authority, now.AddMinutes(-1), lifetime < expires ? lifetime : expires, serial);
            return certificate.CopyWithPrivateKey(key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }
}
