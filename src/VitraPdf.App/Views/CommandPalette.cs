using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VitraPdf.Core;
using Windows.System;

namespace VitraPdf.App.Views;

/// <summary>Something the palette can do.</summary>
/// <param name="Words">Also matched, besides the name.</param>
internal sealed record PaletteEntry(string Name, Action Run, string Detail = "", string Words = "");

/// <summary>Any action or file by name, over the window.</summary>
internal sealed partial class CommandPalette : Grid
{
    private const int MostShown = 40;

    private readonly TextBox _box = new();
    private readonly ListView _list = new() { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true, MaxHeight = 360 };
    private readonly List<PaletteEntry> _commands = [], _files = [];
    private List<PaletteEntry> _shown = [];
    private Func<string, PaletteEntry>? _otherwise;
    private Control? _back;
    private int _version;

    public CommandPalette()
    {
        Visibility = Visibility.Collapsed;
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(80, 0, 0, 0));
        Tapped += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, this)) Close();
        };

        _box.PlaceholderText = Strings.Get("PaletteSearch");
        AutomationProperties.SetName(_box, Strings.Get("PaletteSearch"));
        AutomationProperties.SetName(_list, Strings.Get("PaletteResults"));
        _box.TextChanged += (_, _) => Filter();
        _box.PreviewKeyDown += OnKey;
        _list.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is FrameworkElement { Tag: int at }) Run(at);
        };
        _list.PreviewKeyDown += OnKey;

        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(_box);
        content.Children.Add(_list);
        var card = new Border
        {
            Child = content,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            MaxWidth = 600,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(24, 72, 24, 24),
        };
        card.Style = (Style)Application.Current.Resources["PaletteCardStyle"];
        Children.Add(card);
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    /// <param name="files">Read while the palette is already open.</param>
    /// <param name="otherwise">An entry for whatever was typed, offered last.</param>
    public async void Open(IReadOnlyList<PaletteEntry> commands, Func<IReadOnlyList<PaletteEntry>> files, Func<string, PaletteEntry> otherwise)
    {
        _back = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as Control;
        int version = ++_version;
        _commands.Clear();
        _commands.AddRange(commands);
        _files.Clear();
        _otherwise = otherwise;
        _box.Text = "";
        Visibility = Visibility.Visible;
        Filter();
        _box.Focus(FocusState.Programmatic);

        var found = await Task.Run(files);
        if (version != _version || !IsOpen) return;
        _files.AddRange(found);
        Filter();
    }

    public void Close(bool restoreFocus = true)
    {
        if (!IsOpen) return;
        Visibility = Visibility.Collapsed;
        _list.Items.Clear();
        if (restoreFocus) _back?.Focus(FocusState.Programmatic);
        _back = null;
    }

    private void Filter()
    {
        var typed = _box.Text.Trim();
        if (typed.Length == 0) _shown = _commands.Take(MostShown).ToList();
        else
        {
            _shown = _commands.Concat(_files)
                .Select(e => (Entry: e, Score: Matching.Score(typed, e.Words.Length > 0 ? $"{e.Name} {e.Words}" : e.Name)))
                .Where(e => e.Score is not null)
                .OrderByDescending(e => e.Score)
                .Take(MostShown)
                .Select(e => e.Entry)
                .ToList();
            if (_otherwise is not null) _shown.Add(_otherwise(typed));
        }

        _list.Items.Clear();
        for (int i = 0; i < _shown.Count; i++)
        {
            var entry = _shown[i];
            var row = new Grid { Tag = i, ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = entry.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            var detail = new TextBlock { Text = entry.Detail, FontSize = 12, Opacity = 0.7, MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            SetColumn(detail, 1);
            row.Children.Add(detail);
            AutomationProperties.SetName(row, entry.Detail.Length > 0 ? $"{entry.Name}, {entry.Detail}" : entry.Name);
            _list.Items.Add(row);
        }
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        int count = _list.Items.Count;
        if (e.Key == VirtualKey.Escape) Close();
        else if (e.Key == VirtualKey.Enter) Run(_list.SelectedIndex);
        else if (e.Key == VirtualKey.Down && count > 0) Choose((_list.SelectedIndex + 1) % count);
        else if (e.Key == VirtualKey.Up && count > 0) Choose((_list.SelectedIndex - 1 + count) % count);
        else if (e.Key == VirtualKey.Tab) _box.Focus(FocusState.Keyboard); // stays in the palette
        else return;
        e.Handled = true;

        void Choose(int at)
        {
            _list.SelectedIndex = at;
            _list.ScrollIntoView(_list.Items[at]);
        }
    }

    private void Run(int at)
    {
        if (at < 0 || at >= _shown.Count) return;
        var entry = _shown[at];
        Close();
        entry.Run();
    }
}
