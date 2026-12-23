#nullable enable

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Klarbefund.Windows.HealthGraph;

namespace Klarbefund.Windows.HealthGraphReceiver;

public sealed record ReceiverRequest(
    string Method,
    string Path,
    IReadOnlyDictionary<string, string> Headers,
    string? RemoteIp,
    byte[] Body);

/// <param name="Sealed">The body is sealed with the pairing token, not JSON to read.</param>
public sealed record ReceiverResponse(int Status, byte[] Body, bool Sealed = false)
{
    public static ReceiverResponse Json(int status, object payload) =>
        new(status, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)));
}

public sealed class ConnectionLimit
{
    public int Total { get; }
    public int PerAddress { get; }

    private readonly object _sync = new();
    private readonly Dictionary<string, int> _perIp = new(StringComparer.Ordinal);
    private int _totalCount;

    public ConnectionLimit(int total = 32, int perAddress = 8)
    {
        Total = total;
        PerAddress = perAddress;
    }

    public bool TryAcquire(string address)
    {
        lock (_sync)
        {
            _perIp.TryGetValue(address, out var ipCount);
            if (_totalCount >= Total || ipCount >= PerAddress)
                return false;
            _totalCount++;
            _perIp[address] = ipCount + 1;
            return true;
        }
    }

    public void Release(string address)
    {
        lock (_sync)
        {
            if (!_perIp.TryGetValue(address, out var ipCount))
                return;
            _totalCount = Math.Max(0, _totalCount - 1);
            if (ipCount <= 1)
                _perIp.Remove(address);
            else
                _perIp[address] = ipCount - 1;
        }
    }
}

/// <summary>
/// Request router and security checks matching <c>swift/mac/Sources/HealthGraphReceiver/ReceiverCore.swift</c>.
/// Serializes Relate writes with retry on lock/busy.
/// </summary>
public sealed class ReceiverCore
{
    public const int MaxBodyBytes = 10 * 1024 * 1024;
    /// <summary>The same body sealed (<see cref="SealedExchange"/>): what the server reads at most.</summary>
    public const int MaxWireBytes = MaxBodyBytes + SealedExchange.Overhead;

    private readonly string _storePath;
    private readonly string _token;
    private readonly string _name;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _storeGate = new(1, 1);
    private readonly object _writeLock;
    /// <summary>New with each start: a request sealed for an earlier run is refused.</summary>
    private readonly byte[] _session = RandomNumberGenerator.GetBytes(32);
    /// <summary>
    /// The salts of this session's sealed requests, so a recorded one cannot be sent again. Only proven
    /// requests get here.
    /// </summary>
    private readonly HashSet<string> _seenSalts = new(StringComparer.Ordinal);

    /// <param name="writeLock">
    /// The lock every writer of the store and the sealing share (AppController's lifecycle lock), so an
    /// import never runs while the graph is being sealed.
    /// </param>
    public ReceiverCore(string storePath, string token, string name, Action<string>? log = null, object? writeLock = null)
    {
        _storePath = Path.GetFullPath(storePath);
        _token = token;
        _name = name;
        _log = log ?? (_ => { });
        _writeLock = writeLock ?? new object();
    }

    public string StorePath => _storePath;

    /// <summary>
    /// Refusal decision made strictly from method, path, headers, and remote IP before reading the body.
    /// </summary>
    public ReceiverResponse? Refusal(
        string method,
        string path,
        IReadOnlyDictionary<string, string> headers,
        string? remoteIp)
    {
        var asksForSession = method == "GET" && path == SealedExchange.SessionPath;
        if (!(asksForSession
            || (method == "GET" && path == "/v1/status")
            || (method == "POST" && (path == "/v1/record" || path == "/v1/wearables"))))
        {
            return ReceiverResponse.Json(404, new { error = "not found" });
        }

        if (!NetworkHelpers.IsPrivate(remoteIp))
            return ReceiverResponse.Json(403, new { error = "only devices on your own network" });

        if (asksForSession)
            return null; // random bytes, no secret

        switch (Unseal(method, path, headers, out var exchange))
        {
            case SealedExchange.Refusal.OtherSession:
                return ReceiverResponse.Json(409, new { error = "the receiver has started again, try again" });
            case SealedExchange.Refusal.NotProven:
                return ReceiverResponse.Json(401, new { error = "scan the QR code again" });
        }
        if (exchange is not null)
            return null;

        headers.TryGetValue("authorization", out var auth);
        if (!NetworkHelpers.ConstantTimeEqual(auth ?? string.Empty, $"Bearer {_token}"))
            return ReceiverResponse.Json(401, new { error = "scan the QR code again" });

        return null;
    }

    /// <summary>
    /// The sealed exchange a request belongs to; null for a phone app from before the seal, which sends
    /// the token itself.
    /// </summary>
    private SealedExchange.Refusal Unseal(
        string method, string path, IReadOnlyDictionary<string, string> headers, out SealedExchange? exchange)
    {
        exchange = null;
        if (!headers.TryGetValue(SealedExchange.HeaderName.ToLowerInvariant(), out var seal))
            return SealedExchange.Refusal.None;
        headers.TryGetValue("x-klarbefund-report", out var report);
        return SealedExchange.Check(_token, _session, seal, method, path, report ?? string.Empty, out exchange);
    }

    public void LogRefused(string method, string path, string? remoteIp, ReceiverResponse response) =>
        _log($"{remoteIp ?? "?"} {method} {path} {response.Status}");

