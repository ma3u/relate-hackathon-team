#nullable enable

using Klarbefund.Windows.AppCore;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Klarbefund.Windows.App;

public sealed partial class McpCapabilitiesWindow : Window
{
    public McpCapabilitiesWindow(string languageCode = "en")
    {
        InitializeComponent();
        AppWindow.Resize(new SizeInt32(920, 780));
        Title = $"Klarbefund — {Strings.T("What AI can do here", languageCode)}";

        BuildContent(languageCode);
    }

    private void BuildContent(string lang)
    {
        RootPanel.Children.Add(new TextBlock
        {
            Text = Strings.T("What AI can do here", lang),
            Style = (Style)Application.Current.Resources["TitleTextBlockStyle"],
        });

        RootPanel.Children.Add(new TextBlock
        {
            Text = "klarbefund-mcp.exe · MCP over local stdio · read-only Snapshot\\health.rl (<20s heartbeat) · Inbox\\ hand-off for confirmed writes · no HTTP server or cloud OAuth needed",
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.Wrap,
        });

        // Tools
        RootPanel.Children.Add(Header($"{Strings.T("Tools", lang)} ({McpCatalog.Tools.Count})"));
        foreach (var tool in McpCatalog.Tools)
        {
            var card = Card();
            var stack = new StackPanel { Spacing = 3 };
            stack.Children.Add(new TextBlock
            {
                Text = $"{tool.Title} ({tool.Name}) — {(tool.ReadOnlyHint ? "read-only" : "queues via Inbox")}",
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            });
            stack.Children.Add(new TextBlock
            {
                Text = tool.Description,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextWrapping = TextWrapping.Wrap,
            });
            card.Child = stack;
            RootPanel.Children.Add(card);
        }

        // Prompts (28 across 6 groups)
        RootPanel.Children.Add(Header($"{Strings.T("Prompts", lang)} ({McpCatalog.Prompts.Count})"));
        foreach (var group in McpCatalog.PromptGroups)
        {
            var expander = new Expander
            {
                Header = $"{group} ({McpCatalog.Prompts.Count(p => p.Group == group)})",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            var list = new StackPanel { Spacing = 6 };
            foreach (var p in McpCatalog.Prompts.Where(x => x.Group == group))
            {
                list.Children.Add(new TextBlock
                {
                    Text = $"{p.Title} ({p.Name}): {p.Description}",
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            expander.Content = list;
            RootPanel.Children.Add(expander);
        }

        // Guides (8 resources)
        RootPanel.Children.Add(Header($"{Strings.T("Guides", lang)} ({McpCatalog.Guides.Count})"));
        foreach (var guide in McpCatalog.Guides)
        {
            var expander = new Expander
            {
                Header = $"{guide.Title} — {guide.Uri}",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            expander.Content = new TextBlock
            {
                Text = guide.Content.Trim(),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            };
            RootPanel.Children.Add(expander);
        }

        // Security section
        RootPanel.Children.Add(Header(Strings.T("Security", lang)));
        var secCard = Card();
        secCard.Child = new TextBlock
        {
            Text =
                "• Plaintext health.rl is decrypted only while unlocked with Windows Hello and locked session; Lock, Sleep, or Close seals health.rl.sealed with AES-256-GCM and wipes Snapshot/ and Inbox/.\n"
                + "• klarbefund-mcp.exe connects strictly over local OS stdio pipes (no listening HTTP socket, no OAuth redirect risk) and opens only Snapshot\\health.rl read-only when Snapshot\\open is < 20s old.\n"
                + "• Cypher write keywords (CREATE, MERGE, SET, DELETE, DROP, CALL, LOAD, COPY) and multi-statement queries are rejected; rows are capped at 500.",
            TextWrapping = TextWrapping.Wrap,
        };
        RootPanel.Children.Add(secCard);
    }

    private static TextBlock Header(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
        Margin = new Thickness(0, 8, 0, 0),
    };

    private static Border Card() => new()
    {
        Padding = new Thickness(12),
        CornerRadius = new CornerRadius(10),
        Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
        BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
        BorderThickness = new Thickness(1),
    };
}
