#nullable enable

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Klarbefund.Windows.HealthGraphReceiver;

public interface IKeyProtector
{
    string BackendName { get; }
    byte[] Protect(ReadOnlySpan<byte> plaintext);
    byte[] Unprotect(ReadOnlySpan<byte> protectedBlob);
}

/// <summary>
/// Wraps sensitive keys (AES-256 graph key, P-256 TLS private key, pairing token) using a
/// non-exportable TPM key via CNG Microsoft Platform Crypto Provider when available, falling back
/// cleanly to CurrentUser DPAPI (<see cref="ProtectedData"/>) when TPM access is unavailable.
/// </summary>
public sealed class WindowsKeyProtector : IKeyProtector
{
    private static readonly byte[] TpmMagic = "KBT1"u8.ToArray();
    private static readonly byte[] DpapiMagic = "KBD1"u8.ToArray();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("red.mabu.klarbefund.windows.v1");

    private readonly string _tpmKeyName;
    private readonly bool _allowTpm;
    private string _lastBackend = "Uninitialized";

    public string BackendName => _lastBackend;

    public WindowsKeyProtector(string tpmKeyName = "Klarbefund-HealthGraph-TPM-v1", bool allowTpm = true)
    {
        _tpmKeyName = tpmKeyName;
        _allowTpm = allowTpm;
    }

    public byte[] Protect(ReadOnlySpan<byte> plaintext)
    {
        if (_allowTpm)
        {
            try
            {
                var blob = ProtectWithTpmHybrid(plaintext);
                _lastBackend = "TPM (Microsoft Platform Crypto Provider)";
                return blob;
            }
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException or UnauthorizedAccessException)
            {
                // TPM absent, disabled, or non-accessible without elevation -> fall back to DPAPI CurrentUser.
            }
        }

        var dpapiCipher = ProtectedData.Protect(plaintext.ToArray(), Entropy, DataProtectionScope.CurrentUser);
        _lastBackend = "DPAPI (CurrentUser)";
        var result = new byte[DpapiMagic.Length + dpapiCipher.Length];
        DpapiMagic.CopyTo(result, 0);
        dpapiCipher.CopyTo(result, DpapiMagic.Length);
        return result;
    }

    public byte[] Unprotect(ReadOnlySpan<byte> protectedBlob)
    {
        if (protectedBlob.Length < 4)
            throw new CryptographicException("Protected key blob is truncated.");

        var magic = protectedBlob[..4];
        var payload = protectedBlob[4..];

        if (magic.SequenceEqual(TpmMagic))
        {
            var plain = UnprotectWithTpmHybrid(payload);
            _lastBackend = "TPM (Microsoft Platform Crypto Provider)";
            return plain;
        }

        if (magic.SequenceEqual(DpapiMagic))
        {
            var plain = ProtectedData.Unprotect(payload.ToArray(), Entropy, DataProtectionScope.CurrentUser);
            _lastBackend = "DPAPI (CurrentUser)";
            return plain;
        }

        throw new CryptographicException("Unrecognized protected key blob format.");
    }

    private byte[] ProtectWithTpmHybrid(ReadOnlySpan<byte> plaintext)
    {
        using var tpmRsa = OpenOrCreateTpmRsaKey(_tpmKeyName);
        var aesKey = RandomNumberGenerator.GetBytes(32);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[16];
        try
        {
            using (var gcm = new AesGcm(aesKey, 16))
            {
                gcm.Encrypt(nonce, plaintext, cipher, tag);
            }
            var wrappedKey = tpmRsa.Encrypt(aesKey, RSAEncryptionPadding.OaepSHA256);

            var outBuf = new byte[4 + 2 + wrappedKey.Length + 12 + 16 + cipher.Length];
            TpmMagic.CopyTo(outBuf, 0);
            BinaryPrimitives.WriteUInt16BigEndian(outBuf.AsSpan(4, 2), (ushort)wrappedKey.Length);
            wrappedKey.CopyTo(outBuf, 6);
            nonce.CopyTo(outBuf, 6 + wrappedKey.Length);
            tag.CopyTo(outBuf, 6 + wrappedKey.Length + 12);
            cipher.CopyTo(outBuf, 6 + wrappedKey.Length + 28);
            return outBuf;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(aesKey);
        }
    }

    private byte[] UnprotectWithTpmHybrid(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2 + 12 + 16)
            throw new CryptographicException("Truncated TPM key envelope.");

        var wrappedLen = BinaryPrimitives.ReadUInt16BigEndian(payload[..2]);
        if (payload.Length < 2 + wrappedLen + 28)
            throw new CryptographicException("Corrupt TPM key envelope length.");

        var wrappedKey = payload.Slice(2, wrappedLen);
        var nonce = payload.Slice(2 + wrappedLen, 12);
        var tag = payload.Slice(2 + wrappedLen + 12, 16);
        var cipher = payload[(2 + wrappedLen + 28)..];

        using var tpmRsa = OpenExistingTpmRsaKey(_tpmKeyName);
        var aesKey = tpmRsa.Decrypt(wrappedKey.ToArray(), RSAEncryptionPadding.OaepSHA256);
        var plain = new byte[cipher.Length];
        try
        {
            using var gcm = new AesGcm(aesKey, 16);
            gcm.Decrypt(nonce, cipher, tag, plain);
            return plain;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(aesKey);
        }
    }

    private static RSACng OpenExistingTpmRsaKey(string keyName)
    {
        var key = CngKey.Open(keyName, CngProvider.MicrosoftPlatformCryptoProvider);
        return new RSACng(key);
    }

    public static void DeleteTpmKeyIfExists(string keyName)
    {
        try
        {
            if (CngKey.Exists(keyName, CngProvider.MicrosoftPlatformCryptoProvider))
            {
                using var key = CngKey.Open(keyName, CngProvider.MicrosoftPlatformCryptoProvider);
                key.Delete();
            }
        }
        catch
        {
            // Ignore when TPM is unavailable in test host.
        }
    }

    private static RSACng OpenOrCreateTpmRsaKey(string keyName)
    {
        if (CngKey.Exists(keyName, CngProvider.MicrosoftPlatformCryptoProvider))
            return OpenExistingTpmRsaKey(keyName);

        var p = new CngKeyCreationParameters
        {
            Provider = CngProvider.MicrosoftPlatformCryptoProvider,
            ExportPolicy = CngExportPolicies.None,
            KeyCreationOptions = CngKeyCreationOptions.None,
            KeyUsage = CngKeyUsages.Decryption | CngKeyUsages.Signing,
        };
        p.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None));
        var created = CngKey.Create(CngAlgorithm.Rsa, keyName, p);
        return new RSACng(created);
    }
}
