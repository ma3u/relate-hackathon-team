#nullable enable

using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace Klarbefund.Windows.HealthGraphReceiver;

/// <summary>
/// Embedded Kestrel HTTPS receiver implementing every pairing &amp; PR #40 security invariant:
/// P-384 TLS 1.2+, pre-TLS private-IP &amp; connection limit gate (32 total / 8 per IP),
/// head-only Bearer auth refusal with body discard, 10 s header deadline, 120 s body deadline,
/// 60 s idle close, and 10 MiB max body size.
/// </summary>
public sealed class KestrelReceiverServer : IAsyncDisposable
{
    public static readonly TimeSpan HeadDeadline = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan BodyDeadline = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);

    private readonly ReceiverCore _core;
    private readonly ReceiverIdentity _identity;
    private WebApplication? _app;
    private X509Certificate2? _serverCert;

    public ConnectionLimit Limit { get; } = new(total: 32, perAddress: 8);
    public int Port { get; private set; }

    public KestrelReceiverServer(ReceiverCore core, ReceiverIdentity identity)
    {
        _core = core;
        _identity = identity;
    }

    public async Task<int> StartAsync(IPAddress? bindAddress = null, int preferredPort = 8787, CancellationToken ct = default)
    {
        if (_app is not null)
            throw new InvalidOperationException("Receiver server is already running.");

        var addr = bindAddress ?? IPAddress.Any;
        int[] candidates = preferredPort > 0
            ? [preferredPort, 8788, 8789, 8790, 8791, 8792, 8793, 8794, 8795, 8796, 8797, 0]
            : [0];

        Exception? lastError = null;
        foreach (var candidate in candidates.Distinct())
        {
            try
            {
                return await StartOnPortAsync(addr, candidate, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (candidate != 0)
            {
                lastError = ex;
            }
        }

        throw new IOException($"Could not bind Kestrel receiver on any candidate port: {lastError?.Message}", lastError);
    }

    private async Task<int> StartOnPortAsync(IPAddress addr, int port, CancellationToken ct)
    {
        _serverCert?.Dispose();
        _serverCert = _identity.CreateServerCertificate();

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.RequestHeadersTimeout = HeadDeadline;
            kestrel.Limits.KeepAliveTimeout = IdleTimeout;
            kestrel.Limits.MaxRequestBodySize = null; // Enforced explicitly after head auth check.

            kestrel.Listen(addr, port, listen =>
            {
                // Enforce private-network admission + connection quotas BEFORE TLS work starts.
                listen.Use(next => async connection =>
                {
                    var remoteIp = (connection.RemoteEndPoint as IPEndPoint)?.Address.ToString();
                    if (!NetworkHelpers.IsPrivate(remoteIp) || !Limit.TryAcquire(remoteIp!))
                    {
                        connection.Abort();
                        return;
                    }
                    try
                    {
                        await next(connection).ConfigureAwait(false);
                    }
                    finally
                    {
                        Limit.Release(remoteIp!);
                    }
                });

                listen.UseHttps(_serverCert, https =>
                {
                    https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
                });
            });
        });

        var app = builder.Build();
        app.Run(HandleHttpAsync);

        try
        {
            await app.StartAsync(ct).ConfigureAwait(false);
            var serverAddresses = app.Urls
                .Select(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) ? uri.Port : 0)
                .FirstOrDefault(p => p > 0);
            Port = serverAddresses > 0 ? serverAddresses : port;
            _app = app;
            return Port;
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task HandleHttpAsync(HttpContext context)
    {
        var method = context.Request.Method;
        var path = context.Request.Path.Value ?? "/";
        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var h in context.Request.Headers)
            headers[h.Key.ToLowerInvariant()] = h.Value.ToString();

        var remoteIp = context.Connection.RemoteIpAddress?.ToString();
        var refused = _core.Refusal(method, path, headers, remoteIp);
        if (refused is not null)
        {
            _core.LogRefused(method, path, remoteIp, refused);
            await WriteResponseAsync(context, refused, closeConnection: true).ConfigureAwait(false);
            await context.Response.CompleteAsync().ConfigureAwait(false);
            return;
        }

        if (context.Request.ContentLength is > ReceiverCore.MaxWireBytes)
        {
            var tooBig = ReceiverResponse.Json(413, new { error = "a FHIR Bundle up to 10 MB is required" });
            await WriteResponseAsync(context, tooBig, closeConnection: true).ConfigureAwait(false);
            await context.Response.CompleteAsync().ConfigureAwait(false);
            return;
        }

        byte[] bodyBytes;
        try
        {
            bodyBytes = await ReadBoundedBodyAsync(context.Request.Body, context.RequestAborted).ConfigureAwait(false);
        }
        catch (BodyTooLargeException)
        {
            var tooBig = ReceiverResponse.Json(413, new { error = "a FHIR Bundle up to 10 MB is required" });
            await WriteResponseAsync(context, tooBig, closeConnection: true).ConfigureAwait(false);
            await context.Response.CompleteAsync().ConfigureAwait(false);
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var req = new ReceiverRequest(method, path, headers, remoteIp, bodyBytes);
        var response = await _core.HandleAsync(req, context.RequestAborted).ConfigureAwait(false);
        await WriteResponseAsync(context, response, closeConnection: false).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadBoundedBodyAsync(Stream stream, CancellationToken requestAborted)
    {
        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        deadlineCts.CancelAfter(BodyDeadline);

        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, deadlineCts.Token).ConfigureAwait(false);
            if (read == 0)
                break;
            if (ms.Length + read > ReceiverCore.MaxWireBytes)
                throw new BodyTooLargeException();
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static async Task WriteResponseAsync(HttpContext context, ReceiverResponse response, bool closeConnection)
    {
        context.Response.StatusCode = response.Status;
        context.Response.ContentType = response.Sealed ? "application/octet-stream" : "application/json";
        if (response.Sealed)
            context.Response.Headers[SealedExchange.HeaderName] = "1";
        context.Response.Headers["Server"] = "RelateHealthGraph/2 (Windows)";
        context.Response.ContentLength = response.Body.Length;
        if (closeConnection)
            context.Response.Headers.Connection = "close";
        await context.Response.Body.WriteAsync(response.Body).ConfigureAwait(false);
        await context.Response.Body.FlushAsync().ConfigureAwait(false);
    }

    public async Task StopAsync()
    {
        if (_app is { } app)
        {
            _app = null;
            try { await app.StopAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            await app.DisposeAsync().ConfigureAwait(false);
        }
        _serverCert?.Dispose();
        _serverCert = null;
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private sealed class BodyTooLargeException : Exception;
}
