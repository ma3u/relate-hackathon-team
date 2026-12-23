#nullable enable

using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Klarbefund.Windows.HealthGraphReceiver;

public interface IIdentityStorage
{
    byte[]? Read(string name);
    void Write(string name, byte[] data);
    void Remove(string name);
}

/// <summary>
/// Persists the pairing certificate, private key, and bearer token encrypted via
/// <see cref="IKeyProtector"/> (TPM CNG with DPAPI fallback) so private keys and tokens
/// never sit on disk in plaintext.
/// </summary>
public sealed class ProtectedIdentityStorage : IIdentityStorage
{
    private readonly string _directory;
    private readonly IKeyProtector _protector;

    public ProtectedIdentityStorage(string directory, IKeyProtector protector)
    {
        _directory = Path.GetFullPath(directory);
        _protector = protector;
    }

    public byte[]? Read(string name)
    {
        var path = Path.Combine(_directory, name + ".enc");
        if (!File.Exists(path)) return null;
        var blob = File.ReadAllBytes(path);
        var data = _protector.Unprotect(blob);
        if (_protector.Upgrade(blob, data) is { } stronger)
        {
            try
            {
                WriteBlob(path, stronger);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The old file stays and still opens; the next start tries again.
            }
        }
        return data;
    }

    public void Write(string name, byte[] data)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, name + ".enc");
        WriteBlob(path, _protector.Protect(data));
    }

    private static void WriteBlob(string path, byte[] protectedBlob)
    {
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(tmp, protectedBlob);
        File.Move(tmp, path, overwrite: true);
    }

    public void Remove(string name)
    {
        var path = Path.Combine(_directory, name + ".enc");
        if (File.Exists(path))
            File.Delete(path);
    }
}

public sealed record ReceiverIdentity(
    string CertificatePem,
    string KeyPem,
    string Token,
    string Fingerprint,
    bool IsP384)
{
    // IsP384 is false for a pairing made before issue #75, whose certificate is on the 256-bit curve
    // P-256. It keeps working; the app asks for a new pairing code, which makes a P-384 certificate.

    public static readonly string[] Names = ["cert.pem", "key.pem", "token"];

    public static ReceiverIdentity Ensure(IIdentityStorage storage, string host, bool rotate = false)
    {
        string? ReadText(string name)
        {
            var data = storage.Read(name);
            return data is null ? null : Encoding.UTF8.GetString(data);
        }

        var certPem = ReadText("cert.pem");
        var keyPem = ReadText("key.pem");

        // A new certificate means every paired phone scans again. `rotate` asks for that anyway, so it
        // replaces a P-256 certificate too; without it an old pairing keeps its certificate.
        if (!CertificateAndKeyUsable(certPem, keyPem) || (rotate && !KeyIsP384(keyPem!)))
        {
            var made = MakeCertificate(host);
            keyPem = made.KeyPem;
            certPem = made.CertificatePem;
            storage.Write("key.pem", Encoding.UTF8.GetBytes(keyPem));
            storage.Write("cert.pem", Encoding.UTF8.GetBytes(certPem));
        }

        var token = (ReadText("token") ?? string.Empty).Trim();
        if (rotate || token.Length == 0)
        {
            token = NewToken();
            storage.Write("token", Encoding.UTF8.GetBytes(token));
        }

        using var cert = X509Certificate2.CreateFromPem(certPem!);
        var fingerprint = Convert.ToHexString(SHA256.HashData(cert.RawData)).ToLowerInvariant();
        return new ReceiverIdentity(certPem!, keyPem!, token, fingerprint, KeyIsP384(keyPem!));
    }

    public static ReceiverIdentity RotateAll(IIdentityStorage storage, string host)
    {
        Forget(storage);
        return Ensure(storage, host, rotate: true);
    }

    public static void Forget(IIdentityStorage storage)
    {
        foreach (var name in Names)
            storage.Remove(name);
    }

    private static bool KeyIsP384(string keyPem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(keyPem);
        return key.KeySize == 384;
    }

    /// <summary>
    /// Validates X.509 v3 + named-curve ECDSA P-384 (or P-256, from before issue #75) + matching private key, as required by
    /// Apple Network/Security stacks (iPhone -> Windows) and Android TrustManagers.
    /// </summary>
    public static bool CertificateAndKeyUsable(string? certPem, string? keyPem)
    {
        if (string.IsNullOrWhiteSpace(certPem) || string.IsNullOrWhiteSpace(keyPem))
            return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(keyPem);
            if (key.KeySize is not (384 or 256)) return false;

            using var cert = X509Certificate2.CreateFromPem(certPem);
            if (cert.Version != 3) return false;
            if (cert.NotAfter <= DateTime.UtcNow.AddDays(7)) return false;

            using var certWithKey = X509Certificate2.CreateFromPem(certPem, keyPem);
            using var pubEc = certWithKey.GetECDsaPublicKey();
            if (pubEc is null || pubEc.KeySize != key.KeySize) return false;

            var bc = cert.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault();
            if (bc is null || bc.CertificateAuthority) return false;

            var eku = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
            var hasServerAuth = eku?.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.1") == true;
            return hasServerAuth;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// A self-signed P-384 certificate. <paramref name="p256"/> makes one as before issue #75, for the tests.
    /// </summary>
    public static (string CertificatePem, string KeyPem) MakeCertificate(string lanAddress, bool p256 = false)
    {
        using var ecdsa = ECDsa.Create(p256 ? ECCurve.NamedCurves.nistP256 : ECCurve.NamedCurves.nistP384);
        var host = NetworkHelpers.HostName();
        var req = new CertificateRequest(
            "CN=Relate Health Graph (local)",
            ecdsa,
            p256 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA384);

        req.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, 0, critical: true));
        req.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        req.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));

        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddDnsName($"{host}.local");
        var ips = new HashSet<IPAddress> { IPAddress.Loopback };
        if (IPAddress.TryParse(lanAddress, out var parsedIp))
            ips.Add(parsedIp);
        foreach (var ip in ips)
            san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build());

        var now = DateTimeOffset.UtcNow;
        using var cert = req.CreateSelfSigned(now.AddHours(-1), now.AddDays(825));

        var certPem = PemEncoding.WriteString("CERTIFICATE", cert.RawData) + "\n";
        var keyPem = PemEncoding.WriteString("PRIVATE KEY", ecdsa.ExportPkcs8PrivateKey()) + "\n";
        return (certPem, keyPem);
    }

    public static string NewToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    /// <summary>
    /// Creates an X509Certificate2 backed by a persisted/exportable PKCS#12 container so Windows
    /// SChannel accepts the ephemeral PEM-imported private key inside Kestrel.
    /// </summary>
    public X509Certificate2 CreateServerCertificate()
    {
        using var ephemeral = X509Certificate2.CreateFromPem(CertificatePem, KeyPem);
        var pfxBytes = ephemeral.Export(X509ContentType.Pkcs12);
        return X509CertificateLoader.LoadPkcs12(pfxBytes, null, X509KeyStorageFlags.Exportable);
    }
}
