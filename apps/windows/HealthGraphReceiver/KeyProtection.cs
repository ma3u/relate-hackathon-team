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

    /// <summary>
    /// Protects <paramref name="plaintext"/> for the place of <paramref name="oldBlob"/> when that blob is in
    /// an older, weaker format; null when it is not, or when the stronger format cannot be made now. The
    /// result is already read back once, so it can replace the old blob.
    /// </summary>
    byte[]? Upgrade(ReadOnlySpan<byte> oldBlob, ReadOnlySpan<byte> plaintext) => null;
}

/// <summary>
/// Wraps sensitive keys (AES-256 graph key, P-384 TLS private key, pairing token) using a
/// non-exportable TPM key via CNG Microsoft Platform Crypto Provider when available, falling back
/// cleanly to CurrentUser DPAPI (<see cref="ProtectedData"/>) when TPM access is unavailable.
/// <para>
/// The TPM key is RSA-2048, so the TPM envelope also gets a DPAPI layer around it (<c>KBT2</c>, issue #75):
/// with a copy of the file, someone who can break RSA-2048 still faces DPAPI, which is symmetric, and who
/// has the DPAPI keys still needs this PC's TPM. Blobs without that layer (<c>KBT1</c>) are read and
/// upgraded.
/// </para>
/// </summary>
public sealed class WindowsKeyProtector : IKeyProtector
{
    private const string TpmOnlyBackend = "TPM (Microsoft Platform Crypto Provider)";
    private const string TpmAndDpapiBackend = TpmOnlyBackend + " + DPAPI (CurrentUser)";

    private static readonly byte[] TpmMagic = "KBT1"u8.ToArray();
    private static readonly byte[] TpmAndDpapiMagic = "KBT2"u8.ToArray();
    private static readonly byte[] DpapiMagic = "KBD1"u8.ToArray();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("red.mabu.klarbefund.windows.v1");

    private readonly string _tpmKeyName;
    private readonly bool _allowTpm;
    private readonly CngProvider _provider;
    private string _lastBackend = "Uninitialized";

    public string BackendName => _lastBackend;

    /// <param name="provider">The TPM's provider by default. Tests pass Windows' software provider, since CI has no TPM.</param>
    public WindowsKeyProtector(string tpmKeyName = "Klarbefund-HealthGraph-TPM-v1", bool allowTpm = true, CngProvider? provider = null)
    {
        _provider = provider ?? CngProvider.MicrosoftPlatformCryptoProvider;
        _tpmKeyName = tpmKeyName;
        _allowTpm = allowTpm;
    }

    public byte[] Protect(ReadOnlySpan<byte> plaintext)
    {
        if (_allowTpm)
        {
            try
            {
                var blob = WithDpapi(TpmAndDpapiMagic, ProtectWithTpmHybrid(plaintext));
                _lastBackend = TpmAndDpapiBackend;
                return blob;
            }
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException or UnauthorizedAccessException)
            {
                // TPM absent, disabled, or non-accessible without elevation -> fall back to DPAPI CurrentUser.
            }
        }

        var result = WithDpapi(DpapiMagic, plaintext.ToArray());
        _lastBackend = "DPAPI (CurrentUser)";
        return result;
    }

    public byte[]? Upgrade(ReadOnlySpan<byte> oldBlob, ReadOnlySpan<byte> plaintext)
    {
        if (!_allowTpm || oldBlob.Length < 4 || !oldBlob[..4].SequenceEqual(TpmMagic))
            return null;
        var backend = _lastBackend;
        try
        {
            // Protect falls back to DPAPI alone when the TPM does not answer. That is no upgrade: the old
            // blob stays bound to the TPM, and the next time tries again.
            var blob = Protect(plaintext);
            if (blob.AsSpan(0, 4).SequenceEqual(TpmAndDpapiMagic))
            {
                var back = Unprotect(blob);
                var same = CryptographicOperations.FixedTimeEquals(back, plaintext);
                CryptographicOperations.ZeroMemory(back);
                if (same) return blob;
            }
        }
        catch (CryptographicException)
        {
            // Not now: the old blob stays.
        }
        _lastBackend = backend;
        return null;
    }

    private static byte[] WithDpapi(byte[] magic, byte[] data)
    {
        var cipher = ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
        return [.. magic, .. cipher];
    }

    public byte[] Unprotect(ReadOnlySpan<byte> protectedBlob)
    {
        if (protectedBlob.Length < 4)
            throw new CryptographicException("Protected key blob is truncated.");

        var magic = protectedBlob[..4];
        var payload = protectedBlob[4..];

        if (magic.SequenceEqual(TpmAndDpapiMagic))
        {
            var envelope = ProtectedData.Unprotect(payload.ToArray(), Entropy, DataProtectionScope.CurrentUser);
            var plain = UnprotectWithTpmHybrid(envelope);
            _lastBackend = TpmAndDpapiBackend;
            return plain;
        }

        if (magic.SequenceEqual(TpmMagic))
        {
            var plain = UnprotectWithTpmHybrid(payload);
            _lastBackend = TpmOnlyBackend;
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

            var outBuf = new byte[2 + wrappedKey.Length + 12 + 16 + cipher.Length];
            BinaryPrimitives.WriteUInt16BigEndian(outBuf.AsSpan(0, 2), (ushort)wrappedKey.Length);
            wrappedKey.CopyTo(outBuf, 2);
            nonce.CopyTo(outBuf, 2 + wrappedKey.Length);
            tag.CopyTo(outBuf, 2 + wrappedKey.Length + 12);
            cipher.CopyTo(outBuf, 2 + wrappedKey.Length + 28);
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

    private RSACng OpenExistingTpmRsaKey(string keyName)
    {
        var key = CngKey.Open(keyName, _provider);
        return new RSACng(key);
    }

    public static void DeleteTpmKeyIfExists(string keyName, CngProvider? provider = null)
    {
        provider ??= CngProvider.MicrosoftPlatformCryptoProvider;
        try
        {
            if (CngKey.Exists(keyName, provider))
            {
                using var key = CngKey.Open(keyName, provider);
                key.Delete();
            }
        }
        catch
        {
            // Ignore when TPM is unavailable in test host.
        }
    }

    private RSACng OpenOrCreateTpmRsaKey(string keyName)
    {
        if (CngKey.Exists(keyName, _provider))
            return OpenExistingTpmRsaKey(keyName);

        var p = new CngKeyCreationParameters
        {
            Provider = _provider,
            ExportPolicy = CngExportPolicies.None,
            KeyCreationOptions = CngKeyCreationOptions.None,
            KeyUsage = CngKeyUsages.Decryption | CngKeyUsages.Signing,
        };
        p.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None));
        var created = CngKey.Create(CngAlgorithm.Rsa, keyName, p);
        return new RSACng(created);
    }
}
