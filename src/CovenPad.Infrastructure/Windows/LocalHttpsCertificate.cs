using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CovenPad.Infrastructure.Windows;

/// <summary>Local TLS identity. Only the server key is persisted, protected for this Windows user.</summary>
public sealed class LocalHttpsCertificate(string directory)
{
    private readonly object _sync = new();
    public string Address { get; set; } = "127.0.0.1";
    private string KeyPath => Path.Combine(directory, $"CovenPad-{IPAddress.Parse(Address)}.bin");
    public string PublicCertificatePath => Path.ChangeExtension(KeyPath, ".cer");

    public X509Certificate2 GetOrCreate()
    {
        lock (_sync) return LoadOrCreate();
    }

    private X509Certificate2 LoadOrCreate()
    {
        Directory.CreateDirectory(directory);
        if (File.Exists(KeyPath) && File.Exists(PublicCertificatePath))
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(KeyPath), null, DataProtectionScope.CurrentUser);
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12(bytes, null, X509KeyStorageFlags.UserKeySet);
                if (existing.NotAfter.ToUniversalTime() > DateTime.UtcNow)
                {
                    try
                    {
                        using var root = X509CertificateLoader.LoadCertificateFromFile(PublicCertificatePath);
                        using var chain = new X509Chain();
                        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                        chain.ChainPolicy.CustomTrustStore.Add(root);
                        chain.ChainPolicy.DisableCertificateDownloads = true;
                        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                        if (!existing.HasPrivateKey || !existing.MatchesHostname(Address) || !chain.Build(existing))
                            throw new CryptographicException("Сертификат не соответствует ключу или адресу CovenPad.");
                        return existing;
                    }
                    catch
                    {
                        existing.Dispose();
                        throw;
                    }
                }
                existing.Dispose();
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }

        var now = DateTimeOffset.UtcNow;
        using var rootKey = RSA.Create(3072);
        var rootRequest = new CertificateRequest($"CN=CovenPad Local {Address}", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        rootRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey, false));
        // The issuer key is discarded after signing this single certificate. Never install a root automatically.
        using var issuer = rootRequest.CreateSelfSigned(now.AddMinutes(-10), now.AddDays(400));
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={Address}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Parse(Address));
        names.AddDnsName("localhost");
        if (Address != "127.0.0.1") names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        using var issued = request.Create(issuer, now.AddMinutes(-5), now.AddDays(365), RandomNumberGenerator.GetBytes(16));
        using var server = issued.CopyWithPrivateKey(key);
        var pfx = server.Export(X509ContentType.Pkcs12);
        try
        {
            var encrypted = ProtectedData.Protect(pfx, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(KeyPath + ".tmp", encrypted);
            File.WriteAllBytes(PublicCertificatePath + ".tmp", issuer.Export(X509ContentType.Cert));
            File.Move(KeyPath + ".tmp", KeyPath, true);
            File.Move(PublicCertificatePath + ".tmp", PublicCertificatePath, true);
            return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);
        }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }
}
