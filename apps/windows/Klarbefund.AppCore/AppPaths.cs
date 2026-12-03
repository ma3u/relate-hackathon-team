#nullable enable

namespace Klarbefund.Windows.AppCore;

/// <summary>
/// Resolves all storage locations inside the user's sandboxed local application folder.
/// Plaintext <c>health.rl</c>, read-only snapshot, and temporary WebView2 assets live only
/// while unlocked and are removed immediately on lock, sleep, or exit.
/// The default folder, <c>%LOCALAPPDATA%\Klarbefund\HealthGraph</c>, is the real one the unpackaged
/// <c>klarbefund-mcp.exe</c> reads too: the MSIX manifest turns AppData write virtualization off for it.
/// </summary>
public sealed class AppPaths
{
    public const string FolderName = "Klarbefund";
    public const string GraphFolderName = "HealthGraph";

    public string BaseDirectory { get; }

    /// <summary>The default location, not one a test or <c>--data-dir</c> chose.</summary>
    public bool IsDefaultLocation { get; }
    public string StorePath => Path.Combine(BaseDirectory, "health.rl");
    public string SealedPath => Path.Combine(BaseDirectory, "health.rl.sealed");
    public string WrappedKeyPath => Path.Combine(BaseDirectory, "health.key.protected");
    public string PairingDirectory => Path.Combine(BaseDirectory, "pairing");
    public string SnapshotDirectory => Path.Combine(BaseDirectory, "Snapshot");
    public string SnapshotStorePath => Path.Combine(SnapshotDirectory, "health.rl");
    public string HeartbeatPath => Path.Combine(SnapshotDirectory, "open");
    public string InboxDirectory => Path.Combine(BaseDirectory, "Inbox");
    public string Graph3DStagingDirectory => Path.Combine(BaseDirectory, "Graph3D");
    public string WebView2UserDataDirectory => Path.Combine(BaseDirectory, "WebView2Cache");

    public AppPaths(string? rootDirectory = null)
    {
        var baseDir = rootDirectory
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                FolderName,
                GraphFolderName);
        BaseDirectory = Path.GetFullPath(baseDir);
        IsDefaultLocation = rootDirectory is null;
    }

    /// <summary>The package family name when this process runs with MSIX package identity, else null.</summary>
    public static string? CurrentPackageFamilyName()
    {
        try
        {
            return global::Windows.ApplicationModel.Package.Current.Id.FamilyName;
        }
        catch
        {
            return null; // Unpackaged (tests, klarbefund-mcp started by path): no identity.
        }
    }

    /// <summary>
    /// Where an earlier MSIX build, with AppData write virtualization still on, really wrote
    /// <c>%LOCALAPPDATA%\Klarbefund\HealthGraph</c>: the package's private copy of AppData.
    /// </summary>
    public static string VirtualizedBaseDirectory(string localAppData, string packageFamilyName) =>
        Path.Combine(localAppData, "Packages", packageFamilyName, "LocalCache", "Local", FolderName, GraphFolderName);

    /// <summary>
    /// Moves a graph an earlier build left in the package's private AppData copy to the real folder,
    /// once, and only when the real folder holds no graph of its own (sealed, plaintext or its key).
    /// Returns whether anything moved. Best-effort: a failure leaves both folders as they were found
    /// as far as File.Move allows, and the app opens whatever the real folder holds.
    /// </summary>
    public static bool AdoptVirtualizedGraph(string virtualizedDirectory, string baseDirectory)
    {
        static bool HoldsGraph(string dir) =>
            File.Exists(Path.Combine(dir, "health.rl.sealed"))
            || File.Exists(Path.Combine(dir, "health.rl"))
            || File.Exists(Path.Combine(dir, "health.key.protected"));

        try
        {
            var from = Path.GetFullPath(virtualizedDirectory);
            var to = Path.GetFullPath(baseDirectory);
            if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(from)
                || !HoldsGraph(from) || HoldsGraph(to))
                return false;

            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (!File.Exists(target))
                    File.Move(file, target);
            }
            TryDeleteDirectory(from);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>For the packaged app at its default location: adopt a graph an earlier build virtualized.</summary>
    public void AdoptVirtualizedGraphIfPackaged()
    {
        if (!IsDefaultLocation || CurrentPackageFamilyName() is not { } family)
            return;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        AdoptVirtualizedGraph(VirtualizedBaseDirectory(local, family), BaseDirectory);
    }

    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort cleanup when an auxiliary handle is shutting down.
        }
    }
}
