#nullable enable

using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Klarbefund.Windows.AppCore;
using Klarbefund.Windows.HealthGraphReceiver;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using WinRT.Interop;

namespace Klarbefund.Windows.App;

public sealed partial class MainWindow : Window
{
    private readonly AppController _controller;
    private Graph3DWindow? _graph3DWindow;
    private DoctorLetterWindow? _doctorLetterWindow;
    private AnamnesisWindow? _anamnesisWindow;
    private McpCapabilitiesWindow? _capabilitiesWindow;
    private byte[]? _lastQrBytes;
    private bool _suppressLanguageChange;

    public MainWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();
        AppWindow.Resize(new SizeInt32(1240, 820));

        _controller.StateChanged += OnControllerStateChanged;
        Closed += OnMainWindowClosed;
        AiClientSelector.SelectionChanged += (_s, _e) => UpdateStep5AiControls();

        ApplyTextsAndState();
        ApplyStep5ControlsState();

        // Automatically run Windows Hello unlock + unseal on launch.
        DispatcherQueue.TryEnqueue(async () => await TryUnlockAsync("open health graph"));
    }

    private void OnControllerStateChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyTextsAndState();
            ApplyStep5ControlsState();
        });
    }

    private async Task TryUnlockAsync(string reason)
    {
        UnlockButton.IsEnabled = false;
        UnlockProgressRing.IsActive = true;
        UnlockProgressRing.Visibility = Visibility.Visible;
        try
        {
            await _controller.UnlockAndStartAsync(reason).ConfigureAwait(true);
        }
        finally
        {
            UnlockProgressRing.IsActive = false;
            UnlockProgressRing.Visibility = Visibility.Collapsed;
            UnlockButton.IsEnabled = true;
            ApplyTextsAndState();
            ApplyStep5ControlsState();
        }
    }

    private async void OnUnlockClicked(object sender, RoutedEventArgs e)
    {
        await TryUnlockAsync("unlock health graph");
    }

    private void CloseChildWindows()
    {
        _graph3DWindow?.Close();
        _graph3DWindow = null;
        _doctorLetterWindow?.Close();
        _doctorLetterWindow = null;
        _anamnesisWindow?.Close();
        _anamnesisWindow = null;
        _capabilitiesWindow?.Close();
        _capabilitiesWindow = null;
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        _controller.StateChanged -= OnControllerStateChanged;
        CloseChildWindows();
    }

    private async void OnLockClicked(object sender, RoutedEventArgs e)
    {
        CloseChildWindows();
        await _controller.LockByUserAsync().ConfigureAwait(true);
        ApplyTextsAndState();
        ApplyStep5ControlsState();
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLanguageChange) return;
        if (LanguageComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            _controller.LanguageChoice = tag switch
            {
                "German" => AppLanguageChoice.German,
                "English" => AppLanguageChoice.English,
                _ => AppLanguageChoice.Auto,
            };
            ApplyTextsAndState();
            ApplyStep5ControlsState();
        }
    }

    private void OnCopyLinkClicked(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_controller.Link)) return;
        var pkg = new DataPackage();
        pkg.SetText(_controller.Link);
        Clipboard.SetContent(pkg);
        CopiedNoticeText.Text = Strings.T("Pairing link copied", _controller.LanguageCode);
        CopiedNoticeText.Visibility = Visibility.Visible;
    }

    private async void OnAllowFirewallClicked(object sender, RoutedEventArgs e)
    {
        // One UAC prompt; the controller reports a No or a failure in FirewallStatus.
        FirewallButton.IsEnabled = false;
        try
        {
            await _controller.AllowOnPrivateNetworkAsync().ConfigureAwait(true);
        }
        finally
        {
            FirewallButton.IsEnabled = true;
        }
        ApplyTextsAndState();
    }

    private async void OnNewPairingCodeClicked(object sender, RoutedEventArgs e)
    {
        var lang = _controller.LanguageCode;
        var dialog = new ContentDialog
        {
            Title = Strings.T("Make a new pairing code?", lang),
            Content = Strings.T("The code shown now stops working, and so does any phone paired with it. Scan the new code on your phone, then switch on again what it should send. Your health graph stays as it is.", lang),
            PrimaryButtonText = Strings.T("New pairing code", lang),
            CloseButtonText = Strings.T("Cancel", lang),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            CopiedNoticeText.Visibility = Visibility.Collapsed;
            await _controller.PairAgainAsync().ConfigureAwait(true);
        }
    }

    private void OnOpen3DClicked(object sender, RoutedEventArgs e)
    {
        if (!_controller.IsUnlocked || !_controller.Counts.HasData)
            return;

        if (_graph3DWindow is not null)
        {
            _graph3DWindow.Activate();
            return;
        }

        _graph3DWindow = new Graph3DWindow(_controller);
        _graph3DWindow.Closed += (_, _) => _graph3DWindow = null;
        _graph3DWindow.Activate();
    }

    private void OnAiClientChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateAiPreviewText(_controller.LanguageCode);

    private void ApplyTextsAndState()
    {
        var lang = _controller.LanguageCode;
        Title = Strings.T("Klarbefund for Windows", lang);
        HeaderTitleText.Text = Strings.T("Klarbefund for Windows", lang);
        HeaderSubtitleText.Text = Strings.T("Your lab reports and wearable data in one health graph, on this PC. Encrypted, local, no cloud.", lang);

        _suppressLanguageChange = true;
        LanguageComboBox.SelectedIndex = _controller.LanguageChoice switch
        {
            AppLanguageChoice.English => 1,
            AppLanguageChoice.German => 2,
            _ => 0,
        };
        _suppressLanguageChange = false;

        LockButtonLabel.Text = Strings.T("Lock & seal graph", lang);
        UnlockButtonLabel.Text = Strings.T("Unlock with Windows Hello", lang);
        LockedHeadlineText.Text = Strings.T("Your health graph is sealed", lang);
        LockedBodyText.Text = Strings.T("Encrypted with AES-256-GCM while locked. Unlock with Windows Hello to start the receiver and explore your graph.", lang);
        LockedBackendText.Text = string.IsNullOrEmpty(_controller.HelloStatus)
            ? $"Key protection: {_controller.KeyProtectionBackend}"
            : $"{_controller.HelloStatus} · Key protection: {_controller.KeyProtectionBackend}";

        if (!string.IsNullOrEmpty(_controller.Problem))
        {
            ProblemInfoBar.Message = _controller.Problem;
            ProblemInfoBar.IsOpen = true;
        }
        else
        {
            ProblemInfoBar.IsOpen = false;
        }

        var unlocked = _controller.IsUnlocked;
        LockButton.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;
        LockOverlayPanel.Visibility = unlocked ? Visibility.Collapsed : Visibility.Visible;
        StepsContainer.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;

        FooterNoticeText.Text = Strings.T("Not a medical device: help to understand your data and prepare questions for your doctor.", lang);
        HowItWorksLink.Content = Strings.T("How it works", lang);

        if (!unlocked)
        {
            QrImage.Source = null;
            _lastQrBytes = null;
            return;
        }

        // Step 1 copy + QR
        Step1TitleText.Text = Strings.T("Pair your phone", lang);
        CopyLinkButtonText.Text = Strings.T("Copy pairing link", lang);
        CopyLinkButton.IsEnabled = !string.IsNullOrEmpty(_controller.Link);
        NewPairingCodeButton.Content = Strings.T("New pairing code…", lang);
        NewPairingCodeButton.IsEnabled = _controller.QrPngBytes is not null;

        PairStep1Line.Text = "1. " + StripMarkdownBold(Strings.T("On your Android phone or iPhone, open **Klarbefund**.", lang));
        PairStep2Line.Text = "2. " + StripMarkdownBold(Strings.T("More (…) → **Export to my PC (Relate)**.", lang));
        PairStep3Line.Text = "3. " + StripMarkdownBold(Strings.T("Scan this code, then tap **Send everything now**.", lang));

        var endpoint = _controller.Port > 0 ? $"{_controller.Address}:{_controller.Port}" : _controller.Address;
        LanNoticeText.Text = Strings.Format("Phone and PC need the same Wi-Fi. The connection is TLS-encrypted and pinned to this PC ({0}).", lang, endpoint);
        // Issue #75: Windows has the hybrid key exchange with ML-KEM, but ships it turned off.
        var mlKem = TransportSecurity.ReceiverOffersMlKem;
        KeyExchangeText.Text = mlKem
            ? Strings.T("Key exchange with the new NIST standard (ML-KEM).", lang)
            : TransportSecurity.SetByPolicy
                ? Strings.Format("Key exchange without the new NIST standard (ML-KEM). A Windows policy sets this on your PC: whoever manages it can put {0} first.", lang, TransportSecurity.HybridGroup)
                : Strings.Format("Key exchange without the new NIST standard (ML-KEM). Windows 11 24H2 or later can do it once you turn it on: run in PowerShell as administrator: {0}", lang, TransportSecurity.EnableCommand);
        KeyExchangeText.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
            mlKem ? "TextFillColorSecondaryBrush" : "SystemFillColorCautionBrush"];
        OldPairingText.Text = Strings.T("This pairing uses a certificate from an older version, on a 256-bit curve. For the stronger one (384 bits), make a new pairing code and scan it with your phone.", lang);
        OldPairingText.Visibility = _controller.PairingOnOldCurve ? Visibility.Visible : Visibility.Collapsed;
        FirewallStatusText.Text = _controller.FirewallStatus;
        FirewallButton.Content = Strings.T("Allow on private networks…", lang);
        FirewallButton.Visibility = _controller.FirewallRuleMissing ? Visibility.Visible : Visibility.Collapsed;
        PublicNetworkInfoBar.Title = Strings.T("This network is Public", lang);
        PublicNetworkInfoBar.Message = Strings.T("Windows treats this Wi-Fi as a public network, and Klarbefund opens its port only on private networks. If you trust this Wi-Fi, set it to Private in Settings → Network & internet; otherwise pair at home.", lang);
        PublicNetworkInfoBar.IsOpen = _controller.OnPublicNetwork;

        if (_controller.LastReceived is { } receivedAt)
        {
            ReceiveStatusIcon.Glyph = "\uE73E";
            ReceiveStatusText.Text = Strings.Format("Data received {0}", lang, receivedAt.LocalDateTime.ToString("g", CultureInfo.CurrentCulture));
        }
        else
        {
            ReceiveStatusIcon.Glyph = "\uE701";
            ReceiveStatusText.Text = Strings.T("Waiting for your phone…", lang);
        }

        UpdateQrImage(_controller.QrPngBytes);

        // Step 2 counts & actions
        Step2TitleText.Text = Strings.T("Your health graph", lang);
        var c = _controller.Counts;
        CountReportsNum.Text = c.Reports.ToString(CultureInfo.CurrentCulture);
        CountValuesNum.Text = c.Values.ToString(CultureInfo.CurrentCulture);
        CountWeeksNum.Text = c.Weeks.ToString(CultureInfo.CurrentCulture);
        CountCodesNum.Text = c.Codes.ToString(CultureInfo.CurrentCulture);
        CountRangesNum.Text = c.Ranges.ToString(CultureInfo.CurrentCulture);

        CountReportsLabel.Text = Strings.T("lab reports", lang);
        CountValuesLabel.Text = Strings.T("lab values", lang);
        CountWeeksLabel.Text = Strings.T("wearable weeks", lang);
        CountCodesLabel.Text = Strings.T("LOINC codes", lang);
        CountRangesLabel.Text = Strings.T("reference ranges", lang);

        SealSummaryText.Text = Strings.Format("Sealed with AES-256-GCM while Klarbefund is locked or closed; key protection: {0}.", lang, _controller.KeyProtectionBackend);
        StoreSummaryText.Text = Strings.T("Neo4j Relate, one file, inside this PC's local storage. Nothing is uploaded.", lang);

        Open3DButtonText.Text = Strings.T("Open 3D view", lang);
        Open3DButton.IsEnabled = c.HasData;
        DoctorLetterButton.Content = Strings.T("Doctor's letter (Step 5)", lang);
        AnamnesisButton.Content = Strings.T("Anamnesis (Step 5)", lang);

        RenderQuestions(c.Questions, lang);
        RenderActivity(_controller.Activity, lang);

        // Step 3 AI preview
        Step3TitleText.Text = Strings.T("Ask your AI", lang);
        UpdateAiPreviewText(lang);
        HelloSummaryText.Text = _controller.HelloStatus;
    }

    private void UpdateAiPreviewText(string lang)
    {
        AiStepInfoText.Text = Strings.T("Claude, ChatGPT, Gemini or a local model (LM Studio / Ollama) connect over read-only stdio MCP (configured in Step 5).", lang);
        var idx = AiClientSelector.SelectedIndex;
        AiPrivacyText.Text = idx == 3
            ? (lang == "de"
                ? "Lokales Modell (LM Studio / Ollama): Nichts verlässt diesen PC."
                : "Local model (LM Studio / Ollama): nothing leaves this PC.")
            : (lang == "de"
                ? "Cloud-KI liest über den lokalen Nur-Lese-MCP-Server nur die Zeilen, die Sie abfragen."
                : "Cloud AI clients read only queried rows through the local read-only MCP server.");
    }

    private void RenderQuestions(IReadOnlyList<QuestionForMeItem> questions, string lang)
    {
        if (questions.Count == 0)
        {
            QuestionsExpander.Visibility = Visibility.Collapsed;
            return;
        }

        QuestionsExpander.Visibility = Visibility.Visible;
        var concerns = questions.Count(q => q.Status == "yes");
        QuestionsExpander.Header = concerns == 0
            ? Strings.T("Guideline questions for you", lang)
            : Strings.Format("Guideline questions for you: {0}", lang, concerns);

        QuestionsListPanel.Children.Clear();
        foreach (var q in questions)
        {
            var statusText = q.Status switch
            {
                "yes" => Strings.T("concerns you", lang),
                "no" => Strings.T("not you", lang),
                "measured" => Strings.T("already measured", lang),
                _ => Strings.T("not known yet", lang),
            };
            var block = new StackPanel { Spacing = 2 };
            block.Children.Add(new TextBlock
            {
                Text = $"{q.Topic} · {statusText}",
                FontWeight = q.Status == "yes" ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
            });
            var detail = string.Join(". ", new[] { q.Why, q.Note }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (!string.IsNullOrEmpty(detail))
            {
                block.Children.Add(new TextBlock
                {
                    Text = detail,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(12, 0, 0, 0),
                });
            }
            QuestionsListPanel.Children.Add(block);
        }
        QuestionsFootnoteText.Text = Strings.T("German guideline first; another country's answer only for a reason. Open 3D view, Evidence, for the answers. Which fits you is a question for your doctor.", lang);
    }

    private void RenderActivity(IReadOnlyList<string> lines, string lang)
    {
        if (lines.Count == 0)
        {
            ActivityExpander.Visibility = Visibility.Collapsed;
            return;
        }
        ActivityExpander.Visibility = Visibility.Visible;
        ActivityExpander.Header = Strings.T("Activity", lang);
        ActivityListPanel.Children.Clear();
        foreach (var line in lines)
        {
            ActivityListPanel.Children.Add(new TextBlock
            {
                Text = line,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
            });
        }
    }

    private async void UpdateQrImage(byte[]? pngBytes)
    {
        if (pngBytes is null)
        {
            _lastQrBytes = null;
            QrImage.Source = null;
            QrProgressRing.IsActive = true;
            QrProgressRing.Visibility = Visibility.Visible;
            return;
        }

        if (_lastQrBytes is not null && pngBytes.AsSpan().SequenceEqual(_lastQrBytes))
            return;

        _lastQrBytes = pngBytes;
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(pngBytes.AsBuffer());
        stream.Seek(0);
        var bmp = new BitmapImage();
        await bmp.SetSourceAsync(stream);
        QrImage.Source = bmp;
        QrProgressRing.IsActive = false;
        QrProgressRing.Visibility = Visibility.Collapsed;
    }

    private void ApplyStep5ControlsState()
    {
        var lang = _controller.LanguageCode;
        var hasData = _controller.IsUnlocked && _controller.Counts.HasData;

        DoctorLetterButton.Content = Strings.T("Doctor's letter", lang);
        DoctorLetterButton.IsEnabled = hasData;
        AnamnesisButton.Content = Strings.T("Anamnesis", lang);
        AnamnesisButton.IsEnabled = _controller.IsUnlocked;

        UpdateStep5AiControls();
    }

    private AiClientKind SelectedAiClientKind() => AiClientSelector.SelectedIndex switch
    {
        1 => AiClientKind.ChatGpt,
        2 => AiClientKind.Gemini,
        3 => AiClientKind.Local,
        _ => AiClientKind.Claude,
    };

    private void UpdateStep5AiControls()
    {
        var lang = _controller.LanguageCode;
        var de = lang == "de";
        var kind = SelectedAiClientKind();
        var info = AiClientsSetup.GetInfo(kind, languageCode: lang);

        AiStepInfoText.Text = info.SetupHint;
        AiPrivacyText.Text = info.PrivacyHeadline;
        AiPrimaryActionButton.Content = info.PrimaryActionLabel;
        AiSecondaryActionButton.Content = kind == AiClientKind.Claude
            ? Strings.T("Save .mcpb extension…", lang)
            : Strings.T("Copy MCP JSON", lang);
        SaveSkillButton.Content = Strings.T("Add Klarbefund skill…", lang);
        SaveSkillButton.Visibility = kind == AiClientKind.Claude ? Visibility.Visible : Visibility.Collapsed;
        CapabilitiesButton.Content = Strings.T("What AI can do here", lang);

        SampleQuestionsExpander.Header = Strings.T("Ask questions like these", lang);
        SampleQuestionsPanel.Children.Clear();
        foreach (var q in AiClientsSetup.SampleQuestions)
        {
            var prompt = de ? q.PromptDe : q.PromptEn;
            var btn = new Button
            {
                Content = de ? q.TitleDe : q.TitleEn,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            btn.Click += (_s, _e) =>
            {
                CopyToClipboard(prompt);
                ShowAiFeedback(de ? "Beispiel-Frage kopiert" : "Sample question copied");
            };
            SampleQuestionsPanel.Children.Add(btn);
        }
    }

    private void OnDoctorLetterClicked(object sender, RoutedEventArgs e)
    {
        if (!_controller.IsUnlocked || !_controller.Counts.HasData)
            return;

        if (_doctorLetterWindow is not null)
        {
            _doctorLetterWindow.Activate();
            return;
        }

        var win = new DoctorLetterWindow(_controller);
        win.Closed += (_s, _e) => _doctorLetterWindow = null;
        _doctorLetterWindow = win;
        win.Activate();
    }

    private void OnAnamnesisClicked(object sender, RoutedEventArgs e)
    {
        if (!_controller.IsUnlocked)
            return;

        if (_anamnesisWindow is not null)
        {
            _anamnesisWindow.Activate();
            return;
        }

        var win = new AnamnesisWindow(_controller);
        win.Closed += (_s, _e) => _anamnesisWindow = null;
        _anamnesisWindow = win;
        win.Activate();
    }

    private void OnCapabilitiesClicked(object sender, RoutedEventArgs e)
    {
        if (_capabilitiesWindow is not null)
        {
            _capabilitiesWindow.Activate();
            return;
        }

        var win = new McpCapabilitiesWindow(_controller.LanguageCode);
        win.Closed += (_s, _e) => _capabilitiesWindow = null;
        _capabilitiesWindow = win;
        win.Activate();
    }

    private async void OnAiPrimaryActionClicked(object sender, RoutedEventArgs e)
    {
        var lang = _controller.LanguageCode;
        var kind = SelectedAiClientKind();
        var mcpExe = AiClientsSetup.ResolveMcpLaunchPath();
        var info = AiClientsSetup.GetInfo(kind, mcpExe, lang);

        try
        {
            if (kind == AiClientKind.Claude)
            {
                AiClientsSetup.WriteClaudeDesktopConfig(mcpExe);
                ShowAiFeedback(Strings.T("Claude Desktop configured (backup saved). Restart Claude Desktop.", lang));
            }
            else if (kind == AiClientKind.Local && info.DeepLinkUri is { } uri)
            {
                await Launcher.LaunchUriAsync(new Uri(uri));
            }
            else if (!string.IsNullOrEmpty(info.SetupCommand))
            {
                CopyToClipboard(info.SetupCommand);
                ShowAiFeedback(Strings.T("Setup command copied", lang));
            }
        }
        catch (Exception ex)
        {
            ShowAiFeedback(ex.Message);
        }
    }

    private async void OnAiSecondaryActionClicked(object sender, RoutedEventArgs e)
    {
        var lang = _controller.LanguageCode;
        var kind = SelectedAiClientKind();
        // The .mcpb packs the real files next to klarbefund-mcp.exe; configs use the stable alias.
        var mcpExe = AiClientsSetup.ResolveMcpExePath();
        var info = AiClientsSetup.GetInfo(kind, AiClientsSetup.ResolveMcpLaunchPath(), lang);

        if (kind == AiClientKind.Claude)
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.Desktop,
                SuggestedFileName = "Klarbefund-Health-Graph",
            };
            picker.FileTypeChoices.Add("Claude Desktop Extension", [".mcpb"]);
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;
            try
            {
                AiClientsSetup.BuildMcpbArchive(mcpExe, file.Path);
                ShowAiFeedback(lang == "de" ? ".mcpb-Erweiterung gespeichert" : ".mcpb extension saved");
            }
            catch (Exception ex)
            {
                ShowAiFeedback(ex.Message);
            }
            return;
        }

        CopyToClipboard(info.McpServersJson);
        ShowAiFeedback(Strings.T("MCP JSON copied", lang));
    }

    private async void OnSaveSkillClicked(object sender, RoutedEventArgs e)
    {
        var lang = _controller.LanguageCode;
        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.Downloads,
            SuggestedFileName = "klarbefund-anamnesis",
        };
        picker.FileTypeChoices.Add("ZIP archive", [".zip"]);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        try
        {
            SkillBundle.WriteZip(file.Path);
            ShowAiFeedback(Strings.T("Klarbefund skill saved", lang));
        }
        catch (Exception ex)
        {
            ShowAiFeedback(ex.Message);
        }
    }

    private void ShowAiFeedback(string message)
    {
        AiActionFeedbackText.Text = message;
        AiActionFeedbackText.Visibility = Visibility.Visible;
    }

    private static void CopyToClipboard(string text)
    {
        var pkg = new DataPackage();
        pkg.SetText(text);
        Clipboard.SetContent(pkg);
    }

    private static string StripMarkdownBold(string text) =>
        text.Replace("**", string.Empty, StringComparison.Ordinal);
}
