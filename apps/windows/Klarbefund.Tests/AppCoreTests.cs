#nullable enable

using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Klarbefund.Windows.AppCore;
using Klarbefund.Windows.HealthGraph;
using Klarbefund.Windows.HealthGraphReceiver;
using Xunit;
using Xunit.Abstractions;

namespace Klarbefund.Windows.Tests;

internal static class FixtureHelper
{
    public static string RepoRoot { get; } = FindRepoRoot();
    public static string GoldenBundlePath => Path.Combine(RepoRoot, "fixtures", "fhir", "2026-09-04-praxis-muster.json");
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
        var path = Path.Combine(Path.GetTempPath(), "klarbefund-app-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    public static Dictionary<string, string> ParseQueryParams(string uriString)
    {
        var uri = new Uri(uriString);
        var q = uri.Query.TrimStart('?');
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = part.IndexOf('=');
            if (idx < 0) continue;
            dict[Uri.UnescapeDataString(part[..idx])] = Uri.UnescapeDataString(part[(idx + 1)..]);
        }
        return dict;
    }
}

internal sealed class StubUnlockGate(bool hardwareSupported, bool shouldSucceed) : IUserUnlockGate
{
    public int VerifyCalls { get; private set; }
    public bool HardwareSupported { get; set; } = hardwareSupported;
    public bool ShouldSucceed { get; set; } = shouldSucceed;

    public Task<bool> IsHardwareSupportedAsync(CancellationToken ct = default) =>
        Task.FromResult(HardwareSupported);

    public Task<UnlockAttemptResult> VerifyUnlockAsync(string reason, CancellationToken ct = default)
    {
        VerifyCalls++;
        return Task.FromResult(ShouldSucceed
            ? new UnlockAttemptResult(true, HardwareSupported, $"Unlocked ({reason})")
            : new UnlockAttemptResult(false, HardwareSupported, "Windows Hello verification declined"));
    }
}

