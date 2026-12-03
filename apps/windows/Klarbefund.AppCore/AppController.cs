#nullable enable

using System.Globalization;
using System.Net;
using Klarbefund.Windows.HealthGraph;
using Klarbefund.Windows.HealthGraphReceiver;

namespace Klarbefund.Windows.AppCore;

public sealed record AppControllerOptions(
    bool AllowTpm = true,
    string TpmKeyName = "Klarbefund-HealthGraph-TPM-v1",
    bool HookSystemEvents = true,
    bool EnableFirewallRule = true,
    int PreferredPort = 8787,
    IPAddress? BindAddress = null,
    bool AutoPollInbox = true);

/// <summary>
/// Platform-agnostic Windows app coordinator powering the 3-step WinUI shell:
/// Windows Hello unlock gate, AES-256-GCM sealing/unsealing, Kestrel LAN HTTPS receiver,
/// QR code generation, Private-profile firewall setup, read-only snapshot refresh + heartbeat,
/// 3D offline page preparation, and lock/sleep lifecycle handling.
/// </summary>
public sealed class AppController : ISessionSealLifecycle, IDisposable
{
    private readonly AppPaths _paths;
    private readonly IKeyProtector _protector;
    private readonly IUserUnlockGate _unlockGate;
    private readonly AppControllerOptions _options;
    private readonly object _lifecycleSync = new();
    private readonly object _snapshotSync = new();

    private KestrelReceiverServer? _server;
    private SessionSealMonitor? _sessionMonitor;
    private CancellationTokenSource? _refreshCts;
    private Timer? _heartbeatTimer;
    private AppLanguageChoice _languageChoice = AppLanguageChoice.Auto;
    private bool _started;
    private bool _lockedByUser = true;
    private bool _disposed;

    public AppPaths Paths => _paths;
    public IKeyProtector KeyProtector => _protector;

    public bool IsUnlocked { get; private set; }
    public string LanguageCode => Strings.ResolveLanguageCode(_languageChoice);
    public AppLanguageChoice LanguageChoice
    {
        get => _languageChoice;
        set
        {
            if (_languageChoice == value) return;
            _languageChoice = value;
            if (IsUnlocked)
                ScheduleRefresh(TimeSpan.Zero);
            else
                NotifyChanged();
        }
    }

    public string? Link { get; private set; }
    public byte[]? QrPngBytes { get; private set; }
    public string Address { get; private set; } = string.Empty;
    public int Port { get; private set; }
    public GraphCountsSummary Counts { get; private set; } = GraphCountsSummary.Empty;
    public DateTimeOffset? LastReceived { get; private set; }
    public IReadOnlyList<string> Activity { get; private set; } = [];
    public string? Problem { get; private set; }
    public string HelloStatus { get; private set; } = string.Empty;
    public bool HelloHardwareSupported { get; private set; }
    public string KeyProtectionBackend { get; private set; } = "TPM / DPAPI";
    public string FirewallStatus { get; private set; } = string.Empty;
    public int SnapshotVersion { get; private set; }

    public event Action? StateChanged;

    public AppController(
        AppPaths? paths = null,
        IKeyProtector? keyProtector = null,
        IUserUnlockGate? unlockGate = null,
        AppControllerOptions? options = null)
    {
        _paths = paths ?? new AppPaths();
        _options = options ?? new AppControllerOptions();
        _protector = keyProtector ?? new WindowsKeyProtector(_options.TpmKeyName, _options.AllowTpm);
        _unlockGate = unlockGate ?? new WindowsHelloUnlockGate();
    }

    public async Task<bool> UnlockAndStartAsync(
        string reason = "open health graph",
        bool bypassHelloGate = false,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        HelloHardwareSupported = await _unlockGate.IsHardwareSupportedAsync(ct).ConfigureAwait(false);
        if (!bypassHelloGate)
        {
            var attempt = await _unlockGate.VerifyUnlockAsync(reason, ct).ConfigureAwait(false);
            HelloHardwareSupported = attempt.HardwareBacked;
            HelloStatus = attempt.StatusText;
            if (!attempt.Succeeded)
            {
                Problem = attempt.StatusText;
                NotifyChanged();
                return false;
            }
        }
        else if (string.IsNullOrEmpty(HelloStatus))
        {
            HelloStatus = HelloHardwareSupported
                ? "Unlocked within active signed-in Windows session"
                : "Windows Hello not configured on this account; guarded by Windows session + TPM/DPAPI";
        }

        _lockedByUser = false;
        await StartInternalAsync(ct).ConfigureAwait(false);
        return IsUnlocked;
    }

