using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VitraPdf.Core;
using VitraPdf.Library;

namespace VitraPdf.App.Views;

/// <summary>One document in the list, and among duplicates the heading of its group.</summary>
internal sealed class LibraryEntry(LibraryItem item, string? heading = null)
{
    public LibraryItem Item { get; set; } = item;

    public string? Heading { get; } = heading;
}

/// <summary>A row of the library list. The list reuses rows as it scrolls.</summary>
public sealed partial class LibraryRow : Grid
{
    private readonly TextBlock _heading, _name, _details, _snippet, _tags, _state;

    public LibraryRow()
    {
        Padding = new Thickness(0, 8, 0, 8);
        ColumnSpacing = 12;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _heading = Line(12, 1);
        _heading.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _heading.Margin = new Thickness(0, 0, 0, 6);
        SetColumnSpan(_heading, 3);
        Children.Add(_heading);

        var paper = new Grid { Width = 48, Height = 64, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(Colors.White) };
        paper.Children.Add(Picture);
        SetRow(paper, 1);
        Children.Add(paper);

        _name = Line(14, 1);
        _details = Line(12, 1);
        _snippet = Line(12, 2);
        _tags = Line(12, 1);
        _details.Opacity = _tags.Opacity = 0.75;
        var text = new StackPanel();
        text.Children.Add(_name);
        text.Children.Add(_details);
        text.Children.Add(_snippet);
        text.Children.Add(_tags);
        SetRow(text, 1);
        SetColumn(text, 1);
        Children.Add(text);

        _state = Line(12, 1);
        _state.HorizontalAlignment = HorizontalAlignment.Right;
        _state.Opacity = 0.75;
        SetRow(_state, 1);
        SetColumn(_state, 2);
        Children.Add(_state);
    }

    public Image Picture { get; } = new() { Stretch = Stretch.Uniform };

    /// <summary>The document shown now.</summary>
    internal long Id { get; private set; }

    private static TextBlock Line(double size, int lines) => new()
    {
        FontSize = size,
        MaxLines = lines,
        TextWrapping = lines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    internal void Show(LibraryEntry entry)
    {
        var item = entry.Item;
        Id = item.Id;
        var name = Path.GetFileName(item.Path);

        var details = new List<string>();
        if (item.Title.Length > 0 && !item.Title.Equals(Path.GetFileNameWithoutExtension(name), StringComparison.OrdinalIgnoreCase))
            details.Add(item.Title);
        if (item.Author.Length > 0) details.Add(item.Author);
        if (item.Year > 0) details.Add(item.Year.ToString());
        if (item.PageCount > 0) details.Add(string.Format(Strings.Get(item.PageCount == 1 ? "OnePage" : "PagesCount"), item.PageCount));
        details.Add(Path.GetDirectoryName(item.Path) ?? "");

        var state = new List<string>();
        if (item.Missing) state.Add(Strings.Get("StateMissing"));
        else if (item.Index != IndexStatus.Done) state.Add(Strings.Get("Index" + item.Index));
        if (item.Status != ReadingStatus.None) state.Add(Strings.Get("Status" + item.Status));
        if (item.Favourite) state.Add("★");

        _heading.Text = entry.Heading ?? "";
        _heading.Visibility = entry.Heading is null ? Visibility.Collapsed : Visibility.Visible;
        _name.Text = name;
        _details.Text = string.Join(" · ", details);
        _snippet.Text = item.Page >= 0 ? string.Format(Strings.Get("SnippetAt"), item.Page + 1, item.Snippet) : "";
        _snippet.Visibility = item.Page >= 0 ? Visibility.Visible : Visibility.Collapsed;
        _tags.Text = string.Join(", ", item.Tags);
        _tags.Visibility = item.Tags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _state.Text = string.Join("  ", state);

        ToolTipService.SetToolTip(this, item.Path);
        AutomationProperties.SetName(this, string.Join(", ", new[] { entry.Heading, name, _details.Text, _snippet.Text, _tags.Text,
            item.Favourite ? Strings.Get("StateFavourite") : null, _state.Text.Replace("★", "") }.Where(t => !string.IsNullOrWhiteSpace(t))));
    }
}
