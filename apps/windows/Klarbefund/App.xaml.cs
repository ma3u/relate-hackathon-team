#nullable enable

using Klarbefund.Windows.AppCore;
using Microsoft.UI.Xaml;

namespace Klarbefund.Windows.App;

public partial class App : Application
{
    public static AppController Controller { get; } = new();

    private MainWindow? _mainWindow;

    public App()
    {
        InitializeComponent();
        // Every seal here is synchronous: the process may end as soon as a handler returns, and an
        // awaited seal (Kestrel's StopAsync first) would never reach Seal.Close.
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            SealQuietly();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, _) => SealQuietly();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => SealQuietly();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _mainWindow = new MainWindow(Controller);
        // AppWindow.Closing comes before the window goes and WinUI ends the process with the last
        // window: the graph is ciphertext before the close goes on. Closed covers a programmatic close.
        _mainWindow.AppWindow.Closing += (_, _) => SealQuietly();
        _mainWindow.Closed += (_, _) => SealQuietly();
        _mainWindow.Activate();
    }

    private static void SealQuietly()
    {
        try
        {
            Controller.SealNow();
        }
        catch
        {
            // Nothing else to do on the way out; SealNow reports a failed seal in Problem.
        }
    }
}
