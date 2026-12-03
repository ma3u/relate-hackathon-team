#nullable enable

using Klarbefund.Windows.AppCore;
using Xunit;

namespace Klarbefund.Windows.Tests;

/// <summary>
/// MSIX paths that can be checked without a package: the stable command AI clients get, and the
/// one-time move of a graph an earlier build left in the package's private AppData copy.
/// </summary>
public sealed class PackagedPathsTests
{
    [Fact]
    public void AiClientsGetTheExecutionAliasWhenPackaged()
    {
        const string bundled = @"C:\Program Files\WindowsApps\klarbefund.klarbefund_1.0.1.0_x64__abc\klarbefund-mcp.exe";
        const string local = @"C:\Users\test\AppData\Local";
        var alias = Path.Combine(local, "Microsoft", "WindowsApps", "klarbefund-mcp.exe");

        Assert.Equal(alias, AiClientsSetup.McpLaunchPath("klarbefund.klarbefund_abc", bundled, local, p => p == alias));
        // The alias turned off in Settings, or no package identity: the executable itself.
        Assert.Equal(bundled, AiClientsSetup.McpLaunchPath("klarbefund.klarbefund_abc", bundled, local, _ => false));
        Assert.Equal(bundled, AiClientsSetup.McpLaunchPath(null, bundled, local, _ => true));

        // Unpackaged (this test run): configs point at the real executable, as before.
        Assert.Null(AppPaths.CurrentPackageFamilyName());
        Assert.Equal(AiClientsSetup.ResolveMcpExePath(), AiClientsSetup.ResolveMcpLaunchPath());

        var merged = AiClientsSetup.MergeClaudeConfigJson("""{"mcpServers":{}}""", alias);
        Assert.Contains("WindowsApps", merged, StringComparison.Ordinal);
        Assert.DoesNotContain("_1.0.1.0_", merged, StringComparison.Ordinal);
    }

    [Fact]
    public void AGraphFromThePackagesPrivateAppDataIsAdoptedOnce()
    {
        var dir = FixtureHelper.CreateTempDir();
        try
        {
            var virtualized = AppPaths.VirtualizedBaseDirectory(Path.Combine(dir, "Local"), "klarbefund.klarbefund_abc");
            Assert.EndsWith(Path.Combine("Packages", "klarbefund.klarbefund_abc", "LocalCache", "Local", "Klarbefund", "HealthGraph"),
                virtualized, StringComparison.Ordinal);
            var real = Path.Combine(dir, "Local", "Klarbefund", "HealthGraph");

            Directory.CreateDirectory(Path.Combine(virtualized, "pairing"));
            File.WriteAllBytes(Path.Combine(virtualized, "health.rl.sealed"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(virtualized, "health.key.protected"), [4, 5]);
            File.WriteAllBytes(Path.Combine(virtualized, "pairing", "token.enc"), [6]);

            Assert.True(AppPaths.AdoptVirtualizedGraph(virtualized, real));
            Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(real, "health.rl.sealed")));
            Assert.Equal([4, 5], File.ReadAllBytes(Path.Combine(real, "health.key.protected")));
            Assert.True(File.Exists(Path.Combine(real, "pairing", "token.enc")));
            Assert.False(Directory.Exists(virtualized));

            // A real graph is never overwritten by an older private copy.
            Directory.CreateDirectory(virtualized);
            File.WriteAllBytes(Path.Combine(virtualized, "health.rl.sealed"), [9]);
            Assert.False(AppPaths.AdoptVirtualizedGraph(virtualized, real));
            Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(real, "health.rl.sealed")));
        }
        finally
        {
            AppPaths.TryDeleteDirectory(dir);
        }
    }
}
