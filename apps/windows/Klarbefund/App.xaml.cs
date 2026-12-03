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
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            _ = Controller.StopAndSealAsync();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _mainWindow = new MainWindow(Controller);
        _mainWindow.Closed += async (_, _) => await Controller.StopAndSealAsync();
        _mainWindow.Activate();
    }
}
