using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using VitraPdf.Core;

namespace VitraPdf.App.Views;

/// <summary>What VitraPDF does, a few lines at a time, with a button to try each thing.</summary>
public sealed partial class GuideView : UserControl
{
    private readonly Dictionary<string, FrameworkElement> _headings = [];

    public GuideView()
    {
        InitializeComponent();
        var jumps = new List<Button>();
        foreach (var chapter in GuideContent.Chapters)
        {
            var jump = new Button { Content = Strings.Get(GuideContent.ChapterTitle(chapter)), HorizontalAlignment = HorizontalAlignment.Stretch };
            var id = chapter.Id;
            jump.Click += (_, _) =>
            {
                Search.Text = "";
                if (_headings.TryGetValue(id, out var heading)) heading.StartBringIntoView();
            };
            jumps.Add(jump);
        }
        Chapters.ItemsSource = jumps;
        Show("");
    }

    /// <summary>The reader asked to do something, to try what a topic describes.</summary>
    public event Action<GuideAction>? TryRequested;

    public event EventHandler? TourRequested;

    private void OnTour(object sender, RoutedEventArgs e) => TourRequested?.Invoke(this, EventArgs.Empty);

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Show(sender.Text.Trim());

    /// <summary>Lays out the whole guide, or only what matches what was typed.</summary>
    private void Show(string typed)
    {
        Body.Children.Clear();
        _headings.Clear();
        if (typed.Length == 0)
        {
            foreach (var chapter in GuideContent.Chapters)
            {
                var heading = new StackPanel { Spacing = 2, Margin = new Thickness(0, 12, 0, 0) };
                var title = new TextBlock { Text = Strings.Get(GuideContent.ChapterTitle(chapter)), FontSize = 24, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Georgia") };
                AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
                heading.Children.Add(title);
                heading.Children.Add(new TextBlock { Text = Strings.Get(GuideContent.ChapterPromise(chapter)), Style = (Style)Resources["GuideMuted"] });
                Body.Children.Add(heading);
                _headings[chapter.Id] = heading;
                foreach (var topic in chapter.Topics) Body.Children.Add(Card(chapter, topic));
            }
            return;
        }
        var found = GuideContent.Search(typed, Strings.Get).ToList();
        if (found.Count == 0)
        {
            Body.Children.Add(new TextBlock { Text = Strings.Get("GuideNoResults"), Style = (Style)Resources["GuideMuted"] });
            return;
        }
        foreach (var (chapter, topic) in found) Body.Children.Add(Card(chapter, topic));
    }

    private Border Card(GuideChapter chapter, GuideTopic topic)
    {
        var panel = new StackPanel { Spacing = 6 };
        var title = new TextBlock { Text = Strings.Get(GuideContent.TopicTitle(chapter, topic)), FontWeight = FontWeights.SemiBold, FontSize = 16 };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level3);
        panel.Children.Add(title);
        panel.Children.Add(new TextBlock { Text = Strings.Get(GuideContent.TopicBody(chapter, topic)), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        if (topic.Keys.Length > 0 || topic.Try != GuideAction.None)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 4, 0, 0) };
            if (topic.Try != GuideAction.None)
            {
                var action = topic.Try;
                var button = new Button { Content = Strings.Get("GuideTry") };
                AutomationProperties.SetName(button, $"{Strings.Get("GuideTry")}: {Strings.Get(GuideContent.TopicTitle(chapter, topic))}");
                button.Click += (_, _) => TryRequested?.Invoke(action);
                row.Children.Add(button);
            }
            if (topic.Keys.Length > 0)
                row.Children.Add(new Border
                {
                    Style = (Style)Resources["KeyChip"],
                    Child = new TextBlock { Text = topic.Keys, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), FontSize = 12 },
                });
            panel.Children.Add(row);
        }
        return new Border { Style = (Style)Resources["GuideCard"], Child = panel };
    }
}
