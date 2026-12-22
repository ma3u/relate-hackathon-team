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
    // Guarded by _lifecycleSync, the lock every writer of health.rl and the sealing take:
    // _started: the receiver and the heartbeat run; _storeOpen: health.rl is decrypted on disk.
    // They differ while a start is under way or failed, and sealing follows _storeOpen.
    private bool _started;
    private bool _storeOpen;
    private int _generation;
    private bool _lockedByUser = true;
    private volatile bool _isUnlocked;
    private bool _disposed;

    public AppPaths Paths => _paths;
    public IKeyProtector KeyProtector => _protector;

    public bool IsUnlocked
    {
        get => _isUnlocked;
        private set => _isUnlocked = value;
    }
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
    /// <summary>The receiver's port has no Private-profile rule yet; the window offers to add it.</summary>
    public bool FirewallRuleMissing { get; private set; }
    /// <summary>Windows treats this network as Public, where the Private-profile rule does not apply.</summary>
    public bool OnPublicNetwork { get; private set; }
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
        int generation;
        lock (_lifecycleSync)
        {
            if (_started)
                return;
            _started = true;
            generation = ++_generation;
        }

        Problem = null;
        try
        {
            await Task.Run(() =>
            {
                // Unsealing and preparing the store are writes: under the lock sealing takes too.
                lock (_lifecycleSync)
                {
                    ThrowIfSealedSince(generation);
                    _paths.AdoptVirtualizedGraphIfPackaged();
                    Directory.CreateDirectory(_paths.BaseDirectory);
                    AppPaths.TryDeleteDirectory(_paths.SnapshotDirectory);
                    AppPaths.TryDeleteDirectory(_paths.Graph3DStagingDirectory);
                    Directory.CreateDirectory(_paths.InboxDirectory);
                    Seal.Open(_paths.SealedPath, _paths.StorePath, _paths.WrappedKeyPath, _protector);
                    // From here health.rl is plaintext: every way out, a failed start included, seals it.
                    _storeOpen = true;

                    using var store = new HealthStore(_paths.StorePath);
                    store.InitSchema();
                    store.SeedKnowledge();
                    store.SeedProtocols();
                    AnamnesisInbox.Apply(_paths.InboxDirectory, store, LanguageCode);
                }
            }, ct).ConfigureAwait(false);

            await StartReceiverAsync(ct).ConfigureAwait(false);

            lock (_lifecycleSync)
            {
                ThrowIfSealedSince(generation);
                _sessionMonitor ??= new SessionSealMonitor(this, _options.HookSystemEvents);
                _heartbeatTimer?.Dispose();
                _heartbeatTimer = new Timer(_ => OnHeartbeatAndInboxTick(), null, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
                IsUnlocked = true;
            }

            if (_protector.BackendName != "Uninitialized")
                KeyProtectionBackend = _protector.BackendName;
            NotifyChanged();

            await RefreshSnapshotAndCountsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            bool sealedMeanwhile;
            lock (_lifecycleSync)
            {
                sealedMeanwhile = generation != _generation;
            }

            // Stop whatever started and seal what was opened: a failed start leaves no plaintext.
            SealNow();
            if (!sealedMeanwhile)
            {
                Problem = Problem is { } sealProblem
                    ? $"Klarbefund could not open your health graph: {ex.Message} {sealProblem}"
                    : $"Klarbefund could not open your health graph: {ex.Message}";
            }
            NotifyChanged();
        }
    }

    /// <summary>A start that a seal overtook stops: what it opened is sealed again by its catch.</summary>
    private void ThrowIfSealedSince(int generation)
    {
        if (generation != _generation)
            throw new OperationCanceledException("The health graph was sealed while it was opening.");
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
        PairingOnOldCurve = !identity.IsP384;
        if (_protector.BackendName != "Uninitialized")
            KeyProtectionBackend = _protector.BackendName;

        // Imports share the lifecycle lock with every other writer and with sealing.
        var core = new ReceiverCore(_paths.StorePath, identity.Token, hostName, LogReceived, _lifecycleSync);
        var server = new KestrelReceiverServer(core, identity);
        var port = await server.StartAsync(_options.BindAddress, _options.PreferredPort, ct).ConfigureAwait(false);
        bool sealedMeanwhile;
        lock (_lifecycleSync)
        {
            sealedMeanwhile = !_started;
            if (!sealedMeanwhile)
                _server = server;
        }
        if (sealedMeanwhile)
        {
            await server.StopAsync().ConfigureAwait(false);
            throw new OperationCanceledException("The health graph was sealed while the receiver started.");
        }
        Port = port;

        var advertiseHost = _options.BindAddress is { } explicitAddr && !IPAddress.Any.Equals(explicitAddr)
            ? explicitAddr.ToString()
            : lanIp;
        Address = advertiseHost;

        // Adding a rule needs administrator rights: the start only looks, and the person adds it
        // with one UAC prompt (AllowOnPrivateNetworkAsync) when it is missing.
        if (_options.EnableFirewallRule)
            await Task.Run(() => CheckFirewall(port), ct).ConfigureAwait(false);

        var url = $"https://{advertiseHost}:{port}";
        var link = NetworkHelpers.PairingLink(url, identity.Token, identity.Fingerprint, hostName, Path.GetFileName(_paths.StorePath));
        Link = link;
        QrPngBytes = QrCodeHelper.RenderPng(link);
    }

    /// <summary>The pairing dates from before issue #75: its certificate is on the 256-bit curve P-256.</summary>
    public bool PairingOnOldCurve { get; private set; }

    public async Task PairAgainAsync(CancellationToken ct = default)
    {
        if (!IsUnlocked) return;
        KestrelReceiverServer? current;
        lock (_lifecycleSync)
        {
            current = _server;
            _server = null;
        }
        if (current is not null)
            await current.StopAsync().ConfigureAwait(false);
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

    /// <summary>Whether the receiver's port has its Private-profile rule, and whether this network is Public.</summary>
    private void CheckFirewall(int port)
    {
        var present = FirewallHelper.IsPrivateProfilePortRulePresent(port, Environment.ProcessPath);
        FirewallRuleMissing = !present;
        OnPublicNetwork = FirewallHelper.QueryNetworkCategory(Address) == NetworkCategory.Public;
        FirewallStatus = present
            ? Strings.Format("Private Wi-Fi firewall rule active (TCP {0})", LanguageCode, port)
            : Strings.Format("No firewall rule yet: your phone may not reach this PC (TCP {0})", LanguageCode, port);
    }

    /// <summary>
    /// Adds the Private-profile rule for the receiver's port, after the person clicked for it: Windows
    /// shows its UAC prompt, and a No there leaves everything as it was.
    /// </summary>
    public async Task AllowOnPrivateNetworkAsync()
    {
        var port = Port;
        if (!IsUnlocked || port <= 0) return;
        var result = await Task.Run(() => FirewallHelper.AddPrivateProfilePortRuleElevated(port, Environment.ProcessPath))
            .ConfigureAwait(false);
        switch (result.Outcome)
        {
            case FirewallRuleOutcome.Added:
                await Task.Run(() => CheckFirewall(port)).ConfigureAwait(false);
                break;
            case FirewallRuleOutcome.Declined:
                FirewallStatus = Strings.T("No firewall rule added: Windows asked for permission and it was declined.", LanguageCode);
                break;
            default:
                FirewallStatus = Strings.Format("Private Wi-Fi firewall rule could not be added ({0})", LanguageCode, result.Detail);
                break;
        }
        NotifyChanged();
    }

    public Task LockByUserAsync()
    {
        _lockedByUser = true;
        return StopAndSealAsync();
    }

    /// <summary>Seals on a worker thread, for callers that must not block (the Lock button).</summary>
    public Task StopAndSealAsync() => Task.Run(SealNow);

    /// <summary>
    /// Seals the graph now, on the calling thread: closing the window, an unhandled exception, the
    /// screen lock and sleep come here, and the file is ciphertext when this returns. Writers stop
    /// first (IsUnlocked turns false under the lifecycle lock, a running heartbeat tick finishes),
    /// queued AI answers are stored as on the Mac, then health.rl is sealed under the same lock every
    /// writer takes. The receiver stops last and best-effort: a late request can no longer write.
    /// </summary>
    public void SealNow()
    {
        Timer? timer;
        KestrelReceiverServer? server;
        CancellationTokenSource? refresh;
        lock (_lifecycleSync)
        {
            IsUnlocked = false;
            _generation++;
            if (!_started && !_storeOpen && _server is null && _heartbeatTimer is null)
                return;
            _started = false;
            timer = _heartbeatTimer;
            _heartbeatTimer = null;
            server = _server;
            _server = null;
            refresh = _refreshCts;
            _refreshCts = null;
        }

        try
        {
            refresh?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Superseded by a newer refresh that already disposed it.
        }

        // A heartbeat/inbox tick under way finishes before sealing (it takes the lock, not held here).
        WaitForTimer(timer);

        lock (_lifecycleSync)
        {
            SealStoreLocked();
        }

        StopServerBestEffort(server);

        // Clear sensitive state from view models while sealed/locked.
        Link = null;
        QrPngBytes = null;
        Counts = GraphCountsSummary.Empty;
        Activity = [];
        FirewallRuleMissing = false;
        OnPublicNetwork = false;
        NotifyChanged();
    }

    /// <summary>Under _lifecycleSync: store the inbox, remove the plaintext folders, seal health.rl.</summary>
    private void SealStoreLocked()
    {
        // Answers an AI handed over but nobody stored yet are stored first, as AppModel.stop() on the Mac.
        if (_storeOpen && File.Exists(_paths.StorePath))
        {
            try
            {
                using var store = HealthStore.OpenForWriting(_paths.StorePath);
                AnamnesisInbox.Apply(_paths.InboxDirectory, store, LanguageCode);
            }
            catch
            {
                // As on the Mac: the inbox goes below either way, and sealing must not wait on it.
            }
        }

        lock (_snapshotSync)
        {
            AppPaths.TryDeleteDirectory(_paths.SnapshotDirectory);
        }
        AppPaths.TryDeleteDirectory(_paths.InboxDirectory);
        AppPaths.TryDeleteDirectory(_paths.Graph3DStagingDirectory);

        if (!_storeOpen)
            return;
        try
        {
            Seal.Close(_paths.StorePath, _paths.SealedPath, _paths.WrappedKeyPath, _protector);
            _storeOpen = false;
            if (_protector.BackendName != "Uninitialized")
                KeyProtectionBackend = _protector.BackendName;
        }
        catch (Exception ex)
        {
            // _storeOpen stays true: the next lock, close or start failure tries again.
            Problem = $"Klarbefund could not seal your health graph: {ex.Message}";
        }
    }

    private static void WaitForTimer(Timer? timer)
    {
        if (timer is null)
            return;
        var done = new ManualResetEvent(false);
        if (timer.Dispose(done) && done.WaitOne(TimeSpan.FromSeconds(30)))
            done.Dispose();
    }

    private static void StopServerBestEffort(KestrelReceiverServer? server)
    {
        if (server is null)
            return;
        try
        {
            // On a worker thread: no UI synchronisation context to deadlock on while closing.
            Task.Run(() => server.StopAsync()).Wait(TimeSpan.FromSeconds(5));
        }
        catch
        {
            // Sealing is done; listener teardown is best-effort.
        }
    }

    /// <summary>The writable store, for a writer holding _lifecycleSync: only while open, never a new file.</summary>
    private HealthStore OpenStoreForWritingLocked()
    {
        if (!IsUnlocked || !_storeOpen || !File.Exists(_paths.StorePath))
            throw new InvalidOperationException("Health graph is locked.");
        return HealthStore.OpenForWriting(_paths.StorePath);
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
                using var store = OpenStoreForWritingLocked();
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
                using var store = OpenStoreForWritingLocked();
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
            if (!IsUnlocked || _disposed || !_storeOpen || !File.Exists(_paths.StorePath))
                return new InboxApplySummary(0, 0, 0, 0, [], []);

            using var store = HealthStore.OpenForWriting(_paths.StorePath);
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
            // Sealing turns IsUnlocked off before it removes the snapshot under this lock: no copy after.
            if (!IsUnlocked || !File.Exists(_paths.StorePath))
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

    void ISessionSealLifecycle.SealOnAway() => SealNow();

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
        SealNow();
    }
}