    public async Task<ReceiverResponse> HandleAsync(ReceiverRequest request, CancellationToken ct = default)
    {
        await _storeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var resp = Respond(request);
            _log($"{request.RemoteIp ?? "?"} {request.Method} {request.Path} {resp.Status}");
            return resp;
        }
        finally
        {
            _storeGate.Release();
        }
    }

    public ReceiverResponse Respond(ReceiverRequest request)
    {
        var refused = Refusal(request.Method, request.Path, request.Headers, request.RemoteIp);
        if (refused is not null)
            return refused;

        if (request.Path == SealedExchange.SessionPath)
            return ReceiverResponse.Json(200, new { session = SealedExchange.Encode(_session) });

        Unseal(request.Method, request.Path, request.Headers, out var exchange);
        if (exchange is null)
            return Answer(request);

        lock (_seenSalts)
        {
            if (!_seenSalts.Add(exchange.Salt))
                return ReceiverResponse.Json(409, new { error = "this request was already received" });
        }
        if (request.Method != "GET")
        {
            try
            {
                request = request with { Body = exchange.OpenRequest(request.Body) };
            }
            catch (CryptographicException)
            {
                return ReceiverResponse.Json(400, new { error = "the request was changed on its way" });
            }
        }
        var answer = Answer(request);
        return new ReceiverResponse(answer.Status, exchange.SealResponse(answer.Body, answer.Status), Sealed: true);
    }

    private ReceiverResponse Answer(ReceiverRequest request) =>
        request.Method == "GET" ? Status() : Post(request);

    private ReceiverResponse Status()
    {
        // Under the write lock too: an open handle must not keep sealing from removing health.rl.
        lock (_writeLock)
        {
            return StatusExclusive();
        }
    }

    private ReceiverResponse StatusExclusive()
    {
        var observations = 0;
        if (File.Exists(_storePath))
        {
            try
            {
                using var store = new HealthStore(_storePath, readOnly: true);
                observations = store.Count("Observation");
            }
            catch (Exception ex) when (IsBusy(ex))
            {
                _log("status busy: the graph is busy");
                return ReceiverResponse.Json(503, new { error = "the graph is busy, try again" });
            }
            catch
            {
                return ReceiverResponse.Json(503, new { error = "the graph is busy, try again" });
            }
        }

        return ReceiverResponse.Json(200, new
        {
            name = _name,
            store = Path.GetFileName(_storePath),
            observations
        });
    }

    private ReceiverResponse Post(ReceiverRequest r)
    {
        if (r.Body.Length == 0 || r.Body.Length > MaxBodyBytes)
        {
            return ReceiverResponse.Json(
                r.Body.Length == 0 ? 400 : 413,
                new { error = "a FHIR Bundle up to 10 MB is required" });
        }

        Dictionary<string, object?> bundle;
        try
        {
            bundle = FhirParser.LoadBundle(r.Body);
        }
        catch (HealthGraphException ex)
        {
            return ReceiverResponse.Json(400, new { error = ex.Message });
        }
        catch (JsonException)
        {
            return ReceiverResponse.Json(400, new { error = "not JSON" });
        }

        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                return ImportBundle(bundle, r);
            }
            catch (HealthGraphException ex)
            {
                return ReceiverResponse.Json(400, new { error = ex.Message });
            }
            catch (Exception ex) when (IsBusy(ex) && attempt < 5)
            {
                Thread.Sleep((int)(500 * (attempt + 1)));
            }
            catch (Exception ex)
            {
                var busy = IsBusy(ex);
                _log($"import failed ({ex.GetType().Name})");
                return ReceiverResponse.Json(busy ? 503 : 500, new { error = "the graph could not be written, try again" });
            }
        }

        return ReceiverResponse.Json(503, new { error = "the graph could not be written, try again" });
    }

    private ReceiverResponse ImportBundle(IReadOnlyDictionary<string, object?> bundle, ReceiverRequest r)
    {
        // Not "...Locked": IsBusy reads "lock" in a stack trace as a busy graph and would retry.
        lock (_writeLock)
        {
            return ImportBundleExclusive(bundle, r);
        }
    }

    private ReceiverResponse ImportBundleExclusive(IReadOnlyDictionary<string, object?> bundle, ReceiverRequest r)
    {
        var dir = Path.GetDirectoryName(_storePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        using var store = HealthStore.OpenForWriting(_storePath);
        store.InitSchema();
        store.SeedKnowledge();
        store.SeedProtocols();

        if (r.Path == "/v1/record")
        {
            r.Headers.TryGetValue("x-klarbefund-report", out var reportId);
            var (stored, parsed) = store.ReceiveReport(bundle, reportId);
            _log($"report {parsed.ReportId}: {stored} values");
            return ReceiverResponse.Json(201, new
            {
                stored,
                skipped = parsed.Unmapped.Select(s => s.ToJson()).ToArray(),
                hubReady = parsed.HubReady
            });
        }

        var (wearStored, wearSkipped) = store.ReceiveWearables(bundle);
        _log($"wearables: {wearStored} weekly values");
        return ReceiverResponse.Json(201, new
        {
            stored = wearStored,
            skipped = wearSkipped.Select(s => s.ToJson()).ToArray()
        });
    }

    public static bool IsBusy(Exception ex)
    {
        var msg = ex.ToString().ToLowerInvariant();
        return msg.Contains("lock", StringComparison.Ordinal)
            || msg.Contains("internal error", StringComparison.Ordinal);
    }
}
