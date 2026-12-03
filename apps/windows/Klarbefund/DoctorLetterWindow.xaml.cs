#nullable enable

using Klarbefund.Windows.AppCore;
using Klarbefund.Windows.HealthGraph;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Klarbefund.Windows.App;

public sealed partial class DoctorLetterWindow : Window
{
    private readonly AppController _controller;
    private readonly DoctorLetterViewModel _vm;
    private readonly List<string> _variantRiskIds = [string.Empty];
    private bool _initializing = true;
    private bool _closed;

    public DoctorLetterWindow(AppController controller)
    {
        _controller = controller;
        _vm = new DoctorLetterViewModel(controller.LanguageCode);
        InitializeComponent();
        AppWindow.Resize(new SizeInt32(1080, 860));

        PopulateControls();
        _initializing = false;

        _controller.StateChanged += OnControllerStateChanged;
        Closed += OnWindowClosed;
        _ = InitWebViewAndRenderAsync();
    }

    private void PopulateControls()
    {
        var lang = _vm.Language;
        Title = $"Klarbefund — {Strings.T("Doctor's letter", lang)}";
        CopyMarkdownButton.Content = Strings.T("Copy Markdown", lang);
        PrintButton.Content = Strings.T("Print…", lang);
        SavePdfButton.Content = Strings.T("Save as PDF…", lang);

        _variantRiskIds.Clear();
        _variantRiskIds.Add(string.Empty);
        VariantCombo.Items.Clear();
        VariantCombo.Items.Add(Strings.T("General practice", lang));

        foreach (var (id, name) in _controller.GetAvailableRisks(lang))
        {
            _variantRiskIds.Add(id);
            VariantCombo.Items.Add(name);
        }

        var selectedIdx = string.IsNullOrEmpty(_vm.SelectedRiskId) ? 0 : Math.Max(0, _variantRiskIds.IndexOf(_vm.SelectedRiskId));
        VariantCombo.SelectedIndex = selectedIdx;

        DetailCombo.Items.Clear();
        DetailCombo.Items.Add(Strings.T("Short", lang));
        DetailCombo.Items.Add(Strings.T("Full", lang));
        DetailCombo.SelectedIndex = _vm.Detail == DoctorLetterDetail.Brief ? 0 : 1;

        LangCombo.SelectedIndex = lang == "de" ? 0 : 1;
    }

    private void OnControllerStateChanged()
    {
        if (!_controller.IsUnlocked && !_closed)
            DispatcherQueue.TryEnqueue(Close);
    }

    private async Task InitWebViewAndRenderAsync()
    {
        try
        {
            var userDataDir = _controller.Paths.WebView2UserDataDirectory;
            Directory.CreateDirectory(userDataDir);
            var env = await CoreWebView2Environment.CreateWithOptionsAsync(
                browserExecutableFolder: null,
                userDataFolder: userDataDir,
                options: new CoreWebView2EnvironmentOptions());

            await LetterWebView.EnsureCoreWebView2Async(env);
            if (_closed || LetterWebView.CoreWebView2 is not { } core)
                return;

            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.NavigationStarting += (_s, args) =>
            {
                if (!args.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
                    && !args.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    args.Cancel = true;
                }
            };
            core.NewWindowRequested += (_s, args) => args.Handled = true;

            RefreshLetter();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || _closed)
            return;

        var newLang = (LangCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "en";
        var langChanged = !string.Equals(newLang, _vm.Language, StringComparison.Ordinal);

        _vm.Language = newLang;
        _vm.Detail = DetailCombo.SelectedIndex == 1 ? DoctorLetterDetail.Full : DoctorLetterDetail.Brief;

        var idx = VariantCombo.SelectedIndex;
        _vm.SelectedRiskId = idx > 0 && idx < _variantRiskIds.Count ? _variantRiskIds[idx] : null;

        if (langChanged)
        {
            _initializing = true;
            PopulateControls();
            _initializing = false;
        }

        RefreshLetter();
    }

    private void RefreshLetter()
    {
        if (_closed) return;
        _vm.Refresh(_controller);
        if (LetterWebView.CoreWebView2 is { } core && !string.IsNullOrEmpty(_vm.CurrentHtml))
            core.NavigateToString(_vm.CurrentHtml);
    }

    private void OnCopyMarkdownClicked(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_vm.CurrentMarkdown))
            return;
        var pkg = new DataPackage();
        pkg.SetText(_vm.CurrentMarkdown);
        Clipboard.SetContent(pkg);
        StatusText.Text = Strings.T("Markdown copied", _vm.Language);
    }

    private void OnPrintClicked(object sender, RoutedEventArgs e)
    {
        LetterWebView.CoreWebView2?.ShowPrintUI(CoreWebView2PrintDialogKind.System);
    }

    private async void OnSavePdfClicked(object sender, RoutedEventArgs e)
    {
        if (LetterWebView.CoreWebView2 is not { } core)
            return;

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = $"klarbefund-letter-{_vm.Language}-{DateTimeOffset.Now:yyyy-MM-dd}",
        };
        picker.FileTypeChoices.Add("PDF", [".pdf"]);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

        var file = await picker.PickSaveFileAsync();
        if (file is null || _closed)
            return;

        try
        {
            var settings = core.Environment.CreatePrintSettings();
            settings.Orientation = CoreWebView2PrintOrientation.Portrait;
            settings.PageWidth = 8.27;  // A4 width in inches (210mm)
            settings.PageHeight = 11.69; // A4 height in inches (297mm)
            settings.ShouldPrintBackgrounds = true;
            settings.ShouldPrintHeaderAndFooter = false;
            settings.MarginTop = 0.2;
            settings.MarginBottom = 0.2;
            settings.MarginLeft = 0.2;
            settings.MarginRight = 0.2;

            var ok = await core.PrintToPdfAsync(file.Path, settings);
            StatusText.Text = ok ? Strings.T("PDF saved", _vm.Language) : "Could not export PDF.";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        _controller.StateChanged -= OnControllerStateChanged;
        try
        {
            if (LetterWebView.CoreWebView2 is { } core)
                await core.Profile.ClearBrowsingDataAsync();
            LetterWebView.Close();
        }
        catch
        {
            // Ignore teardown errors during window close.
        }
    }
}
