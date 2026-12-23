#nullable enable

using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Klarbefund.Windows.HealthGraph;
using Microsoft.Win32;
using Xunit;
using Xunit.Abstractions;

namespace Klarbefund.Windows.HealthGraphReceiver.Tests;

internal static class TestPaths
{
    public static string RepoRoot { get; } = FindRepoRoot();
    public static string GoldenPath => Path.Combine(RepoRoot, "fixtures", "fhir", "2026-09-04-praxis-muster.json");
    public static string WearablesPath => Path.Combine(RepoRoot, "fixtures", "apple-health-weekly.json");

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "health_graph", "schema.cypher")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found");
    }

    public static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "klarbefund-rcv-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}

public sealed class NetworkAndQrTests
{
    [Fact]
    public void PrivateNetworkRuleMatchesSwiftReceiver()
    {
        foreach (var ip in new[] { "127.0.0.1", "10.1.2.3", "172.16.0.1", "172.31.255.1", "192.168.1.20", "169.254.1.1", "::1", "fe80::1", "fd00::1", "::ffff:192.168.1.5" })
            Assert.True(NetworkHelpers.IsPrivate(ip), ip);

        foreach (var ip in new[] { "8.8.8.8", "172.32.0.1", "100.64.0.1", "2001:db8::1", "::ffff:8.8.8.8", "nonsense", "", null })
            Assert.False(NetworkHelpers.IsPrivate(ip), ip ?? "<null>");
    }

    [Fact]
    public void ConstantTimeEqualWorks()
    {
        Assert.True(NetworkHelpers.ConstantTimeEqual("Bearer abc", "Bearer abc"));
        Assert.False(NetworkHelpers.ConstantTimeEqual("Bearer abc", "Bearer abd"));
        Assert.False(NetworkHelpers.ConstantTimeEqual("Bearer ab", "Bearer abc"));
    }

    [Fact]
    public void ConnectionLimitEnforcesTotalAndPerIp()
    {
        var limit = new ConnectionLimit(total: 3, perAddress: 2);
        Assert.True(limit.TryAcquire("10.0.0.2") && limit.TryAcquire("10.0.0.2"));
        Assert.False(limit.TryAcquire("10.0.0.2"));
        Assert.True(limit.TryAcquire("10.0.0.3"));
        Assert.False(limit.TryAcquire("10.0.0.4"));
        limit.Release("10.0.0.2");
        Assert.True(limit.TryAcquire("10.0.0.4"));
        limit.Release("10.0.0.9");
        Assert.False(limit.TryAcquire("10.0.0.5"));
    }

