using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VitraPdf.App.Views;

/// <summary>Stands in for the reader until Phase 3 draws the pages.</summary>
internal sealed partial class DocumentView : UserControl
{
    public DocumentView(string path)
    {
        var file = new FileInfo(path);
        var panel = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(32),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        void Add(string text, string? style = null)
        {
            var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, IsTextSelectionEnabled = true };
            if (style is not null) block.Style = (Style)Application.Current.Resources[style];
            panel.Children.Add(block);
        }

        panel.Children.Add(new FontIcon { Glyph = "", FontSize = 48 });
        Add(file.Name, "SubtitleTextBlockStyle");
        Add(file.DirectoryName ?? "");
        Add(file.Exists ? Size(file.Length) : Strings.Get("FileMissing"));
        Add(Strings.Get("ViewerLater"));
        Content = panel;
    }

    private static string Size(long bytes) =>
        bytes < 1_000_000 ? $"{bytes / 1000.0:F0} kB" : $"{bytes / 1_000_000.0:F1} MB";
}
