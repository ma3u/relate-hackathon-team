#nullable enable

namespace Klarbefund.Windows.AppCore;

/// <summary>
/// Resolves all storage locations inside the user's sandboxed local application folder.
/// Plaintext <c>health.rl</c>, read-only snapshot, and temporary WebView2 assets live only
/// while unlocked and are removed immediately on lock, sleep, or exit.
/// </summary>
public sealed class AppPaths
{
    public string BaseDirectory { get; }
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
                "Klarbefund",
                "HealthGraph");
        BaseDirectory = Path.GetFullPath(baseDir);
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