    [Fact]
    public void PairingLinkAndQrCodePngRender()
    {
        var dir = TestPaths.CreateTempDir();
        try
        {
            var id = ReceiverIdentity.Ensure(new ProtectedIdentityStorage(dir, new WindowsKeyProtector(allowTpm: false)), "192.168.1.20");
            var link = NetworkHelpers.PairingLink("https://192.168.1.20:8787", id.Token, id.Fingerprint, "my pc", "health.rl");

            var uri = new Uri(link);
            Assert.Equal("klarbefund", uri.Scheme);
            Assert.Equal("relate", uri.Host);
            Assert.Contains("url=https%3A%2F%2F192.168.1.20%3A8787", link);
            Assert.Contains("name=my%20pc", link);
            Assert.EndsWith("&seal=1", link);

            var png = QrCodeHelper.RenderPng(link);
            Assert.True(png.Length > 200);
            Assert.Equal([0x89, 0x50, 0x4E, 0x47], png[..4]);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public sealed class IdentityAndSealTests(ITestOutputHelper output)
{
    private sealed class MemoryIdentityStorage : IIdentityStorage
    {
        public readonly Dictionary<string, byte[]> Items = new(StringComparer.Ordinal);
        public byte[]? Read(string name) => Items.TryGetValue(name, out var d) ? d : null;
        public void Write(string name, byte[] data) => Items[name] = data;
        public void Remove(string name) => Items.Remove(name);
    }

    [Fact]
    public void CertificateMeetsAppleAndAndroidP384X509v3Requirements()
    {
        var mem = new MemoryIdentityStorage();
        var id = ReceiverIdentity.Ensure(mem, "192.168.1.20");
        Assert.Equal(64, id.Fingerprint.Length);
        Assert.True(id.Token.Length >= 43);

        using var cert = X509Certificate2.CreateFromPem(id.CertificatePem);
        Assert.Equal(3, cert.Version);
        Assert.Equal(cert.Issuer, cert.Subject);
        Assert.True((cert.NotAfter - cert.NotBefore).TotalDays > 800);

        using var ec = cert.GetECDsaPublicKey();
        Assert.NotNull(ec);
        Assert.Equal(384, ec!.KeySize);
        Assert.True(id.IsP384);
        Assert.Equal("1.3.132.0.34", ec.ExportParameters(false).Curve.Oid.Value);

        var bc = Assert.Single(cert.Extensions.OfType<X509BasicConstraintsExtension>());
        Assert.False(bc.CertificateAuthority);

        var eku = Assert.Single(cert.Extensions.OfType<X509EnhancedKeyUsageExtension>());
        Assert.Contains(eku.EnhancedKeyUsages.Cast<Oid>(), o => o.Value == "1.3.6.1.5.5.7.3.1");

        var sanExt = Assert.Single(cert.Extensions, e => e.Oid?.Value == "2.5.29.17").Format(false);
        Assert.Contains("localhost", sanExt);
        Assert.Contains("127.0.0.1", sanExt);
        Assert.Contains("192.168.1.20", sanExt);

        // Idempotent reuse + rotation + corrupt replacement
        var again = ReceiverIdentity.Ensure(mem, "192.168.1.20");
        Assert.Equal(id.Fingerprint, again.Fingerprint);
        Assert.Equal(id.Token, again.Token);

        mem.Items["key.pem"] = Encoding.UTF8.GetBytes("corrupt");
        var rekeyed = ReceiverIdentity.Ensure(mem, "192.168.1.20");
        Assert.NotEqual(id.Fingerprint, rekeyed.Fingerprint);
        Assert.Equal(id.Token, rekeyed.Token);

        var rotated = ReceiverIdentity.RotateAll(mem, "192.168.1.20");
        Assert.NotEqual(rekeyed.Fingerprint, rotated.Fingerprint);
        Assert.NotEqual(rekeyed.Token, rotated.Token);
    }

    /// <summary>
    /// Issue #75: a pairing from before (P-256) keeps its certificate, still answers a phone that pins it,
    /// and says that it is old. A new pairing code moves it to P-384.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PairingsOnBothCurvesAnswerThePinnedPhone(bool p256)
    {
        var dir = TestPaths.CreateTempDir();
        try
        {
            var mem = new MemoryIdentityStorage();
            if (p256)
            {
                var made = ReceiverIdentity.MakeCertificate("127.0.0.1", p256: true);
                mem.Items["cert.pem"] = Encoding.UTF8.GetBytes(made.CertificatePem);
                mem.Items["key.pem"] = Encoding.UTF8.GetBytes(made.KeyPem);
            }
            var id = ReceiverIdentity.Ensure(mem, "127.0.0.1");
            Assert.Equal(!p256, id.IsP384);
            Assert.Equal(id.Fingerprint, ReceiverIdentity.Ensure(mem, "127.0.0.1").Fingerprint);

            var core = new ReceiverCore(Path.Combine(dir, "health.rl"), id.Token, "test-win");
            await using (var server = new KestrelReceiverServer(core, id))
            {
                await server.StartAsync(System.Net.IPAddress.Loopback, preferredPort: 0);
                string? seen = null;
                using var handler = new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (_, c, _, _) =>
                    {
                        seen = Convert.ToHexString(SHA256.HashData(c!.RawData)).ToLowerInvariant();
                        return seen == id.Fingerprint;
                    },
                };
                using var client = new HttpClient(handler);
                client.DefaultRequestHeaders.Authorization = new("Bearer", id.Token);
                using var answer = await client.GetAsync($"https://127.0.0.1:{server.Port}/v1/status");
                Assert.Equal(System.Net.HttpStatusCode.OK, answer.StatusCode);
                Assert.Equal(id.Fingerprint, seen);
            }

            var rotated = ReceiverIdentity.Ensure(mem, "127.0.0.1", rotate: true);
            Assert.True(rotated.IsP384);
            Assert.NotEqual(id.Token, rotated.Token);
            Assert.Equal(p256, rotated.Fingerprint != id.Fingerprint);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ProtectedIdentityNeverWritesPlaintextSecretsToDisk()
    {
        var dir = TestPaths.CreateTempDir();
        var tpmKey = "Klarbefund-Test-Id-" + Guid.NewGuid().ToString("N");
        try
        {
            var protector = new WindowsKeyProtector(tpmKey, allowTpm: true);
            var storage = new ProtectedIdentityStorage(dir, protector);
            var id = ReceiverIdentity.Ensure(storage, "127.0.0.1");
            output.WriteLine($"Identity KeyProtector backend: {protector.BackendName}");

            var keyBytes = File.ReadAllText(Path.Combine(dir, "key.pem.enc"));
            var tokBytes = File.ReadAllText(Path.Combine(dir, "token.enc"));
            Assert.DoesNotContain("BEGIN PRIVATE KEY", keyBytes, StringComparison.Ordinal);
            Assert.DoesNotContain(id.Token, tokBytes, StringComparison.Ordinal);

            var reloaded = ReceiverIdentity.Ensure(storage, "127.0.0.1");
            Assert.Equal(id.Fingerprint, reloaded.Fingerprint);
            Assert.Equal(id.Token, reloaded.Token);
        }
        finally
        {
            WindowsKeyProtector.DeleteTpmKeyIfExists(tpmKey);
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SealEncryptsRelateStoreAndDetectsTamperAndRecoversCrash(bool allowTpm)
    {
        var dir = TestPaths.CreateTempDir();
        var tpmKey = "Klarbefund-Test-Seal-" + Guid.NewGuid().ToString("N");
        try
        {
            var storePath = Path.Combine(dir, "health.rl");
            var sealedPath = Path.Combine(dir, "health.rl.sealed");
            var keyPath = Path.Combine(dir, "health.key.protected");
            var protector = new WindowsKeyProtector(tpmKey, allowTpm: allowTpm);

            using (var store = new HealthStore(storePath))
            {
                store.InitSchema();
                store.ReceiveReport(FhirParser.LoadBundle(File.ReadAllBytes(TestPaths.GoldenPath)));
            }
            var plainBytes = File.ReadAllBytes(storePath);

            Seal.Close(storePath, sealedPath, keyPath, protector);
            output.WriteLine($"Seal backend (allowTpm={allowTpm}): {protector.BackendName}");
            Assert.False(File.Exists(storePath));
            Assert.True(File.Exists(sealedPath));
            Assert.True(File.Exists(keyPath));
            Assert.NotEqual(plainBytes, File.ReadAllBytes(sealedPath));

            // Corrupt ciphertext must fail visibly with AuthenticationTagMismatchException / CryptographicException
            var tampered = File.ReadAllBytes(sealedPath);
            tampered[^1] ^= 0xFF;
            var tamperedPath = sealedPath + ".bad";
            File.WriteAllBytes(tamperedPath, tampered);
            Assert.ThrowsAny<CryptographicException>(() => Seal.Open(tamperedPath, storePath, keyPath, protector));

            // Real sealed store opens back into valid Relate graph
            Seal.Open(sealedPath, storePath, keyPath, protector);
            Assert.True(File.Exists(storePath));
            Assert.False(File.Exists(sealedPath));
            using (var reopened = new HealthStore(storePath, readOnly: true))
            {
                Assert.Equal(7, reopened.Count("Observation"));
            }

            // Crash recovery: an unsealed health graph newer than the seal (the app stopped without
            // sealing) is kept, and the stale seal goes, as in Seal.swift.
            Seal.Close(storePath, sealedPath, keyPath, protector);
            using (var newer = new HealthStore(storePath))
            {
                newer.InitSchema();
                newer.SeedKnowledge();
            }
            File.SetLastWriteTimeUtc(sealedPath, DateTime.UtcNow.AddMinutes(-5));
            File.SetLastWriteTimeUtc(storePath, DateTime.UtcNow);
            Seal.Open(sealedPath, storePath, keyPath, protector);
            Assert.False(File.Exists(sealedPath));
            Assert.True(File.Exists(storePath));
            using (var kept = new HealthStore(storePath, readOnly: true))
            {
                Assert.Equal(0, kept.Count("Observation"));
            }
        }
        finally
        {
            if (allowTpm) WindowsKeyProtector.DeleteTpmKeyIfExists(tpmKey);
            Directory.Delete(dir, true);
        }
    }

    /// <summary>What an earlier version wrote: the TPM envelope (KBT1) without the DPAPI layer around it.</summary>
    private static byte[] AsEarlierVersion(byte[] blob)
    {
        Assert.Equal("KBT2", Encoding.ASCII.GetString(blob, 0, 4));
        var entropy = Encoding.UTF8.GetBytes("red.mabu.klarbefund.windows.v1");
        return [.. "KBT1"u8, .. ProtectedData.Unprotect(blob[4..], entropy, DataProtectionScope.CurrentUser)];
    }

    /// <summary>
    /// Issue #75: RSA-2048 alone never protects a key. Files from before are read and upgraded, and the graph
    /// gets a new key, so the old key file opens nothing sealed afterwards. Windows' software provider stands
    /// in for the TPM, which CI does not have.
    /// </summary>
    [Fact]
    public void OlderTpmBlobsGetTheDpapiLayerAndTheGraphANewKey()
    {
        var dir = TestPaths.CreateTempDir();
        var name = "Klarbefund-Test-Upgrade-" + Guid.NewGuid().ToString("N");
        var software = CngProvider.MicrosoftSoftwareKeyStorageProvider;
        try
        {
            var protector = new WindowsKeyProtector(name, provider: software);

            // Pairing: the same certificate and token, in new files.
            var storage = new ProtectedIdentityStorage(dir, protector);
            var id = ReceiverIdentity.Ensure(storage, "127.0.0.1");
            foreach (var item in ReceiverIdentity.Names)
            {
                var path = Path.Combine(dir, item + ".enc");
                File.WriteAllBytes(path, AsEarlierVersion(File.ReadAllBytes(path)));
            }
            var again = ReceiverIdentity.Ensure(storage, "127.0.0.1");
            Assert.Equal(id, again);
            foreach (var item in ReceiverIdentity.Names)
                Assert.Equal("KBT2", Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(dir, item + ".enc")), 0, 4));

            // Graph: sealed by an earlier version, opened, sealed again.
            var storePath = Path.Combine(dir, "health.rl");
            var sealedPath = Path.Combine(dir, "health.rl.sealed");
            var keyPath = Path.Combine(dir, "health.key.protected");
            using (var store = new HealthStore(storePath))
            {
                store.InitSchema();
                store.ReceiveReport(FhirParser.LoadBundle(File.ReadAllBytes(TestPaths.GoldenPath)));
            }
            Seal.Close(storePath, sealedPath, keyPath, protector);
            var oldKeyFile = AsEarlierVersion(File.ReadAllBytes(keyPath));
            File.WriteAllBytes(keyPath, oldKeyFile);
            Seal.Open(sealedPath, storePath, keyPath, protector);
            Assert.Equal(oldKeyFile, File.ReadAllBytes(keyPath));
            Seal.Close(storePath, sealedPath, keyPath, protector);
            Assert.Equal("KBT2", Encoding.ASCII.GetString(File.ReadAllBytes(keyPath), 0, 4));
            Assert.NotEqual(protector.Unprotect(oldKeyFile), protector.Unprotect(File.ReadAllBytes(keyPath)));

            var oldCopy = Path.Combine(dir, "backup.key.protected");
            File.WriteAllBytes(oldCopy, oldKeyFile);
            Assert.ThrowsAny<CryptographicException>(() => Seal.Open(sealedPath, storePath, oldCopy, protector));
            Assert.False(File.Exists(storePath));

            // The new key stays from then on, and the graph is whole.
            var newKeyFile = File.ReadAllBytes(keyPath);
            Seal.Open(sealedPath, storePath, keyPath, protector);
            using (var reopened = new HealthStore(storePath, readOnly: true))
                Assert.Equal(7, reopened.Count("Observation"));
            Seal.Close(storePath, sealedPath, keyPath, protector);
            Assert.Equal(newKeyFile, File.ReadAllBytes(keyPath));

            // While a sealed graph still needs the old key, the key file is left alone.
            File.WriteAllBytes(keyPath, oldKeyFile);
            File.WriteAllBytes(storePath, [1, 2, 3]);
            Seal.Close(storePath, sealedPath, keyPath, protector);
            Assert.Equal(oldKeyFile, File.ReadAllBytes(keyPath));
        }
        finally
        {
            WindowsKeyProtector.DeleteTpmKeyIfExists(name, software);
            Directory.Delete(dir, true);
        }
    }

    /// <summary>Without the TPM an old blob is not rewritten for DPAPI alone, which would drop the TPM binding.</summary>
    [Fact]
    public void AnUpgradeNeverFallsBackToDpapiAlone()
    {
        var old = "KBT1"u8.ToArray();
        Assert.Null(new WindowsKeyProtector(allowTpm: false).Upgrade(old, new byte[32]));
        var noSuchProvider = new WindowsKeyProtector("x", provider: new CngProvider("Klarbefund has no such provider"));
        Assert.Null(noSuchProvider.Upgrade(old, new byte[32]));
        var dpapi = new WindowsKeyProtector(allowTpm: false).Protect(new byte[32]);
        Assert.Null(new WindowsKeyProtector().Upgrade(dpapi, new byte[32]));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("schema-less")]
    public void SealNeverDropsTheSealedGraphForAnEmptyOrSchemaLessStore(string kind)
    {
        var dir = TestPaths.CreateTempDir();
        try
        {
            var storePath = Path.Combine(dir, "health.rl");
            var sealedPath = Path.Combine(dir, "health.rl.sealed");
            var keyPath = Path.Combine(dir, "health.key.protected");
            var protector = new WindowsKeyProtector(allowTpm: false);

            using (var store = new HealthStore(storePath))
            {
                store.InitSchema();
                store.SeedKnowledge();
                store.ReceiveReport(FhirParser.LoadBundle(File.ReadAllBytes(TestPaths.GoldenPath)));
            }
            Seal.Close(storePath, sealedPath, keyPath, protector);

            // A late writer made a new health.rl after sealing: nothing in it but what Relate creates.
            if (kind == "empty")
            {
                File.WriteAllBytes(storePath, []);
            }
            else
            {
                using var stray = new HealthStore(storePath);
                stray.InitSchema();
            }
            File.SetLastWriteTimeUtc(sealedPath, DateTime.UtcNow.AddMinutes(-5));
            File.SetLastWriteTimeUtc(storePath, DateTime.UtcNow);
            Assert.False(HealthStore.HoldsHealthGraph(storePath));

            Seal.Open(sealedPath, storePath, keyPath, protector);
            Assert.False(File.Exists(sealedPath));
            using var reopened = new HealthStore(storePath, readOnly: true);
            Assert.Equal(7, reopened.Count("Observation"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void WritersNeverCreateAStoreNextToASealedGraph()
    {
        var dir = TestPaths.CreateTempDir();
        try
        {
            var storePath = Path.Combine(dir, "health.rl");
            File.WriteAllBytes(storePath + HealthStore.SealedSuffix, [1, 2, 3]);

            Assert.Throws<InvalidOperationException>(() => HealthStore.OpenForWriting(storePath));
            Assert.False(File.Exists(storePath));

            // The receiver refuses the import instead of creating an empty graph.
            var core = new ReceiverCore(storePath, "tok", "test");
            var response = core.Respond(new ReceiverRequest(
                "POST", "/v1/record",
                new Dictionary<string, string> { ["authorization"] = "Bearer tok" },
                "127.0.0.1",
                File.ReadAllBytes(TestPaths.GoldenPath)));
            Assert.Equal(500, response.Status);
            Assert.False(File.Exists(storePath));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void SessionSwitchAndSuspendLifecycleSealsAndGuardsResumeWhileLocked()
    {
        var mock = new MockLifecycle();
        using var monitor = new SessionSealMonitor(mock, hookSystemEvents: false);

        monitor.HandleSessionSwitch(SessionSwitchReason.SessionLock);
        Assert.Equal(1, mock.SealedCount);

        monitor.HandlePowerModeChanged(PowerModes.Suspend);
        Assert.Equal(2, mock.SealedCount);

        // Waking while screen is still locked must NOT unseal
        monitor.HandlePowerModeChanged(PowerModes.Resume);
        Assert.Equal(0, mock.UnsealedCount);

        monitor.HandleSessionSwitch(SessionSwitchReason.SessionUnlock);
        Assert.Equal(1, mock.UnsealedCount);
    }

    [Fact]
    public void FirewallRuleTargetsPrivateProfileOnly()
    {
        var args = FirewallHelper.BuildPrivateProfileRuleArguments(8787, @"C:\app\Klarbefund.exe");
        Assert.Contains("profile=private", args);
        Assert.Contains("localport=8787", args);
        Assert.Contains("protocol=TCP", args);
        Assert.DoesNotContain(args, a => a.Contains("public", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ElevatedFirewallCommandReplacesTheRuleOnPrivateOnly()
    {
        var line = FirewallHelper.BuildElevatedRuleCommandLine(8787, @"C:\Program Files\Klarbefund\Klarbefund.exe");
        Assert.NotNull(line);
        Assert.StartsWith("/d /s /c \"\"", line, StringComparison.Ordinal);
        Assert.EndsWith("\"", line, StringComparison.Ordinal);
        var delete = line!.IndexOf("advfirewall firewall delete rule", StringComparison.Ordinal);
        var add = line.IndexOf("advfirewall firewall add rule", StringComparison.Ordinal);
        Assert.True(delete >= 0 && add > delete, line);
        Assert.Contains($"name=\"{FirewallHelper.RuleName}\"", line, StringComparison.Ordinal);
        Assert.Contains(" localport=8787 ", line, StringComparison.Ordinal);
        Assert.Contains(" profile=private ", line, StringComparison.Ordinal);
        Assert.Contains("program=\"C:\\Program Files\\Klarbefund\\Klarbefund.exe\"", line, StringComparison.Ordinal);
        Assert.DoesNotContain("public", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain", line, StringComparison.OrdinalIgnoreCase);

        // A path cmd would expand or split is refused rather than passed through.
        Assert.Null(FirewallHelper.BuildElevatedRuleCommandLine(8787, @"C:\%TEMP%\Klarbefund.exe"));
        Assert.Null(FirewallHelper.BuildElevatedRuleCommandLine(8787, "C:\\a\"b\\Klarbefund.exe"));
        Assert.DoesNotContain("program=", FirewallHelper.BuildElevatedRuleCommandLine(8787)!, StringComparison.Ordinal);
    }

    [Fact]
    public void FirewallRuleListingIsMatchedByPortAndProgram()
    {
        const string exe = @"C:\Program Files\Klarbefund\Klarbefund.exe";
        // netsh's labels are localized; only the values are compared.
        var listing = "\r\nRegelname:            Klarbefund Relate Receiver (Private)\r\n"
            + "Profile:              Privat\r\nLokaler Port:         8787\r\n"
            + $"Programm:             {exe}\r\n";
        Assert.True(FirewallHelper.RuleOutputMatches(listing, 8787, exe));
        Assert.True(FirewallHelper.RuleOutputMatches(listing, 8787, null));
        Assert.False(FirewallHelper.RuleOutputMatches(listing, 878, exe));
        Assert.False(FirewallHelper.RuleOutputMatches(listing, 8788, exe));
        Assert.False(FirewallHelper.RuleOutputMatches(listing, 8787, @"C:\Other\Klarbefund.exe"));
        Assert.False(FirewallHelper.RuleOutputMatches(string.Empty, 8787, null));
    }

    [Fact]
    public void NetworkCategoryIsReadFromPowerShellsEnumName()
    {
        Assert.Equal(NetworkCategory.Public, FirewallHelper.ParseNetworkCategory("Public\r\n"));
        Assert.Equal(NetworkCategory.Private, FirewallHelper.ParseNetworkCategory("\r\n  Private  \r\n"));
        Assert.Equal(NetworkCategory.Domain, FirewallHelper.ParseNetworkCategory("DomainAuthenticated"));
        Assert.Equal(NetworkCategory.Unknown, FirewallHelper.ParseNetworkCategory(string.Empty));
        Assert.Equal(NetworkCategory.Unknown, FirewallHelper.ParseNetworkCategory("Get-NetIPAddress : No matching MSFT_NetIPAddress objects"));
        Assert.Equal(NetworkCategory.Unknown, FirewallHelper.QueryNetworkCategory("not an address"));
    }

    private sealed class MockLifecycle : ISessionSealLifecycle
    {
        public int SealedCount;
        public int UnsealedCount;
        public void SealOnAway() => SealedCount++;
        public void UnsealOnReturn() => UnsealedCount++;
    }
}

public sealed class KestrelReceiverTests
{
    private static async Task<(KestrelReceiverServer Server, ReceiverIdentity Identity, string StorePath, string TempDir, HttpClient Client)> StartTestServerAsync()
    {
        var dir = TestPaths.CreateTempDir();
        var identity = ReceiverIdentity.Ensure(new ProtectedIdentityStorage(Path.Combine(dir, "id"), new WindowsKeyProtector(allowTpm: false)), "127.0.0.1");
        var storePath = Path.Combine(dir, "health.rl");
        var core = new ReceiverCore(storePath, identity.Token, "test-win");
        var server = new KestrelReceiverServer(core, identity);
        await server.StartAsync(IPAddress.Loopback, preferredPort: 0);

        var handler = new HttpClientHandler
        {
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                if (cert is null) return false;
                var fp = Convert.ToHexString(SHA256.HashData(cert.RawData)).ToLowerInvariant();
                return fp == identity.Fingerprint;
            }
        };
        var client = new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{server.Port}") };
        return (server, identity, storePath, dir, client);
    }

    private static async Task<(int Status, Dictionary<string, object?> Json)> CallAsync(
        HttpClient client, HttpMethod method, string path, byte[]? body = null, string? token = null,
        Dictionary<string, string>? headers = null)
    {
        using var req = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            req.Content = new ByteArrayContent(body);
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/fhir+json");
        }
        if (token is not null)
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (headers is not null)
        {
            foreach (var kv in headers)
                req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        }

        using var resp = await client.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        var json = string.IsNullOrWhiteSpace(text) ? [] : JsonHelpers.ParseObject(text);
        return ((int)resp.StatusCode, json);
    }

    [Fact]
    public void RefusalFromHeadAloneMatchesPr40()
    {
        var dir = TestPaths.CreateTempDir();
        try
        {
            var core = new ReceiverCore(Path.Combine(dir, "none.rl"), "secret", "w");
            var ok = new Dictionary<string, string> { ["authorization"] = "Bearer secret" };
            Assert.Null(core.Refusal("POST", "/v1/record", ok, "192.168.1.5"));
            Assert.Null(core.Refusal("GET", "/v1/status", ok, "127.0.0.1"));
            Assert.Equal(401, core.Refusal("POST", "/v1/record", new Dictionary<string, string>(), "192.168.1.5")?.Status);
            Assert.Equal(401, core.Refusal("POST", "/v1/record", new Dictionary<string, string> { ["authorization"] = "Bearer secreT" }, "192.168.1.5")?.Status);
            Assert.Equal(403, core.Refusal("POST", "/v1/record", ok, "8.8.8.8")?.Status);
            Assert.Equal(404, core.Refusal("PUT", "/v1/record", ok, "192.168.1.5")?.Status);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>The phone's side of a sealed transfer (SealedRequest.swift, PinnedReceiverClient.kt) over TLS.</summary>
    [Fact]
    public async Task SealedTransferNeedsNoTokenOnTheWire()
    {
        var (server, identity, _, dir, client) = await StartTestServerAsync();
        try
        {
            await using (server)
            using (client)
            {
                var (sessionStatus, hello) = await CallAsync(client, HttpMethod.Get, SealedExchange.SessionPath);
                Assert.Equal(200, sessionStatus);
                var session = SealedExchange.Decode((string)hello["session"]!)!;

                async Task<(int Status, bool Sealed, byte[] Body)> SendAsync(
                    SealedExchange exchange, HttpMethod method, string path, byte[]? body, string report = "")
                {
                    using var req = new HttpRequestMessage(method, path);
                    if (body is not null)
                        req.Content = new ByteArrayContent(body);
                    req.Headers.TryAddWithoutValidation(SealedExchange.HeaderName, exchange.Header);
                    if (report.Length > 0)
                        req.Headers.TryAddWithoutValidation("X-Klarbefund-Report", report);
                    using var resp = await client.SendAsync(req);
                    return ((int)resp.StatusCode, resp.Headers.Contains(SealedExchange.HeaderName),
                        await resp.Content.ReadAsByteArrayAsync());
                }

                SealedExchange New(string method, string path, string report = "", string? token = null) =>
                    new(token ?? identity.Token, session, RandomNumberGenerator.GetBytes(32), method, path, report);

                var record = New("POST", "/v1/record", "3f2a-report-uuid");
                var sealedBody = record.SealRequest(File.ReadAllBytes(TestPaths.GoldenPath));
                var stored = await SendAsync(record, HttpMethod.Post, "/v1/record", sealedBody, "3f2a-report-uuid");
                Assert.Equal(201, stored.Status);
                Assert.True(stored.Sealed);
                var json = JsonHelpers.ParseObject(Encoding.UTF8.GetString(record.OpenResponse(stored.Body, 201)));
                Assert.Equal(7, Convert.ToInt32(json["stored"]));
                Assert.ThrowsAny<CryptographicException>(() => record.OpenResponse(stored.Body, 200));

                // The same request again, and one whose report was changed on the way.
                Assert.Equal(409, (await SendAsync(record, HttpMethod.Post, "/v1/record", sealedBody, "3f2a-report-uuid")).Status);
                Assert.Equal(401, (await SendAsync(New("POST", "/v1/record", "a"), HttpMethod.Post, "/v1/record", sealedBody, "b")).Status);

                var status = New("GET", "/v1/status");
                var answer = await SendAsync(status, HttpMethod.Get, "/v1/status", null);
                Assert.Equal(200, answer.Status);
                Assert.Contains("\"observations\":7", Encoding.UTF8.GetString(status.OpenResponse(answer.Body, 200)));

                var damaged = New("POST", "/v1/record");
                var changed = damaged.SealRequest("{}"u8.ToArray());
                changed[^1] ^= 1;
                Assert.Equal(400, (await SendAsync(damaged, HttpMethod.Post, "/v1/record", changed)).Status);

                var stranger = New("GET", "/v1/status", token: "another-token");
                Assert.Equal(401, (await SendAsync(stranger, HttpMethod.Get, "/v1/status", null)).Status);
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>A request recorded before the receiver started again is refused.</summary>
    [Fact]
    public void ASessionEndsWithTheReceiver()
    {
        var core = new ReceiverCore(Path.Combine(Path.GetTempPath(), "none.rl"), "t", "w");
        var old = new SealedExchange("t", new byte[32], new byte[32], "GET", "/v1/status", "");
        var headers = new Dictionary<string, string> { ["x-klarbefund-seal"] = old.Header };
        Assert.Equal(409, core.Refusal("GET", "/v1/status", headers, "192.168.1.5")?.Status);
        Assert.Null(core.Refusal("GET", "/v1/session", new Dictionary<string, string>(), "192.168.1.5"));
        Assert.Equal(403, core.Refusal("GET", "/v1/session", new Dictionary<string, string>(), "8.8.8.8")?.Status);
    }

    /// <summary>The same bytes as the independent Python implementation (scripts/make_seal_vectors.py).</summary>
    [Fact]
    public void SealedExchangeMatchesTheVectors()
    {
        static byte[] Bytes(string text)
        {
            var base64 = text.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(base64 + new string('=', (4 - base64.Length % 4) % 4));
        }

        using var doc = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "fixtures", "seal", "vectors.json")));
        Assert.Equal(3, doc.RootElement.GetArrayLength());
        foreach (var v in doc.RootElement.EnumerateArray())
        {
            string Text(string name) => v.GetProperty(name).GetString()!;
            var session = SealedExchange.Decode(Text("session"))!;
            var phone = new SealedExchange(
                Text("token"), session, SealedExchange.Decode(Text("salt"))!, Text("method"), Text("path"), Text("report"));
            Assert.Equal(Text("header"), phone.Header);
            Assert.Equal(
                SealedExchange.Refusal.None,
                SealedExchange.Check(Text("token"), session, Text("header"), Text("method"), Text("path"), Text("report"), out var receiver));
            if (Text("body").Length > 0)
                Assert.Equal(Text("body"), Encoding.UTF8.GetString(receiver!.OpenRequest(Bytes(Text("sealedBody")))));
            Assert.Equal(
                Text("reply"),
                Encoding.UTF8.GetString(phone.OpenResponse(Bytes(Text("sealedReply")), v.GetProperty("status").GetInt32())));
        }
    }

    [Fact]
    public async Task PinnedTlsRejectsMismatchedFingerprint()
    {
        var (server, identity, _, dir, client) = await StartTestServerAsync();
        try
        {
            await using (server)
            using (client)
            {
                using var badHandler = new HttpClientHandler
                {
                    UseProxy = false,
                    ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
                        cert is not null && Convert.ToHexString(SHA256.HashData(cert.RawData)).ToLowerInvariant() == new string('0', 64)
                };
                using var badClient = new HttpClient(badHandler) { BaseAddress = new Uri($"https://127.0.0.1:{server.Port}") };
                await Assert.ThrowsAsync<HttpRequestException>(() => badClient.GetAsync("/v1/status"));

                var (status, _) = await CallAsync(client, HttpMethod.Get, "/v1/status", token: identity.Token);
                Assert.Equal(200, status);
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task StatusAndRecordAndWearablesAndErrorResponses()
    {
        var (server, identity, storePath, dir, client) = await StartTestServerAsync();
        try
        {
            await using (server)
            using (client)
            {
                Assert.Equal(401, (await CallAsync(client, HttpMethod.Get, "/v1/status")).Status);
                Assert.Equal(401, (await CallAsync(client, HttpMethod.Get, "/v1/status", token: "wrong")).Status);

                var (stOk, stBody) = await CallAsync(client, HttpMethod.Get, "/v1/status", token: identity.Token);
                Assert.Equal(200, stOk);
                Assert.Equal("test-win", stBody["name"]);
                Assert.Equal(0L, stBody["observations"]);
                Assert.False(File.Exists(storePath));

                var golden = await File.ReadAllBytesAsync(TestPaths.GoldenPath);
                var hdrs = new Dictionary<string, string> { ["X-Klarbefund-Report"] = "3f2a-report-uuid" };
                var (rSt, rBody) = await CallAsync(client, HttpMethod.Post, "/v1/record", golden, identity.Token, hdrs);
                Assert.Equal(201, rSt);
                Assert.Equal(7L, rBody["stored"]);
                Assert.Equal(6L, rBody["hubReady"]);
                Assert.Single(rBody.GetObjects("skipped"));

                // Re-send replaces rather than duplicating
                var (_, r2Body) = await CallAsync(client, HttpMethod.Post, "/v1/record", golden, identity.Token, hdrs);
                Assert.Equal(7L, r2Body["stored"]);

                var wear = await File.ReadAllBytesAsync(TestPaths.WearablesPath);
                var (wSt, wBody) = await CallAsync(client, HttpMethod.Post, "/v1/wearables", wear, identity.Token);
                Assert.Equal(201, wSt);
                Assert.Equal(16L, wBody["stored"]);
                Assert.Empty(wBody.GetObjects("skipped"));

                var (_, finalStatus) = await CallAsync(client, HttpMethod.Get, "/v1/status", token: identity.Token);
                Assert.Equal(23L, finalStatus["observations"]);

                // Non-bundle, non-JSON, empty, unknown route
                Assert.Equal(400, (await CallAsync(client, HttpMethod.Post, "/v1/record", Encoding.UTF8.GetBytes("""{"resourceType":"Patient"}"""), identity.Token)).Status);
                Assert.Equal(400, (await CallAsync(client, HttpMethod.Post, "/v1/record", Encoding.UTF8.GetBytes("nope"), identity.Token)).Status);
                Assert.Equal(400, (await CallAsync(client, HttpMethod.Post, "/v1/record", [], identity.Token)).Status);
                Assert.Equal(404, (await CallAsync(client, HttpMethod.Get, "/v2/anything", token: identity.Token)).Status);
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task LargeBodyWithoutTokenRefusedFromHeadAndConcurrentAndStalledAndPerIpCaps()
    {
        var (server, identity, _, dir, client) = await StartTestServerAsync();
        try
        {
            await using (server)
            using (client)
            {
                // 4 MB unauthorized POST returns 401 cleanly and keeps server responsive
                var big = new byte[4 * 1024 * 1024];
                Array.Fill(big, (byte)'{');
                Assert.Equal(401, (await CallAsync(client, HttpMethod.Post, "/v1/record", big)).Status);
                Assert.Equal(401, (await CallAsync(client, HttpMethod.Post, "/v1/record", big, token: "wrong")).Status);
                Assert.Equal(200, (await CallAsync(client, HttpMethod.Get, "/v1/status", token: identity.Token)).Status);

                // > 10 MiB authorized payload is rejected with 413
                var overCap = new byte[ReceiverCore.MaxBodyBytes + 64];
                Array.Fill(overCap, (byte)'{');
                Assert.Equal(413, (await CallAsync(client, HttpMethod.Post, "/v1/record", overCap, token: identity.Token)).Status);
                Assert.Equal(200, (await CallAsync(client, HttpMethod.Get, "/v1/status", token: identity.Token)).Status);

                // Stalled raw TCP client (never sends TLS hello) does not block valid requests
                using var stalled = new TcpClient();
                await stalled.ConnectAsync(IPAddress.Loopback, server.Port);
                Assert.Equal(200, (await CallAsync(client, HttpMethod.Get, "/v1/status", token: identity.Token)).Status);
                stalled.Close();
                await Task.Delay(150);

                // Concurrent sends serialize cleanly
                var golden = await File.ReadAllBytesAsync(TestPaths.GoldenPath);
                var wear = await File.ReadAllBytesAsync(TestPaths.WearablesPath);
                var tasks = new List<Task<(int Status, Dictionary<string, object?> Json)>>();
                for (var i = 0; i < 3; i++)
                    tasks.Add(CallAsync(client, HttpMethod.Post, "/v1/record", golden, identity.Token, new() { ["X-Klarbefund-Report"] = $"r{i}" }));
                tasks.Add(CallAsync(client, HttpMethod.Post, "/v1/wearables", wear, identity.Token));
                tasks.Add(CallAsync(client, HttpMethod.Get, "/v1/status", token: identity.Token));
                var results = await Task.WhenAll(tasks);
                Assert.All(results, r => Assert.True(r.Status is 200 or 201));

                // Close idle keep-alive sockets on HttpClient before counting raw per-IP sockets
                client.Dispose();
                await Task.Delay(200);

                // Per-address connection limit (8) aborts connection #9
                var held = new List<Socket>();
                try
                {
                    for (var i = 0; i < server.Limit.PerAddress; i++)
                    {
                        var sock = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                        await sock.ConnectAsync(IPAddress.Loopback, server.Port);
                        held.Add(sock);
                    }
                    await Task.Delay(200);

                    using var extra = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    extra.ReceiveTimeout = 2000;
                    await extra.ConnectAsync(IPAddress.Loopback, server.Port);
                    var probe = new byte[1];
                    int read;
                    try
                    {
                        read = extra.Receive(probe);
                    }
                    catch (SocketException)
                    {
                        read = 0;
                    }
                    Assert.Equal(0, read);
                }
                finally
                {
                    foreach (var s in held) s.Dispose();
                }

                await Task.Delay(200);
                using var recoveryClient = new HttpClient(new HttpClientHandler
                {
                    UseProxy = false,
                    ServerCertificateCustomValidationCallback = (_, _, _, _) => true
                })
                {
                    BaseAddress = new Uri($"https://127.0.0.1:{server.Port}")
                };
                var (_, recovered) = await CallAsync(
                    recoveryClient,
                    HttpMethod.Get,
                    "/v1/status",
                    token: identity.Token);
                Assert.Equal("test-win", recovered["name"]);
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}
