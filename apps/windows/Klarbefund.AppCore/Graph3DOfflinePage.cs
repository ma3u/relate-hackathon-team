#nullable enable

using System.Net;
using System.Reflection;

namespace Klarbefund.Windows.AppCore;

/// <summary>
/// Prepares and validates the strictly offline WebView2 3D health graph bundle
/// (<c>scripts/graph3d.html</c> + bundled <c>scripts/vendor/3d-force-graph.min.js</c>),
/// enforcing <c>connect-src 'none'</c> and bridging <c>window.webkit.messageHandlers.klarbefund</c>
/// to WebView2's native host messaging.
/// </summary>
public static class Graph3DOfflinePage
{
    public const string VirtualHostName = "klarbefund.local";
    public const string EntryUrl = "https://klarbefund.local/index.html";
    public const string CdnScriptUrl = "https://cdn.jsdelivr.net/npm/3d-force-graph@1.80.1/dist/3d-force-graph.min.js";

    public const string ContentSecurityPolicy =
        "default-src 'none'; " +
        "script-src 'self' 'unsafe-inline'; " +
        "style-src 'unsafe-inline'; " +
        "img-src data: blob:; " +
        "font-src data:; " +
        "worker-src blob:; " +
        "connect-src 'none'; " +
        "base-uri 'none'; " +
        "form-action 'none'";

    public const string BridgeScript = """
        window.GRAPH3D_SAVE = { native: true };
        (function () {
          if (window.__kbBridgeReady) return;
          window.__kbBridgeReady = true;
          const pending = new Map();
          let nextId = 0;
          window.__kbResolve = function (id, result) {
            const entry = pending.get(id);
            if (!entry) return;
            pending.delete(id);
            entry.resolve(result);
          };
          window.__kbReject = function (id, message) {
            const entry = pending.get(id);
            if (!entry) return;
            pending.delete(id);
            entry.reject(new Error(message || 'native bridge error'));
          };
          window.webkit = window.webkit || {};
          window.webkit.messageHandlers = window.webkit.messageHandlers || {};
          window.webkit.messageHandlers.klarbefund = {
            postMessage: function (payload) {
              return new Promise(function (resolve, reject) {
                if (!window.chrome || !window.chrome.webview) {
                  resolve({ ok: false, error: 'WebView2 host unavailable' });
                  return;
                }
                const id = ++nextId;
                pending.set(id, { resolve: resolve, reject: reject });
                window.chrome.webview.postMessage(JSON.stringify({ id: id, payload: payload }));
              });
            }
          };
        })();
        """;

    public static string ReadBundledTemplate() =>
        ReadEmbeddedText("Klarbefund.Assets.graph3d.html");

    public static byte[] ReadBundledForceGraphScript() =>
        ReadEmbeddedBytes("Klarbefund.Assets.3d-force-graph.min.js");

    public static string MakeOfflineHtml(string pageHtml)
    {
        var rewritten = pageHtml.Replace(CdnScriptUrl, "3d-force-graph.min.js", StringComparison.Ordinal);
        if (rewritten.Contains("cdn.jsdelivr.net", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Offline 3D graph HTML still references a remote CDN.");

        var cspMeta = $"""<meta http-equiv="Content-Security-Policy" content="{ContentSecurityPolicy}">""";
        var headInject = $"<head>{cspMeta}<script>{BridgeScript}</script>";

        if (rewritten.Contains("<head>", StringComparison.OrdinalIgnoreCase))
            return rewritten.Replace("<head>", headInject, StringComparison.OrdinalIgnoreCase);

        return $"<!doctype html><html><head>{cspMeta}<script>{BridgeScript}</script></head><body>{rewritten}</body></html>";
    }

    public static string BuildMessageHtml(string text)
    {
        var safe = WebUtility.HtmlEncode(text);
        var html =
            $"<!doctype html><html><head><meta charset=\"utf-8\">" +
            $"<meta http-equiv=\"Content-Security-Policy\" content=\"{ContentSecurityPolicy}\"></head>" +
            $"<body style=\"background:#0b0d11;color:#e8e8e8;font:15px 'Segoe UI',sans-serif;padding:40px\">{safe}</body></html>";
        return html;
    }

    public static void StageFolder(string stagingDirectory, string html)
    {
        var dir = Path.GetFullPath(stagingDirectory);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "index.html"), html);
        File.WriteAllBytes(Path.Combine(dir, "3d-force-graph.min.js"), ReadBundledForceGraphScript());
    }

    public static bool IsAllowedWebViewRequest(string? uriText)
    {
        if (string.IsNullOrWhiteSpace(uriText))
            return false;
        if (uriText.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
            return true;
        if (uriText.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            || uriText.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (!Uri.TryCreate(uriText, UriKind.Absolute, out var uri))
            return false;
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!uri.Host.Equals(VirtualHostName, StringComparison.OrdinalIgnoreCase))
            return false;
        return uri.AbsolutePath is "/" or "/index.html" or "/3d-force-graph.min.js";
    }

    public static bool IsSafeExternalHttpsUri(string? uriText, out Uri? parsed)
    {
        parsed = null;
        if (!Uri.TryCreate(uriText, UriKind.Absolute, out var uri))
            return false;
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            return false;
        if (uri.Host.Equals(VirtualHostName, StringComparison.OrdinalIgnoreCase))
            return false;
        parsed = uri;
        return true;
    }

    private static string ReadEmbeddedText(string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new FileNotFoundException($"Missing embedded asset: {resourceName}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static byte[] ReadEmbeddedBytes(string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new FileNotFoundException($"Missing embedded asset: {resourceName}");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }
}
