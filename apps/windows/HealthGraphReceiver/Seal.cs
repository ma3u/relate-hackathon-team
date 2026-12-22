#nullable enable

using System.Security.Cryptography;
using Klarbefund.Windows.HealthGraph;

namespace Klarbefund.Windows.HealthGraphReceiver;

/// <summary>
/// Graph encryption at rest (<c>health.rl</c> &lt;-&gt; <c>health.rl.sealed</c>), matching
/// <c>apps/mac/Klarbefund/Seal.swift</c>. Uses AES-256-GCM with the master 256-bit key
/// protected by TPM CNG inside DPAPI (or CurrentUser DPAPI alone) in <paramref name="wrappedKeyPath"/>.
/// </summary>
public static class Seal
{
    private static readonly byte[] SealMagic = "KLBS1"u8.ToArray(); // Klarbefund sealed v1

    public static void Open(string sealedPath, string storePath, string wrappedKeyPath, IKeyProtector protector)
    {
        if (!File.Exists(sealedPath))
            return;

        // Crash recovery parity with Seal.swift: if plaintext store is newer than the sealed
        // file (the app exited abnormally before sealing), keep the newer store and drop stale seal.
        // Only a store that holds a health graph counts: an empty or schema-less health.rl (a writer
        // that created it after sealing) never costs the sealed graph; it is replaced below.
        if (File.Exists(storePath) && File.GetLastWriteTimeUtc(storePath) >= File.GetLastWriteTimeUtc(sealedPath)
            && HealthStore.HoldsHealthGraph(storePath))
        {
            File.Delete(sealedPath);
            return;
        }

        var key = LoadOrCreateKey(wrappedKeyPath, protector);
        try
        {
            var blob = File.ReadAllBytes(sealedPath);
            if (blob.Length < SealMagic.Length + 12 + 16 || !blob.AsSpan(0, SealMagic.Length).SequenceEqual(SealMagic))
                throw new CryptographicException("Invalid sealed health graph header.");

            var nonce = blob.AsSpan(SealMagic.Length, 12);
            var tag = blob.AsSpan(SealMagic.Length + 12, 16);
            var cipher = blob.AsSpan(SealMagic.Length + 28);
            var plain = new byte[cipher.Length];

            using (var gcm = new AesGcm(key, 16))
            {
                gcm.Decrypt(nonce, cipher, tag, plain);
            }

            WriteAtomic(storePath, plain);
            CryptographicOperations.ZeroMemory(plain);
            File.Delete(sealedPath);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static void Close(string storePath, string sealedPath, string wrappedKeyPath, IKeyProtector protector)
    {
        if (!File.Exists(storePath))
            return;

        // No sealed file yet means nothing depends on the old key, so an outdated one can be replaced.
        var key = LoadOrCreateKey(wrappedKeyPath, protector, mayReplaceOutdated: !File.Exists(sealedPath));
        var plain = File.ReadAllBytes(storePath);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        try
        {
            using (var gcm = new AesGcm(key, 16))
            {
                gcm.Encrypt(nonce, plain, cipher, tag);
            }

            var outBuf = new byte[SealMagic.Length + 12 + 16 + cipher.Length];
            SealMagic.CopyTo(outBuf, 0);
            nonce.CopyTo(outBuf, SealMagic.Length);
            tag.CopyTo(outBuf, SealMagic.Length + 12);
            cipher.CopyTo(outBuf, SealMagic.Length + 28);

            WriteAtomic(sealedPath, outBuf);
            CryptographicOperations.ZeroMemory(plain);
            File.Delete(storePath);
            // As Seal.swift: nothing else is touched. A .rl store keeps its WAL inside the one file.
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>
    /// The graph key. With <paramref name="mayReplaceOutdated"/>, a key whose file is in an older format gives
    /// way to a new one instead of being wrapped again: a copy of the old file (from a backup) then opens no
    /// graph sealed from now on (issue #75). The new key is on disk before anything is sealed with it, and
    /// the plaintext store goes only after that, so a crash in between loses nothing.
    /// </summary>
    private static byte[] LoadOrCreateKey(string wrappedKeyPath, IKeyProtector protector, bool mayReplaceOutdated = false)
    {
        if (File.Exists(wrappedKeyPath))
        {
            var wrapped = File.ReadAllBytes(wrappedKeyPath);
            var key = protector.Unprotect(wrapped);
            if (key.Length != 32)
            {
                CryptographicOperations.ZeroMemory(key);
                throw new CryptographicException("Unwrapped graph key has invalid length.");
            }
            if (mayReplaceOutdated)
            {
                var next = RandomNumberGenerator.GetBytes(32);
                if (protector.Upgrade(wrapped, next) is { } stronger)
                {
                    WriteAtomic(wrappedKeyPath, stronger);
                    CryptographicOperations.ZeroMemory(key);
                    return next;
                }
                CryptographicOperations.ZeroMemory(next);
            }
            return key;
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(wrappedKeyPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var fresh = RandomNumberGenerator.GetBytes(32);
        var blob = protector.Protect(fresh);
        WriteAtomic(wrappedKeyPath, blob);
        return fresh;
    }

    private static void WriteAtomic(string destinationPath, ReadOnlySpan<byte> bytes)
    {
        var full = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = full + ".tmp-" + Guid.NewGuid().ToString("N");
        using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Write(bytes);
            file.Flush(flushToDisk: true); // on the disk before the rename: a power cut never leaves an empty key or graph
        }
        File.Move(tmp, full, overwrite: true);
    }
}
