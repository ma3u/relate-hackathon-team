#nullable enable

using Klarbefund.Windows.AppCore;
using Klarbefund.Windows.HealthGraph;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace Klarbefund.Windows.App;

public sealed partial class AnamnesisWindow : Window
{
    private readonly AppController _controller;
    private AnamnesisWorkspaceState _state = new();
    private string? _selectedProtocolId;
    private string _saveBannerText = string.Empty;
    private bool _saveBannerIsError;
    private bool _suppressNav;
    private bool _closed;

    public AnamnesisWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();
        AppWindow.Resize(new SizeInt32(1140, 840));

        _controller.StateChanged += OnControllerStateChanged;
        Closed += OnWindowClosed;

        ReloadWorkspace();
    }

    private void OnControllerStateChanged()
    {
        if (!_controller.IsUnlocked)
        {
            DispatcherQueue.TryEnqueue(Close);
        }
    }

    private void ReloadWorkspace()
    {
        var lang = _controller.LanguageCode;
        Title = $"Klarbefund — {Strings.T("Anamnesis", lang)}";
        SidebarTitleText.Text = Strings.T("Anamnesis", lang);
        ProtocolsHeaderText.Text = Strings.T("Protocols", lang);

        _state = AnamnesisWorkspaceState.Load(_controller, lang);
        DataValuesButton.Content = $"{Strings.T("From your values", lang)} ({_state.DataQuestions.Count})";

        _suppressNav = true;
        ProtocolsList.Items.Clear();
        foreach (var p in _state.Protocols)
        {
            var stack = new StackPanel { Spacing = 2, Margin = new Thickness(2, 4, 2, 4) };
            stack.Children.Add(new TextBlock
            {
                Text = p.Name,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            });
            if (!string.IsNullOrEmpty(p.LastAnsweredText))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = p.LastAnsweredText,
                    FontSize = 11.5,
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                });
            }
            ProtocolsList.Items.Add(new ListViewItem { Tag = p.Id, Content = stack });
        }

        if (_selectedProtocolId is not null)
        {
            var idx = _state.Protocols.ToList().FindIndex(p => p.Id == _selectedProtocolId);
            ProtocolsList.SelectedIndex = idx;
            if (idx < 0) _selectedProtocolId = null;
        }
        else
        {
            ProtocolsList.SelectedIndex = -1;
        }
        _suppressNav = false;

        RenderDetailPane();
    }

    private void OnSelectDataValues(object sender, RoutedEventArgs e)
    {
        _selectedProtocolId = null;
        _saveBannerText = string.Empty;
        _suppressNav = true;
        ProtocolsList.SelectedIndex = -1;
        _suppressNav = false;
        RenderDetailPane();
    }

    private void OnProtocolSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressNav) return;
        if (ProtocolsList.SelectedItem is ListViewItem item && item.Tag is string pid)
        {
            _selectedProtocolId = pid;
            _saveBannerText = string.Empty;
            RenderDetailPane();
        }
    }

    private void RenderDetailPane()
    {
        DetailPanel.Children.Clear();
        var lang = _controller.LanguageCode;

        if (!string.IsNullOrEmpty(_saveBannerText))
        {
            DetailPanel.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = _saveBannerIsError ? InfoBarSeverity.Error : InfoBarSeverity.Success,
                Message = _saveBannerText,
            });
        }

        if (_selectedProtocolId is null)
            RenderDataDrivenDetail(lang);
        else
        {
            var proto = _state.Protocols.FirstOrDefault(p => p.Id == _selectedProtocolId);
            if (proto is not null)
                RenderProtocolDetail(proto, lang);
        }
    }

    private void RenderDataDrivenDetail(string lang)
    {
        DetailPanel.Children.Add(new TextBlock
        {
            Text = Strings.T("From your values", lang),
            Style = (Style)Application.Current.Resources["TitleTextBlockStyle"],
        });

        if (_state.Findings.Count > 0)
        {
            DetailPanel.Children.Add(SectionHeader(Strings.T("Values that stand out", lang)));
            foreach (var f in _state.Findings)
            {
                var card = CreateCard();
                var sp = new StackPanel { Spacing = 3 };
                sp.Children.Add(new TextBlock { Text = f.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                if (!string.IsNullOrEmpty(f.Why))
                {
                    sp.Children.Add(new TextBlock
                    {
                        Text = f.Why,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                    });
                }
                card.Child = sp;
                DetailPanel.Children.Add(card);
            }
        }

        if (_state.KnownFacts.Count > 0)
        {
            DetailPanel.Children.Add(SectionHeader(Strings.T("Already answered from your data", lang)));
            foreach (var k in _state.KnownFacts)
            {
                var card = CreateCard();
                card.Child = new TextBlock
                {
                    Text = string.IsNullOrEmpty(k.Detail) ? k.Fact : $"{k.Fact} — {k.Detail}",
                    TextWrapping = TextWrapping.Wrap,
                };
                DetailPanel.Children.Add(card);
            }
        }

        DetailPanel.Children.Add(SectionHeader(Strings.T("Questions left", lang)));
        if (_state.DataQuestions.Count == 0)
        {
            DetailPanel.Children.Add(new TextBlock
            {
                Text = Strings.T("No open questions for these findings right now.", lang),
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        foreach (var q in _state.DataQuestions)
            DetailPanel.Children.Add(BuildQuestionCard("data", q, lang, onSelectionChanged: null));

        var saveBtn = new Button
        {
            Content = Strings.T("Save answers", lang),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        saveBtn.Click += (_s, _e) => OnSaveDataAnswers();
        DetailPanel.Children.Add(saveBtn);
    }

    private void RenderProtocolDetail(AnamnesisProtocolItem proto, string lang)
    {
        DetailPanel.Children.Add(new TextBlock
        {
            Text = proto.Name,
            Style = (Style)Application.Current.Resources["TitleTextBlockStyle"],
        });

        if (!string.IsNullOrEmpty(proto.Title))
        {
            DetailPanel.Children.Add(new TextBlock
            {
                Text = proto.Title,
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeights.SemiBold,
            });
        }

        if (!string.IsNullOrEmpty(proto.Why))
        {
            DetailPanel.Children.Add(new TextBlock
            {
                Text = proto.Why,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
        }

        DetailPanel.Children.Add(new TextBlock
        {
            Text = Strings.T("Stored answers are coded with SNOMED CT where a code exists.", lang),
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
            TextWrapping = TextWrapping.Wrap,
        });

        var scopeMap = _state.GetScopeCodeMap(proto.Id);
        foreach (var item in proto.Items)
        {
            if (!item.IsEnabled(scopeMap))
                continue;

            DetailPanel.Children.Add(BuildQuestionCard(proto.Id, item, lang, () =>
            {
                // Re-render conditional enableWhen items cleanly as options change.
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_closed && _selectedProtocolId == proto.Id)
                        RenderDetailPane();
                });
            }));
        }

        if (proto.Critical.Count > 0)
        {
            var noteBox = CreateCard();
            var stack = new StackPanel { Spacing = 4 };
            foreach (var line in proto.Critical)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "• " + line,
                    FontSize = 12,
                    Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            noteBox.Child = stack;
            DetailPanel.Children.Add(noteBox);
        }

        var saveBtn = new Button
        {
            Content = Strings.T("Save answers", lang),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        saveBtn.Click += (_s, _e) => OnSaveProtocolAnswers(proto);
        DetailPanel.Children.Add(saveBtn);
    }

    private Border BuildQuestionCard(string scope, AnamnesisQuestionState q, string lang, Action? onSelectionChanged)
    {
        var card = CreateCard();
        var stack = new StackPanel { Spacing = 8 };

        stack.Children.Add(new TextBlock
        {
            Text = q.Text,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });

        if (!string.IsNullOrEmpty(q.PrefillHint))
        {
            stack.Children.Add(new TextBlock
            {
                Text = Strings.Format("Prefilled from your graph: {0}", lang, q.PrefillHint),
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 22, 163, 74)),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        var currentCodes = _state.GetSelectedCodes(scope, q.Key);
        if (q.IsMonthInput)
        {
            var box = new TextBox
            {
                Header = Strings.T("Month (YYYY-MM)", lang),
                PlaceholderText = "2024-06",
                Text = _state.GetFreeText(scope, q.Key),
                MaxWidth = 220,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            box.TextChanged += (_s, _e) => _state.SetFreeText(scope, q.Key, box.Text);
            stack.Children.Add(box);
        }
        else if (q.IsMultiple)
        {
            foreach (var opt in q.Options)
            {
                var cb = new CheckBox
                {
                    Content = opt.Label,
                    IsChecked = currentCodes.Contains(opt.Code, StringComparer.Ordinal),
                };
                cb.Checked += (_s, _e) =>
                {
                    _state.ToggleMultiOption(scope, q.Key, opt.Code, true);
                    onSelectionChanged?.Invoke();
                };
                cb.Unchecked += (_s, _e) =>
                {
                    _state.ToggleMultiOption(scope, q.Key, opt.Code, false);
                    onSelectionChanged?.Invoke();
                };
                stack.Children.Add(cb);
            }
        }
        else
        {
            var radios = new RadioButtons();
            var selectedIdx = -1;
            for (var i = 0; i < q.Options.Count; i++)
            {
                var opt = q.Options[i];
                radios.Items.Add(new RadioButton { Content = opt.Label, Tag = opt.Code });
                if (currentCodes.Contains(opt.Code, StringComparer.Ordinal))
                    selectedIdx = i;
            }
            radios.SelectedIndex = selectedIdx;
            radios.SelectionChanged += (_s, _e) =>
            {
                if (radios.SelectedItem is RadioButton rb && rb.Tag is string code)
                {
                    _state.SetSingleOption(scope, q.Key, code);
                    onSelectionChanged?.Invoke();
                }
            };
            stack.Children.Add(radios);
        }

        if (!q.IsMonthInput)
        {
            var noteBox = new TextBox
            {
                PlaceholderText = Strings.T("Add your own words (optional)", lang),
                Text = _state.GetFreeText(scope, q.Key),
            };
            noteBox.TextChanged += (_s, _e) => _state.SetFreeText(scope, q.Key, noteBox.Text);
            stack.Children.Add(noteBox);
        }

        card.Child = stack;
        return card;
    }

    private void OnSaveDataAnswers()
    {
        var payload = _state.BuildDataAnswersPayload();
        if (payload.Count == 0)
            return;

        var res = _controller.StoreAnamnesisFromUi(payload);
        var ok = res.GetValueOrDefault("ok") as bool? == true;
        _saveBannerIsError = !ok;
        _saveBannerText = ok
            ? (res.GetValueOrDefault("message")?.ToString() ?? Strings.T("Saved to your health graph", _controller.LanguageCode))
            : (res.GetValueOrDefault("error")?.ToString() ?? "Error");
        ReloadWorkspace();
    }

    private void OnSaveProtocolAnswers(AnamnesisProtocolItem proto)
    {
        var payload = _state.BuildProtocolAnswersPayload(proto);
        if (payload.Count == 0)
            return;

        var res = _controller.StoreProtocolFromView(proto.Id, payload);
        var ok = res.GetValueOrDefault("ok") as bool? == true;
        _saveBannerIsError = !ok;
        _saveBannerText = ok
            ? (res.GetValueOrDefault("message")?.ToString() ?? Strings.T("Saved to your health graph", _controller.LanguageCode))
            : (res.GetValueOrDefault("error")?.ToString() ?? "Error");
        ReloadWorkspace();
    }

    private static TextBlock SectionHeader(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
        Margin = new Thickness(0, 6, 0, 0),
    };

    private static Border CreateCard() => new()
    {
        Padding = new Thickness(14),
        CornerRadius = new CornerRadius(10),
        Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
        BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
        BorderThickness = new Thickness(1),
    };

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _closed = true;
        _controller.StateChanged -= OnControllerStateChanged;
    }
}