    private async Task StartInternalAsync(CancellationToken ct)
    {
        lock (_lifecycleSync)
        {
            if (_started)
                return;
            _started = true;
        }

        Problem = null;
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(_paths.BaseDirectory);
                AppPaths.TryDeleteDirectory(_paths.SnapshotDirectory);
                AppPaths.TryDeleteDirectory(_paths.Graph3DStagingDirectory);
                Directory.CreateDirectory(_paths.InboxDirectory);
                Seal.Open(_paths.SealedPath, _paths.StorePath, _paths.WrappedKeyPath, _protector);

                using var store = new HealthStore(_paths.StorePath);
                store.InitSchema();
                store.SeedKnowledge();
                store.SeedProtocols();
                AnamnesisInbox.Apply(_paths.InboxDirectory, store, LanguageCode);
            }, ct).ConfigureAwait(false);

            await StartReceiverAsync(ct).ConfigureAwait(false);

            _sessionMonitor ??= new SessionSealMonitor(this, _options.HookSystemEvents);
            _heartbeatTimer?.Dispose();
            _heartbeatTimer = new Timer(_ => OnHeartbeatAndInboxTick(), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));

            IsUnlocked = true;
            if (_protector.BackendName != "Uninitialized")
                KeyProtectionBackend = _protector.BackendName;
            NotifyChanged();

            await RefreshSnapshotAndCountsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (_lifecycleSync)
            {
                _started = false;
            }
            IsUnlocked = false;
            Problem = $"Klarbefund could not open your health graph: {ex.Message}";
            NotifyChanged();
        }
    }

    private async Task StartReceiverAsync(CancellationToken ct)
    {
        var lanIp = NetworkHelpers.LanAddress();
        var hostName = NetworkHelpers.HostName();
        Address = _options.BindAddress is { } b && !IPAddress.Any.Equals(b)
            ? b.ToString()
            : lanIp;

        var identityStorage = new ProtectedIdentityStorage(_paths.PairingDirectory, _protector);
        var identity = ReceiverIdentity.Ensure(identityStorage, Address);
        if (_protector.BackendName != "Uninitialized")
            KeyProtectionBackend = _protector.BackendName;

        var core = new ReceiverCore(_paths.StorePath, identity.Token, hostName, LogReceived);
        var server = new KestrelReceiverServer(core, identity);
        var port = await server.StartAsync(_options.BindAddress, _options.PreferredPort, ct).ConfigureAwait(false);
        _server = server;
        Port = port;

        var advertiseHost = _options.BindAddress is { } explicitAddr && !IPAddress.Any.Equals(explicitAddr)
            ? explicitAddr.ToString()
            : lanIp;
        Address = advertiseHost;

        if (_options.EnableFirewallRule)
        {
            var exe = Environment.ProcessPath;
            var (ok, output) = await Task.Run(() => FirewallHelper.EnsurePrivateProfilePortRule(port, exe), ct)
                .ConfigureAwait(false);
            FirewallStatus = ok
                ? Strings.Format("Private Wi-Fi firewall rule active (TCP {0})", LanguageCode, port)
                : Strings.Format("Private Wi-Fi firewall rule could not be added automatically ({0})", LanguageCode, output);
        }

        var url = $"https://{advertiseHost}:{port}";
        var link = NetworkHelpers.PairingLink(url, identity.Token, identity.Fingerprint, hostName, Path.GetFileName(_paths.StorePath));
        Link = link;
        QrPngBytes = QrCodeHelper.RenderPng(link);
    }

    public async Task PairAgainAsync(CancellationToken ct = default)
    {
        if (!IsUnlocked) return;
        if (_server is { } current)
        {
            _server = null;
            await current.StopAsync().ConfigureAwait(false);
        }
        Link = null;
        QrPngBytes = null;
        LastReceived = null;
        NotifyChanged();

        try
        {
            ReceiverIdentity.Forget(new ProtectedIdentityStorage(_paths.PairingDirectory, _protector));
            await StartReceiverAsync(ct).ConfigureAwait(false);
            PrependActivity(Strings.T("New pairing code: scan it with your phone.", LanguageCode));
        }
        catch (Exception ex)
        {
            Problem = $"Could not rotate pairing identity: {ex.Message}";
        }
        NotifyChanged();
    }

    public Task LockByUserAsync()
    {
        _lockedByUser = true;
        return StopAndSealAsync();
    }

    public async Task StopAndSealAsync()
    {
        lock (_lifecycleSync)
        {
            if (!_started)
                return;
            _started = false;
        }

        _heartbeatTimer?.Dispose();
        _heartbeatTimer = null;

        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        _refreshCts = null;

        if (_server is { } server)
        {
            _server = null;
            try
            {
                await server.StopAsync().ConfigureAwait(false);
            }
            catch
            {
                // Always continue to sealing even if listener teardown throws.
            }
        }

        AppPaths.TryDeleteDirectory(_paths.SnapshotDirectory);
        AppPaths.TryDeleteDirectory(_paths.InboxDirectory);
        AppPaths.TryDeleteDirectory(_paths.Graph3DStagingDirectory);

        try
        {
            Seal.Close(_paths.StorePath, _paths.SealedPath, _paths.WrappedKeyPath, _protector);
            if (_protector.BackendName != "Uninitialized")
                KeyProtectionBackend = _protector.BackendName;
        }
        catch (Exception ex)
        {
            Problem = $"Klarbefund could not seal your health graph: {ex.Message}";
        }

        // Clear sensitive state from view models while sealed/locked.
        IsUnlocked = false;
        Link = null;
        QrPngBytes = null;
        Counts = GraphCountsSummary.Empty;
        Activity = [];
        NotifyChanged();
    }

    public string BuildOfflineGraph3DHtml(string? languageOverride = null)
    {
        var lang = languageOverride ?? LanguageCode;
        var template = Graph3DOfflinePage.ReadBundledTemplate();

        lock (_snapshotSync)
        {
            if (!IsUnlocked || !File.Exists(_paths.SnapshotStorePath))
                return Graph3DOfflinePage.BuildMessageHtml(Strings.T("Your health graph is not open yet. Send your reports from your phone first.", lang));

            try
            {
                var today = DateTimeOffset.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                using var store = new HealthStore(_paths.SnapshotStorePath, readOnly: true);
                var raw = Graph3DBuilder.Graph3DPage(store, template, today, lang);
                return Graph3DOfflinePage.MakeOfflineHtml(raw);
            }
            catch (Exception ex)
            {
                return Graph3DOfflinePage.BuildMessageHtml($"Klarbefund could not render the 3D graph: {ex.Message}");
            }
        }
    }

    public string StageOfflineGraph3DDirectory(string? languageOverride = null)
    {
        var html = BuildOfflineGraph3DHtml(languageOverride);
        Graph3DOfflinePage.StageFolder(_paths.Graph3DStagingDirectory, html);
        return _paths.Graph3DStagingDirectory;
    }

    public Dictionary<string, object?> StoreProtocolFromView(
        string protocolId, IReadOnlyDictionary<string, object?> answers)
    {
        var lang = LanguageCode;
        if (!IsUnlocked)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["ok"] = false,
                ["error"] = "Health graph is locked.",
            };
        }

        try
        {
            Dictionary<string, object?> counts;
            lock (_lifecycleSync)
            {
                using var store = new HealthStore(_paths.StorePath);
                counts = ProtocolEngine.Store(store, protocolId, answers, source: "graph3d");
            }

            var n = Convert.ToInt32(counts.GetValueOrDefault("answers") ?? 0, CultureInfo.InvariantCulture);
            var de = lang == "de";
            var rawBand = counts.GetString("band");
            var band = rawBand is null ? string.Empty : ", " + ((de ? GermanTexts.Band(protocolId, rawBand) : null) ?? rawBand);
            var name = (de ? GermanTexts.ProtocolName(protocolId) : null) ?? counts.GetString("name") ?? protocolId;

            LogReceived(Strings.Format("{0}: {1} answers stored from {2}{3}", lang, name, n, Strings.T("the 3D view", lang), band));
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["ok"] = true,
                ["message"] = Strings.Format("Stored in your health graph: {0} answers{1}, coded with SNOMED CT.", lang, n, band),
            };
        }
        catch (Exception ex)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["ok"] = false,
                ["error"] = ex.Message,
            };
        }
    }

    public Dictionary<string, object?> StoreAnamnesisFromUi(
        IReadOnlyDictionary<string, object?> answers,
        string source = "app")
    {
        var lang = LanguageCode;
        if (!IsUnlocked)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["ok"] = false,
                ["error"] = "Health graph is locked.",
            };
        }

        try
        {
            Dictionary<string, int> counts;
            lock (_lifecycleSync)
            {
                using var store = new HealthStore(_paths.StorePath);
                counts = AnamnesisEngine.Store(store, answers, source);
            }

            var n = counts.GetValueOrDefault("answers");
            var msg = lang == "de"
                ? $"Anamnese: {n} Antworten gespeichert."
                : $"Anamnesis: {n} answers stored.";
            LogReceived(msg);
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["ok"] = true,
                ["answers"] = n,
                ["message"] = msg,
            };
        }
        catch (Exception ex)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["ok"] = false,
                ["error"] = ex.Message,
            };
        }
    }

    public InboxApplySummary ApplyInboxNow()
    {
        if (!IsUnlocked || _disposed || !Directory.Exists(_paths.InboxDirectory))
            return new InboxApplySummary(0, 0, 0, 0, [], []);

        var hasFiles = Directory.EnumerateFiles(_paths.InboxDirectory, "*.json", SearchOption.TopDirectoryOnly).Any();
        if (!hasFiles)
            return new InboxApplySummary(0, 0, 0, 0, [], []);

        InboxApplySummary summary;
        lock (_lifecycleSync)
        {
            if (!IsUnlocked || _disposed || !File.Exists(_paths.StorePath))
                return new InboxApplySummary(0, 0, 0, 0, [], []);

            using var store = new HealthStore(_paths.StorePath);
            summary = AnamnesisInbox.Apply(_paths.InboxDirectory, store, LanguageCode);
        }

        foreach (var msg in summary.Messages)
            PrependActivity(msg);
        foreach (var err in summary.Errors)
            PrependActivity($"Inbox: {err}");

        if (summary.Applied > 0 || summary.Errors.Count > 0)
        {
            if (summary.Applied > 0)
            {
                LastReceived = DateTimeOffset.Now;
                ScheduleRefresh(TimeSpan.FromMilliseconds(200));
            }
            NotifyChanged();
        }

        return summary;
    }

    public DoctorLetter? BuildDoctorLetter(
        DoctorLetterVariant? variant = null,
        DoctorLetterDetail detail = DoctorLetterDetail.Brief,
        string? languageOverride = null,
        string? todayOverride = null)
    {
        lock (_snapshotSync)
        {
            if (!IsUnlocked || !File.Exists(_paths.SnapshotStorePath))
                return null;

            using var store = new HealthStore(_paths.SnapshotStorePath, readOnly: true);
            return DoctorLetterEngine.Build(store, variant, detail, languageOverride ?? LanguageCode, todayOverride);
        }
    }

    public IReadOnlyList<(string Id, string Name)> GetAvailableRisks(string? languageOverride = null)
    {
        lock (_snapshotSync)
        {
            if (!IsUnlocked || !File.Exists(_paths.SnapshotStorePath))
                return [];

            using var store = new HealthStore(_paths.SnapshotStorePath, readOnly: true);
            return DoctorLetterEngine.AvailableRisks(store, languageOverride ?? LanguageCode);
        }
    }

    public Dictionary<string, object?>? GetAnamnesisPlan(string? languageOverride = null, string? todayOverride = null)
    {
        lock (_snapshotSync)
        {
            if (!IsUnlocked || !File.Exists(_paths.SnapshotStorePath))
                return null;

            using var store = new HealthStore(_paths.SnapshotStorePath, readOnly: true);
            var today = todayOverride ?? DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return AnamnesisEngine.BuildPlan(store, today, languageOverride ?? LanguageCode);
        }
    }

    public Dictionary<string, object?>? GetProtocolWorkspaceData(string? languageOverride = null, string? todayOverride = null)
    {
        lock (_snapshotSync)
        {
            if (!IsUnlocked || !File.Exists(_paths.SnapshotStorePath))
                return null;

            using var store = new HealthStore(_paths.SnapshotStorePath, readOnly: true);
            var today = todayOverride ?? DateTimeOffset.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var p = store.QueryObjects(Cypher.LetterPatient).FirstOrDefault();
            var birthYear = p?.GetLong("birthYear") is { } by ? (int)by : (int?)null;
            var sex = p?.GetNonEmptyText("sex");
            return Graph3DBuilder.BuildProtocolPlan(store, today, birthYear, sex, languageOverride ?? LanguageCode);
        }
    }

    public Task RefreshSnapshotAndCountsAsync(CancellationToken ct = default) =>
        Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(_paths.StorePath))
                return;

            var summary = BuildSnapshotAndCount();
            if (summary is not null)
            {
                Counts = summary;
                SnapshotVersion++;
                NotifyChanged();
            }
        }, ct);

    private GraphCountsSummary? BuildSnapshotAndCount()
    {
        lock (_snapshotSync)
        {
            if (!File.Exists(_paths.StorePath))
                return null;

            try
            {
                Directory.CreateDirectory(_paths.SnapshotDirectory);
                var tmp = Path.Combine(_paths.SnapshotDirectory, "health.rl.new");
                if (File.Exists(tmp)) File.Delete(tmp);
                File.Copy(_paths.StorePath, tmp, overwrite: true);
                File.Move(tmp, _paths.SnapshotStorePath, overwrite: true);
                WriteHeartbeat();

                using var store = new HealthStore(_paths.SnapshotStorePath, readOnly: true);
                int CountQuery(string cypher)
                {
                    var rows = store.QueryObjects(cypher);
                    return rows.Count > 0 ? Convert.ToInt32(rows[0].GetValueOrDefault("n") ?? 0, CultureInfo.InvariantCulture) : 0;
                }

                var reports = store.Count("DiagnosticReport");
                var values = CountQuery("MATCH (o:Observation) WHERE o.duplicateOf IS NULL AND coalesce(o.sourceKind, '') <> 'device-weekly-mean' RETURN count(o) AS n");
                var weeks = CountQuery("MATCH (o:Observation) WHERE o.sourceKind = 'device-weekly-mean' RETURN count(o) AS n");
                var codes = store.Count("LoincCode");
                var ranges = store.Count("ReferenceRange");
                var questions = store.QuestionsForMe(DateTimeOffset.Now.Year)
                    .Select(r => QuestionForMeItem.FromRow(r, LanguageCode))
                    .ToList();

                return new GraphCountsSummary(reports, values, weeks, codes, ranges, questions);
            }
            catch
            {
                return null;
            }
        }
    }

    private void OnHeartbeatAndInboxTick()
    {
        WriteHeartbeat();
        if (!_options.AutoPollInbox)
            return;
        try
        {
            ApplyInboxNow();
        }
        catch
        {
            // Non-fatal if store is closing or shutting down during lock.
        }
    }

    private void WriteHeartbeat()
    {
        try
        {
            if (!IsUnlocked || !Directory.Exists(_paths.SnapshotDirectory))
                return;
            File.WriteAllBytes(_paths.HeartbeatPath, []);
        }
        catch
        {
            // Non-fatal if snapshot directory is shutting down during lock.
        }
    }

    private void LogReceived(string line)
    {
        PrependActivity(line);
        LastReceived = DateTimeOffset.Now;
        NotifyChanged();
        ScheduleRefresh(TimeSpan.FromSeconds(1.5));
    }

    private void PrependActivity(string line)
    {
        var updated = new List<string>(Activity.Count + 1) { line };
        updated.AddRange(Activity.Take(29));
        Activity = updated;
    }

    private void ScheduleRefresh(TimeSpan delay)
    {
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        var cts = new CancellationTokenSource();
        _refreshCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, cts.Token).ConfigureAwait(false);
                await RefreshSnapshotAndCountsAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer refresh or lock.
            }
        }, cts.Token);
    }

    void ISessionSealLifecycle.SealOnAway() =>
        StopAndSealAsync().GetAwaiter().GetResult();

    void ISessionSealLifecycle.UnsealOnReturn()
    {
        if (!_lockedByUser)
            _ = UnlockAndStartAsync("session unlock", bypassHelloGate: true);
    }

    private void NotifyChanged() => StateChanged?.Invoke();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sessionMonitor?.Dispose();
        _sessionMonitor = null;
        StopAndSealAsync().GetAwaiter().GetResult();
    }
}
