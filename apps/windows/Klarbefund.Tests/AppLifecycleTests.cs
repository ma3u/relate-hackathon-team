#nullable enable

using System.Net;
using Klarbefund.Windows.AppCore;
using Klarbefund.Windows.HealthGraph;
using Klarbefund.Windows.HealthGraphReceiver;
using Xunit;

namespace Klarbefund.Windows.Tests;

/// <summary>
/// The graph is plaintext only while Klarbefund is open: a failed start, a lock and a close seal it,
/// queued AI answers are stored before the inbox goes, and no writer recreates health.rl once sealed.
/// Synthetic fixtures only.
/// </summary>
public sealed class AppLifecycleTests
{
    private static AppController NewController(AppPaths paths, IPAddress? bind = null) =>
        new(
            paths,
            new WindowsKeyProtector(allowTpm: false),
            new StubUnlockGate(hardwareSupported: true, shouldSucceed: true),
            new AppControllerOptions(
                AllowTpm: false,
                HookSystemEvents: false,
                EnableFirewallRule: false,
                PreferredPort: 0,
                BindAddress: bind ?? IPAddress.Loopback,
                AutoPollInbox: false));

    /// <summary>A plaintext store with one synthetic report, as a phone import would leave it.</summary>
    private static void SeedStore(AppPaths paths)
    {
        Directory.CreateDirectory(paths.BaseDirectory);
        using var store = new HealthStore(paths.StorePath);
        store.InitSchema();
        store.SeedKnowledge();
        store.ReceiveReport(FhirParser.LoadBundle(File.ReadAllBytes(FixtureHelper.GoldenBundlePath)));
    }

    private static long Count(string storePath, string cypher)
    {
        using var store = new HealthStore(storePath, readOnly: true);
        var rows = store.QueryObjects(cypher);
        return rows.Count > 0 ? rows[0].GetLong("n") ?? 0 : 0;
    }

    [Fact]
    public async Task AFailedStartSealsTheGraphItOpened()
    {
        var dir = FixtureHelper.CreateTempDir();
        try
        {
            var paths = new AppPaths(dir);
            SeedStore(paths);
            using (var first = NewController(paths))
            {
                Assert.True(await first.UnlockAndStartAsync());
                await first.LockByUserAsync();
            }
            Assert.True(File.Exists(paths.SealedPath));
            Assert.False(File.Exists(paths.StorePath));

            // TEST-NET-1 is never a local address: the receiver cannot bind after Seal.Open decrypted.
            using (var failing = NewController(paths, IPAddress.Parse("192.0.2.1")))
            {
                Assert.False(await failing.UnlockAndStartAsync());
                Assert.False(failing.IsUnlocked);
                Assert.NotNull(failing.Problem);
                Assert.False(File.Exists(paths.StorePath), "a failed start left plaintext health.rl");
                Assert.True(File.Exists(paths.SealedPath));
                Assert.False(Directory.Exists(paths.SnapshotDirectory));
            }

            using var again = NewController(paths);
            Assert.True(await again.UnlockAndStartAsync());
            Assert.Equal(7, Count(paths.StorePath, "MATCH (o:Observation) RETURN count(o) AS n"));
        }
        finally
        {
            AppPaths.TryDeleteDirectory(dir);
        }
    }

    [Fact]
    public async Task LockingStoresQueuedAiAnswersBeforeClearingTheInbox()
    {
        var dir = FixtureHelper.CreateTempDir();
        try
        {
            var paths = new AppPaths(dir);
            SeedStore(paths);
            using var controller = NewController(paths);
            Assert.True(await controller.UnlockAndStartAsync());

            // What klarbefund-mcp's save_anamnesis_answers queues; the 3 s tick is off in this test.
            AnamnesisInbox.SubmitAnamnesis(
                paths.InboxDirectory,
                new Dictionary<string, object?> { ["smoking"] = "never" },
                source: "lifecycle-test");

            await controller.LockByUserAsync();
            Assert.False(Directory.Exists(paths.InboxDirectory));
            Assert.False(File.Exists(paths.StorePath));

            Assert.True(await controller.UnlockAndStartAsync());
            Assert.True(Count(paths.StorePath, "MATCH (a:Answer) WHERE a.linkId = 'smoking' RETURN count(a) AS n") >= 1,
                "the queued answer was lost on lock");
        }
        finally
        {
            AppPaths.TryDeleteDirectory(dir);
        }
    }

    [Fact]
    public async Task WritersNeverRecreateTheStoreAfterSealing()
    {
        var dir = FixtureHelper.CreateTempDir();
        try
        {
            var paths = new AppPaths(dir);
            SeedStore(paths);
            using var controller = NewController(paths);
            Assert.True(await controller.UnlockAndStartAsync());

            controller.SealNow();
            Assert.False(controller.IsUnlocked);
            Assert.True(File.Exists(paths.SealedPath));

            // Every writer the app has, after sealing: none may leave an empty health.rl behind.
            Directory.CreateDirectory(paths.InboxDirectory);
            AnamnesisInbox.SubmitAnamnesis(paths.InboxDirectory, new Dictionary<string, object?> { ["smoking"] = "never" });
            Assert.Equal(0, controller.ApplyInboxNow().Applied);
            Assert.Equal(false, controller.StoreAnamnesisFromUi(new Dictionary<string, object?> { ["smoking"] = "former" })["ok"]);
            Assert.Equal(false, controller.StoreProtocolFromView("phq-2", new Dictionary<string, object?>
            {
                ["phq2-1"] = new Dictionary<string, object?> { ["codes"] = new[] { "0" } },
            })["ok"]);
            Assert.False(File.Exists(paths.StorePath));

            // Sealing twice is harmless, and the sealed graph opens with its report.
            controller.SealNow();
            Assert.True(await controller.UnlockAndStartAsync());
            Assert.Equal(7, Count(paths.StorePath, "MATCH (o:Observation) RETURN count(o) AS n"));
        }
        finally
        {
            AppPaths.TryDeleteDirectory(dir);
        }
    }
}
