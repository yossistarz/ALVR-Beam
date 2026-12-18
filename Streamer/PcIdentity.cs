using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Avtl;

internal static class PcIdentity
{
    static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AVTL");
    public static string PairingFile => Path.Combine(Folder, "paired-input.sha256");

    public static X509Certificate2 Load()
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, "input.dpapi");
        if (!File.Exists(path))
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=AVTL Streamer", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature |
                X509KeyUsageFlags.KeyEncipherment, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(5));
            var exported = cert.Export(X509ContentType.Pfx);
            try { File.WriteAllBytes(path, ProtectedData.Protect(exported, null, DataProtectionScope.CurrentUser)); }
            finally { CryptographicOperations.ZeroMemory(exported); }
        }
        var pfx = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try { return X509CertificateLoader.LoadPkcs12(pfx, ""); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }
}
