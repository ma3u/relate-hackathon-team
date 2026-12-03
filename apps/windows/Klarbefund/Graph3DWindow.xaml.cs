#nullable enable

using System.Text.Json;
using Klarbefund.Windows.AppCore;
using Klarbefund.Windows.HealthGraph;
using Microsoft.UI.Xaml;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;
using Windows.Storage.Streams;
using Windows.System;

namespace Klarbefund.Windows.App;

public sealed partial class Graph3DWindow : Window
{
    private readonly AppController _controller;
    private bool _closed;

    public Graph3DWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();

        var lang = _controller.LanguageCode;
        Title = $"Klarbefund — {Strings.T("Health graph in 3D", lang)}";
        LoadingLabel.Text = Title + "…";
        AppWindow.Resize(new SizeInt32(1380, 880));

        _controller.StateChanged += OnControllerStateChanged;
        Closed += OnWindowClosed;

        _ = InitializeAndLoadAsync();
    }

    private void OnControllerStateChanged()
    {
        if (!_controller.IsUnlocked && !_closed)
            DispatcherQueue.TryEnqueue(Close);
    }

    private async Task InitializeAndLoadAsync()
    {
        try
        {
            var stagingDir = await Task.Run(() => _controller.StageOfflineGraph3DDirectory()).ConfigureAwait(true);
            if (_closed) return;

            var userDataDir = _controller.Paths.WebView2UserDataDirectory;
            Directory.CreateDirectory(userDataDir);
            var env = await CoreWebView2Environment.CreateWithOptionsAsync(
                browserExecutableFolder: null,
                userDataFolder: userDataDir,
                options: new CoreWebView2EnvironmentOptions());

            await GraphWebView.EnsureCoreWebView2Async(env);
            if (_closed || GraphWebView.CoreWebView2 is not { } core)
                return;

            ConfigureHardenedWebView(core, stagingDir);
            core.Navigate(Graph3DOfflinePage.EntryUrl);
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            LoadingLabel.Text = $"Could not load offline 3D view: {ex.Message}";
        }
    }

    private void ConfigureHardenedWebView(CoreWebView2 core, string stagingDir)
    {
#if DEBUG
        core.Settings.AreDevToolsEnabled = true;
#else
        core.Settings.AreDevToolsEnabled = false;
#endif
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsBuiltInErrorPageEnabled = true;

        core.SetVirtualHostNameToFolderMapping(
            Graph3DOfflinePage.VirtualHostName,
            stagingDir,
            CoreWebView2HostResourceAccessKind.DenyCors);

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_s, args) =>
        {
            if (!Graph3DOfflinePage.IsAllowedWebViewRequest(args.Request.Uri))
            {
                args.Response = core.Environment.CreateWebResourceResponse(
                    new MemoryStream().AsRandomAccessStream(),
                    403,
                    "Forbidden",
                    "Content-Type: text/plain");
            }
        };

        core.NavigationStarting += (_s, args) =>
        {
            if (!Graph3DOfflinePage.IsAllowedWebViewRequest(args.Uri))
            {
                args.Cancel = true;
                if (Graph3DOfflinePage.IsSafeExternalHttpsUri(args.Uri, out var ext) && ext is not null)
                    _ = Launcher.LaunchUriAsync(ext);
            }
        };

        core.NewWindowRequested += (_s, args) =>
        {
            args.Handled = true;
            if (Graph3DOfflinePage.IsSafeExternalHttpsUri(args.Uri, out var ext) && ext is not null)
                _ = Launcher.LaunchUriAsync(ext);
        };

        core.WebMessageReceived += OnWebMessageReceived;
    }

    private async void OnWebMessageReceived(CoreWebView2 core, CoreWebView2WebMessageReceivedEventArgs args)
    {
        long msgId = 0;
        try
        {
            var raw = args.TryGetWebMessageAsString();
            if (string.IsNullOrWhiteSpace(raw)) return;
            var msg = JsonHelpers.ParseObject(raw);
            msgId = msg.GetLong("id") ?? 0;

            var payload = msg.GetObject("payload");
            var protocolId = payload?.GetNonEmptyText("protocol");
            var answers = payload?.GetObject("answers");

            Dictionary<string, object?> result;
            if (protocolId is null || answers is null)
            {
                result = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["ok"] = false,
                    ["error"] = "not a protocol's answers",
                };
            }
            else
            {
                result = await Task.Run(() => _controller.StoreProtocolFromView(protocolId, answers))
                    .ConfigureAwait(true);
            }

            if (msgId > 0 && !_closed)
            {
                var json = JsonHelpers.SerializeJson(result);
                await core.ExecuteScriptAsync($"window.__kbResolve({msgId}, {json});");
            }
        }
        catch (Exception ex)
        {
            if (msgId > 0 && !_closed)
            {
                var errJson = JsonSerializer.Serialize(ex.Message);
                await core.ExecuteScriptAsync($"window.__kbReject({msgId}, {errJson});");
            }
        }
    }

    private async void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        _controller.StateChanged -= OnControllerStateChanged;

        try
        {
            if (GraphWebView.CoreWebView2 is { } core)
            {
                core.WebMessageReceived -= OnWebMessageReceived;
                await core.Profile.ClearBrowsingDataAsync();
            }
            GraphWebView.Close();
        }
        catch
        {
            // Ignore WebView2 teardown failures during app exit.
        }

        AppPaths.TryDeleteDirectory(_controller.Paths.Graph3DStagingDirectory);
        AppPaths.TryDeleteDirectory(_controller.Paths.WebView2UserDataDirectory);
    }
}
