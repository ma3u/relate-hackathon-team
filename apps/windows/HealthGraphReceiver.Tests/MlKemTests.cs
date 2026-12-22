#nullable enable

using System.Diagnostics;
using System.Net;
using Xunit;
using Xunit.Abstractions;

namespace Klarbefund.Windows.HealthGraphReceiver.Tests;

/// <summary>
/// Issue #75: hybrid key exchange with ML-KEM (X25519MLKEM768) on the Windows receiver. Schannel does not
/// report the negotiated group, so an OpenSSL client (3.5 or later) says which one it got. The client also
/// offers P-384, as every real client does: the receiver's certificate has a P-384 key, and Schannel answers a
/// client that does not list the certificate's curve with "protocol version". The app's own check (<see cref="TransportSecurity"/>, which
/// reads the Windows setting) must agree with what the handshake shows.
/// </summary>
public sealed class MlKemTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(new[] { "x25519_mlkem768", "curve25519", "NistP256" }, true)]
    [InlineData(new[] { "X25519_MLKEM768" }, true)]
    [InlineData(new[] { "curve25519", "x25519_mlkem768" }, false)] // must be first, says Microsoft
    [InlineData(new[] { "curve25519", "NistP256", "NistP384" }, false)]
    [InlineData(new string[0], false)]
    public void HybridMustComeFirst(string[] groups, bool safe) =>
        Assert.Equal(safe, TransportSecurity.IsHybridFirst(groups));

    [Fact]
    public void NoSettingMeansClassicalDefaults() => Assert.False(TransportSecurity.IsHybridFirst(null));

    [Fact]
    public async Task HandshakeMatchesTheWindowsSetting()
    {
        var openssl = FindOpenSsl();
        if (openssl is null)
        {
            output.WriteLine("Skipped: no OpenSSL 3.5+ (set OPENSSL to its path).");
            return;
        }

        var dir = TestPaths.CreateTempDir();
        var identity = ReceiverIdentity.Ensure(new ProtectedIdentityStorage(Path.Combine(dir, "id"), new WindowsKeyProtector(allowTpm: false)), "127.0.0.1");
        var core = new ReceiverCore(Path.Combine(dir, "health.rl"), identity.Token, "test-win");
        await using var server = new KestrelReceiverServer(core, identity);
        await server.StartAsync(IPAddress.Loopback, preferredPort: 0);

        string Connect(string groups) => Run(openssl, $"s_client -connect 127.0.0.1:{server.Port} -tls1_3 -groups {groups}");
        var text = Connect("X25519MLKEM768:P-384");
        var negotiated = text.Contains("group: X25519MLKEM768", StringComparison.Ordinal);
        var configured = TransportSecurity.ConfiguredGroups();
        output.WriteLine($"Windows groups: {(configured is null ? "(defaults)" : string.Join(", ", configured))}, by policy: {TransportSecurity.SetByPolicy}");
        foreach (var groups in new[] { "X25519MLKEM768:P-384", "X25519MLKEM768", "X25519", "X25519:P-384", "P-384", "P-256" })
            output.WriteLine($"OpenSSL offers {groups}: {Outcome(Connect(groups))}");

        Assert.Equal(negotiated, TransportSecurity.ReceiverOffersMlKem);
        if (Environment.GetEnvironmentVariable("PQ_EXPECTED") == "1")
            Assert.True(negotiated, "CI turned x25519_mlkem768 on, but the receiver did not negotiate it.");
    }

    private static string Outcome(string text) => string.Join(" | ", text.Split('\n').Select(l => l.Trim())
        .Where(l => l.Contains(" group: ") || l.StartsWith("Peer Temp Key") || l.Contains("alert")));

    private static string? FindOpenSsl()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("OPENSSL"),
            @"C:\Program Files\OpenSSL-Win64\bin\openssl.exe",
            @"C:\Program Files\Git\usr\bin\openssl.exe",
            "openssl",
        };
        foreach (var c in candidates)
        {
            if (string.IsNullOrEmpty(c)) continue;
            try
            {
                if (Run(c, "list -kem-algorithms").Contains("ML-KEM-768", StringComparison.Ordinal))
                    return c;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // not installed there
            }
        }
        return null;
    }

    private static string Run(string exe, string args)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(30_000)) p.Kill();
        return stdout.Result + stderr.Result;
    }
}
