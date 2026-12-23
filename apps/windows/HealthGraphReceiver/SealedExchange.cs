#nullable enable

using System.Security.Cryptography;
using System.Text;

namespace Klarbefund.Windows.HealthGraphReceiver;

/// <summary>
/// One request and its answer between a phone and this PC, encrypted and proven with the token from the
/// QR code, inside TLS (issue #75, docs/security/sealed-transfer.md). Port of
/// <c>swift/Sources/HealthGraph/SealedExchange.swift</c>, tested against <c>fixtures/seal/vectors.json</c>.
/// Whoever could forge the receiver's certificate gets neither the token, which is never sent, nor a value.
/// </summary>
public sealed class SealedExchange
{
    /// <summary>The request header that proves the token; on a response it marks a sealed body.</summary>
    public const string HeaderName = "X-Klarbefund-Seal";
    public const string SessionPath = "/v1/session";
    /// <summary>Nonce and tag that AES-GCM adds to a body.</summary>
    public const int Overhead = NonceSize + TagSize;

    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly byte[] _context;
    private readonly byte[] _requestKey;
    private readonly byte[] _responseKey;

    /// <summary>Version, session, salt, tag.</summary>
    public string Header { get; }
    /// <summary>Random and new for each request: the receiver takes each one once.</summary>
    public string Salt { get; }

    public enum Refusal { None, NotProven, OtherSession }

    public SealedExchange(string token, byte[] session, byte[] salt, string method, string path, string report)
    {
        if (session.Length != 32 || salt.Length != 32)
            throw new ArgumentException("The session and the salt are 32 bytes each.");
        _context = Encoding.UTF8.GetBytes($"klarbefund seal 1\n{method}\n{path}\n{report}\n");
        var tag = HMACSHA256.HashData(Key(token, session, salt, "head"), _context);
        Salt = Encode(salt);
        Header = string.Join('.', "1", Encode(session), Salt, Encode(tag));
        _requestKey = Key(token, session, salt, "request");
        _responseKey = Key(token, session, salt, "response");
    }

    /// <summary>The receiver's side: checks a request's header before anything else of it is read.</summary>
    public static Refusal Check(
        string token, byte[] session, string header, string method, string path, string report, out SealedExchange? exchange)
    {
        exchange = null;
        var parts = header.Split('.');
        if (parts.Length != 4 || parts[0] != "1"
            || Decode(parts[1]) is not { } theirs || Decode(parts[2]) is not { } salt || Decode(parts[3]) is not { } tag)
            return Refusal.NotProven;
        if (!theirs.AsSpan().SequenceEqual(session))
            return Refusal.OtherSession;
        var own = new SealedExchange(token, session, salt, method, path, report);
        if (!CryptographicOperations.FixedTimeEquals(tag, Decode(own.Header.Split('.')[3])!))
            return Refusal.NotProven;
        exchange = own;
        return Refusal.None;
    }

    public byte[] SealRequest(byte[] body) => Seal(_requestKey, body, _context);

    /// <exception cref="CryptographicException">The body was changed or made with another token.</exception>
    public byte[] OpenRequest(byte[] sealedBody) => Open(_requestKey, sealedBody, _context);

    /// <summary>The status is authenticated too, so nobody can turn "could not be written" into "stored".</summary>
    public byte[] SealResponse(byte[] body, int status) => Seal(_responseKey, body, WithStatus(status));

    /// <exception cref="CryptographicException">Not this request's answer.</exception>
    public byte[] OpenResponse(byte[] sealedBody, int status) => Open(_responseKey, sealedBody, WithStatus(status));

    private byte[] WithStatus(int status) => [.. _context, .. Encoding.UTF8.GetBytes($"{status}\n")];

    private static byte[] Seal(byte[] key, byte[] plain, byte[] context)
    {
        var result = new byte[NonceSize + plain.Length + TagSize];
        var nonce = result.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plain, result.AsSpan(NonceSize, plain.Length), result.AsSpan(NonceSize + plain.Length), context);
        return result;
    }

    private static byte[] Open(byte[] key, byte[] combined, byte[] context)
    {
        if (combined.Length < Overhead)
            throw new CryptographicException("Too short to be sealed.");
        var plain = new byte[combined.Length - Overhead];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(
            combined.AsSpan(0, NonceSize), combined.AsSpan(NonceSize, plain.Length),
            combined.AsSpan(NonceSize + plain.Length), plain, context);
        return plain;
    }

    private static byte[] Key(string token, byte[] session, byte[] salt, string use) =>
        HKDF.DeriveKey(
            HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(token), 32, [.. session, .. salt],
            Encoding.UTF8.GetBytes($"klarbefund seal 1 {use}"));

    /// <summary>base64url without padding.</summary>
    public static string Encode(byte[] data) =>
        Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    /// <summary>32 bytes from base64url, or null.</summary>
    public static byte[]? Decode(string text)
    {
        if (text.Length != 43)
            return null;
        var bytes = new byte[33];
        return Convert.TryFromBase64String(text.Replace('-', '+').Replace('_', '/') + "=", bytes, out var written) && written == 32
            ? bytes[..32]
            : null;
    }
}
