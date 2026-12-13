using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VitraPdf.Library;

namespace VitraPdf.App.Views;

/// <summary>One document to carry on reading: its page, its name and how far through it is.</summary>
internal sealed partial class HomeCard : StackPanel
{
    public HomeCard(RecentDocument document)
    {
        Document = document;
        Width = 168;
        Spacing = 4;
        Margin = new Thickness(0, 0, 0, 8);

        var name = Path.GetFileName(document.Path);
        int page = Math.Clamp(document.Page + 1, 1, Math.Max(document.PageCount, 1));
        var progress = string.Format(Strings.Get("PageOf"), page, document.PageCount);

        var paper = new Grid { Height = 216, Background = new SolidColorBrush(Colors.White) };
        paper.Children.Add(Picture);
        Children.Add(paper);
        Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        Children.Add(new TextBlock { Text = progress, Opacity = 0.7, FontSize = 12 });
        Children.Add(new ProgressBar { Maximum = Math.Max(document.PageCount, 1), Value = page });

        AutomationProperties.SetName(this, $"{name}, {progress}");
        ToolTipService.SetToolTip(this, document.Path);
    }

    public RecentDocument Document { get; }

    public Image Picture { get; } = new() { Stretch = Stretch.Uniform };
}