public sealed class AppCoreTests(ITestOutputHelper output)
{
    [Fact]
    public async Task WindowsHelloGateReportsHostSupportAndEnforcesDeclinedUnlock()
    {
        var realGate = new WindowsHelloUnlockGate();
        var supported = await realGate.IsHardwareSupportedAsync();
        output.WriteLine($"Host KeyCredentialManager.IsSupportedAsync() = {supported}");

        var dir = FixtureHelper.CreateTempDir();
        try
        {
            var paths = new AppPaths(dir);
            var deniedGate = new StubUnlockGate(hardwareSupported: true, shouldSucceed: false);
            using var controller = new AppController(
                paths,
                new WindowsKeyProtector(allowTpm: false),
                deniedGate,
                new AppControllerOptions(
                    AllowTpm: false,
                    HookSystemEvents: false,
                    EnableFirewallRule: false,
                    PreferredPort: 0,
                    BindAddress: IPAddress.Loopback));

            var unlocked = await controller.UnlockAndStartAsync("test unlock");
            Assert.False(unlocked);
            Assert.False(controller.IsUnlocked);
            Assert.Equal(1, deniedGate.VerifyCalls);
            Assert.False(File.Exists(paths.StorePath));
            Assert.Null(controller.Link);
            Assert.Null(controller.QrPngBytes);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task EndToEndPairingOffline3DViewProtocolSaveAndLockSealCycle()
    {
        var dir = FixtureHelper.CreateTempDir();
        try
        {
            var paths = new AppPaths(dir);
            var gate = new StubUnlockGate(hardwareSupported: true, shouldSucceed: true);
            var options = new AppControllerOptions(
                AllowTpm: false,
                HookSystemEvents: false,
                EnableFirewallRule: false,
                PreferredPort: 0,
                BindAddress: IPAddress.Loopback);

            using var controller = new AppController(
                paths,
                new WindowsKeyProtector(allowTpm: false),
                gate,
                options);

            Assert.True(await controller.UnlockAndStartAsync());
            Assert.True(controller.IsUnlocked);
            Assert.NotNull(controller.Link);
            Assert.NotNull(controller.QrPngBytes);
            Assert.Equal([0x89, 0x50, 0x4E, 0x47], controller.QrPngBytes![..4]);
            Assert.True(File.Exists(paths.SnapshotStorePath));
            Assert.True(File.Exists(paths.HeartbeatPath));

            var query = FixtureHelper.ParseQueryParams(controller.Link!);
            var url = query["url"];
            var token = query["token"];
            var fp = query["fp"];
            var initialFp = fp;

            using (var handler = new HttpClientHandler
                   {
                       UseProxy = false,
                       ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
                           cert is not null &&
                           Convert.ToHexString(SHA256.HashData(cert.RawData)).ToLowerInvariant() == fp,
                   })
            using (var client = new HttpClient(handler) { BaseAddress = new Uri(url) })
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

                var goldenBytes = await File.ReadAllBytesAsync(FixtureHelper.GoldenBundlePath);
                using var recReq = new HttpRequestMessage(HttpMethod.Post, "/v1/record")
                {
                    Content = new ByteArrayContent(goldenBytes),
                };
                recReq.Content.Headers.ContentType = new MediaTypeHeaderValue("application/fhir+json");
                using var recResp = await client.SendAsync(recReq);
                Assert.Equal(HttpStatusCode.Created, recResp.StatusCode);

                var wearBytes = await File.ReadAllBytesAsync(FixtureHelper.WearablesPath);
                using var wearReq = new HttpRequestMessage(HttpMethod.Post, "/v1/wearables")
                {
                    Content = new ByteArrayContent(wearBytes),
                };
                wearReq.Content.Headers.ContentType = new MediaTypeHeaderValue("application/fhir+json");
                using var wearResp = await client.SendAsync(wearReq);
                Assert.Equal(HttpStatusCode.Created, wearResp.StatusCode);
            }

            await controller.RefreshSnapshotAndCountsAsync();
            Assert.Equal(1, controller.Counts.Reports);
            Assert.Equal(7, controller.Counts.Values);
            Assert.Equal(16, controller.Counts.Weeks);
            Assert.True(controller.Counts.Codes > 0);
            Assert.True(controller.Counts.Ranges > 0);
            Assert.True(controller.Counts.HasData);

            // Stage offline WebView2 3D folder in German and inspect strict offline invariants
            var stagingDir = controller.StageOfflineGraph3DDirectory("de");
            var indexHtml = await File.ReadAllTextAsync(Path.Combine(stagingDir, "index.html"));
            var jsBytes = await File.ReadAllBytesAsync(Path.Combine(stagingDir, "3d-force-graph.min.js"));
            Assert.True(jsBytes.Length > 100_000);
            Assert.DoesNotContain("cdn.jsdelivr.net", indexHtml, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("connect-src 'none'", indexHtml, StringComparison.Ordinal);
            Assert.Contains("window.webkit.messageHandlers.klarbefund", indexHtml, StringComparison.Ordinal);
            Assert.Contains("3d-force-graph.min.js", indexHtml, StringComparison.Ordinal);
            Assert.Contains("\"lang\":\"de\"", indexHtml, StringComparison.Ordinal);

            // Save PHQ-2 protocol answers from the 3D view bridge
            var saveResult = controller.StoreProtocolFromView("phq-2", new Dictionary<string, object?>
            {
                ["phq2-1"] = new Dictionary<string, object?> { ["codes"] = new[] { "2" } },
                ["phq2-2"] = new Dictionary<string, object?> { ["codes"] = new[] { "1" } },
            });
            Assert.Equal(true, saveResult["ok"]);

            // PairAgain rotates TLS cert + token cleanly while preserving graph
            await controller.PairAgainAsync();
            Assert.NotNull(controller.Link);
            var rotatedFp = FixtureHelper.ParseQueryParams(controller.Link!)["fp"];
            Assert.NotEqual(initialFp, rotatedFp);
            Assert.False(controller.PairingOnOldCurve);

            // Lock & seal wipes plaintext, snapshot, staged HTML, clears state, and seals to health.rl.sealed
            await controller.LockByUserAsync();
            Assert.False(controller.IsUnlocked);
            Assert.Null(controller.Link);
            Assert.Null(controller.QrPngBytes);
            Assert.Equal(0, controller.Counts.Values);
            Assert.False(File.Exists(paths.StorePath));
            Assert.True(File.Exists(paths.SealedPath));
            Assert.False(Directory.Exists(paths.SnapshotDirectory));
            Assert.False(Directory.Exists(paths.Graph3DStagingDirectory));

            // Unlock again -> unseals graph and preserves previous lab/wearable/protocol counts
            Assert.True(await controller.UnlockAndStartAsync());
            Assert.True(controller.IsUnlocked);
            Assert.Equal(1, controller.Counts.Reports);
            Assert.Equal(7, controller.Counts.Values);
            Assert.Equal(16, controller.Counts.Weeks);
            Assert.True(File.Exists(paths.StorePath));
            Assert.False(File.Exists(paths.SealedPath));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void WebView2FilterAllowsOnlyLocalOfflineBundleAndHttpsBrowserLinks()
    {
        Assert.True(Graph3DOfflinePage.IsAllowedWebViewRequest("https://klarbefund.local/index.html"));
        Assert.True(Graph3DOfflinePage.IsAllowedWebViewRequest("https://klarbefund.local/3d-force-graph.min.js"));
        Assert.True(Graph3DOfflinePage.IsAllowedWebViewRequest("about:blank"));
        Assert.True(Graph3DOfflinePage.IsAllowedWebViewRequest("data:image/png;base64,iVBOR=="));
        Assert.True(Graph3DOfflinePage.IsAllowedWebViewRequest("blob:https://klarbefund.local/123"));

        Assert.False(Graph3DOfflinePage.IsAllowedWebViewRequest("https://cdn.jsdelivr.net/npm/3d-force-graph@1.80.1/dist/3d-force-graph.min.js"));
        Assert.False(Graph3DOfflinePage.IsAllowedWebViewRequest("https://pubmed.ncbi.nlm.nih.gov/14583691/"));
        Assert.False(Graph3DOfflinePage.IsAllowedWebViewRequest("http://klarbefund.local/index.html"));
        Assert.False(Graph3DOfflinePage.IsAllowedWebViewRequest("file:///C:/Windows/System32/drivers/etc/hosts"));
        Assert.False(Graph3DOfflinePage.IsAllowedWebViewRequest("javascript:alert(1)"));

        Assert.True(Graph3DOfflinePage.IsSafeExternalHttpsUri("https://pubmed.ncbi.nlm.nih.gov/14583691/", out var pubmed));
        Assert.Equal("pubmed.ncbi.nlm.nih.gov", pubmed!.Host);
        Assert.False(Graph3DOfflinePage.IsSafeExternalHttpsUri("http://example.com/", out _));
        Assert.False(Graph3DOfflinePage.IsSafeExternalHttpsUri("https://klarbefund.local/index.html", out _));
        Assert.False(Graph3DOfflinePage.IsSafeExternalHttpsUri("file:///C:/temp/a.pdf", out _));
    }

    [Fact]
    public void LocalizationSupportsEnglishAndGermanCopy()
    {
        Assert.Equal("Klarbefund for Windows", Strings.T("Klarbefund for Windows", "en"));
        Assert.Equal("Klarbefund für Windows", Strings.T("Klarbefund for Windows", "de"));
        Assert.Equal("3D-Ansicht öffnen", Strings.T("Open 3D view", "de"));
        Assert.Equal("Mit Windows Hello entsperren", Strings.T("Unlock with Windows Hello", "de"));
        foreach (var key in new[]
                 {
                     "Allow on private networks…",
                     "No firewall rule added: Windows asked for permission and it was declined.",
                     "This network is Public",
                     "No firewall rule yet: your phone may not reach this PC (TCP {0})",
                     "Private Wi-Fi firewall rule could not be added ({0})",
                 })
        {
            Assert.NotEqual(key, Strings.T(key, "de"));
        }
    }
}
