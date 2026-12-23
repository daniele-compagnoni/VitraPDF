using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Serilog;
using VitraPdf.Core;
using VitraPdf.Library;
using VitraPdf.RenderHost;
using Windows.UI;

namespace VitraPdf.App.Reader;

/// <summary>The side panel: thumbnails, outline, bookmarks and search results.</summary>
public sealed partial class ReaderView
{
    private readonly Dictionary<Image, CancellationTokenSource> _thumbnailRequests = [];
    private readonly HashSet<int> _openEntries = [];
    private IReadOnlyList<OutlineEntry>? _outline;

    private static readonly (string Name, Color Colour)[] BookmarkColours =
    [
        ("", Colors.Transparent),
        ("Red", Color.FromArgb(255, 0xD1, 0x43, 0x3A)),
        ("Amber", Color.FromArgb(255, 0xD9, 0x9A, 0x1E)),
        ("Green", Color.FromArgb(255, 0x3E, 0x8E, 0x5A)),
        ("Blue", Color.FromArgb(255, 0x3F, 0x6F, 0xC4)),
    ];

    private void OnPanelClick(object sender, RoutedEventArgs e) => ShowPanel(PanelButton.IsChecked == true);

    private void TogglePanel() => ShowPanel(PanelButton.IsChecked != true);

    private void ShowPanel(bool show)
    {
        PanelButton.IsChecked = show;
        SidePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        // Resize the pages now, so that a scroll asked for next is worked out for the new width.
        Scroller.UpdateLayout();
        FillPanel();
    }

    private void OnPanelTab(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) => FillPanel();

    /// <summary>Fills whichever list is in front.</summary>
    private void FillPanel()
    {
        if (Thumbs is null || PanelEmpty is null) return; // still being built
        var tab = PanelTabs.SelectedItem;
        bool pages = tab == PagesTab, outline = tab == OutlineTab, marks = tab == MarksTab, results = tab == ResultsTab, notes = tab == NotesTab;
        NotesList.Visibility = notes ? Visibility.Visible : Visibility.Collapsed;
        Thumbs.Visibility = pages ? Visibility.Visible : Visibility.Collapsed;
        OutlineList.Visibility = outline ? Visibility.Visible : Visibility.Collapsed;
        MarksList.Visibility = marks ? Visibility.Visible : Visibility.Collapsed;
        ResultsList.Visibility = results ? Visibility.Visible : Visibility.Collapsed;
        AddEntryButton.Visibility = outline && _pages.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PanelEmpty.Visibility = Visibility.Collapsed;
        Thumbs.Items.Clear();
        if (SidePanel.Visibility != Visibility.Visible || _pages.Count == 0) return;

        if (pages)
        {
            for (int i = 0; i < _pages.Count; i++) Thumbs.Items.Add(i); // only visible rows get controls
            SelectThumbnail();
        }
        else if (outline) ShowOutline();
        else if (marks) ShowBookmarks();
        else if (notes) ListMarks();
        else if (_hits.Count == 0) Empty("NoResults");
    }

    private void Empty(string text)
    {
        PanelEmpty.Text = Strings.Get(text);
        PanelEmpty.Visibility = Visibility.Visible;
    }

    // ---- thumbnails ----

    /// <summary>Follows the page being read, unless several have been picked out to work on.</summary>
    private void SelectThumbnail()
    {
        if (Thumbs.Items.Count <= _current || Thumbs.SelectedItems.Count > 1) return;
        Thumbs.SelectedIndex = _current;
        Thumbs.ScrollIntoView(Thumbs.SelectedItem);
    }

    private void Select(IReadOnlyList<int> pages)
    {
        if (Thumbs.Items.Count == 0 || pages.Count == 0) return;
        Thumbs.SelectedItems.Clear();
        foreach (var page in pages)
            if (page < Thumbs.Items.Count) Thumbs.SelectedItems.Add(Thumbs.Items[page]);
        Thumbs.ScrollIntoView(Thumbs.Items[Math.Min(pages[0], Thumbs.Items.Count - 1)]);
    }

    private void OnThumbnailClick(object sender, ItemClickEventArgs e)
    {
        // With Ctrl or Shift the click is choosing pages, not asking to go to one.
        if (!Held(Windows.System.VirtualKey.Control) && !Held(Windows.System.VirtualKey.Shift)) GoTo((int)e.ClickedItem);
    }

    private void OnThumbnailContainer(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer.ContentTemplateRoot is not PageThumbnail row) return;
        if (_thumbnailRequests.Remove(row.Image, out var old)) old.Cancel();
        row.Image.Source = null;
        if (!args.InRecycleQueue && args.Item is int page && page < _pages.Count) LoadThumbnail(row, page, args.ItemContainer);
    }

    private async void LoadThumbnail(PageThumbnail row, int page, SelectorItem container)
    {
        var image = row.Image;
        if (_thumbnailRequests.Remove(image, out var old)) old.Cancel();

        var size = _pages[page].Turned(_turn);
        var (document, source) = Drawn(page);
        var (sourceSize, turn) = (SourceSize(_slots[page]), TurnOf(page));
        row.Show(page + 1, size.Height / size.Width);
        AutomationProperties.SetName(container, string.Format(Strings.Get("PageName"), page + 1));

        var cancel = new CancellationTokenSource();
        _thumbnailRequests[image] = cancel;
        try
        {
            var bitmap = await Bitmaps.ThumbnailAsync(document, source, sourceSize, RenderPriority.Thumbnail, cancel.Token, turn, _colours);
            if (!cancel.IsCancellationRequested) image.Source = bitmap;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Log.Warning("A thumbnail could not be rendered: {Error}", error.GetType().Name);
        }
    }

    // ---- the document's outline ----

    private async void ShowOutline()
    {
        OutlineList.Items.Clear();
        var document = _document;
        _outline ??= await Program.Renderer.OutlineAsync(document);
        if (_disposed || document != _document || PanelTabs.SelectedItem != OutlineTab) return;
        ListOutline();
    }

    /// <summary>Lists the entries whose parents are open.</summary>
    private void ListOutline()
    {
        OutlineList.Items.Clear();
        _listed.Clear();
        var model = OutlineModel();
        PanelEmpty.Visibility = Visibility.Collapsed;
        if (model.Count == 0) Empty("NoOutline");
        var outline = model.Select(item => new OutlineEntry(item.Title, item.Depth, item.Source < 0 ? -1 : ViewOf(item.Source, item.Page),
            item.Source == 0 && item.Original >= 0 && item.Original < _outline!.Count ? _outline[item.Original].Top : 0)).ToArray();
        int closedBelow = int.MaxValue;
        for (int i = 0; i < outline.Length; i++)
        {
            var entry = outline[i];
            if (entry.Depth > closedBelow) continue;
            bool parent = i + 1 < outline.Length && outline[i + 1].Depth > entry.Depth;
            bool open = _openEntries.Contains(i);
            closedBelow = parent && !open ? entry.Depth : int.MaxValue;

            var row = new PanelRow(entry.Title, indent: entry.Depth) { Item = entry };
            int index = i;
            var chevron = new Button
            {
                Content = new FontIcon { Glyph = open ? "\uE70D" : "\uE76C", FontSize = 10 },
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 4, 6, 4),
                VerticalAlignment = VerticalAlignment.Top,
                Opacity = parent ? 1 : 0,
                IsEnabled = parent,
            };
            AutomationProperties.SetName(chevron, Strings.Get(open ? "Collapse" : "Expand"));
            // On an entry with nothing under it, the button only keeps the text lined up.
            if (!parent) AutomationProperties.SetAccessibilityView(chevron, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            chevron.Click += (_, _) =>
            {
                if (!_openEntries.Remove(index)) _openEntries.Add(index);
                ListOutline();
            };
            row.Lead(chevron);
            row.ContextFlyout = OutlineMenu(index);
            OutlineList.Items.Add(row);
        }
    }

    private void OnOutlineClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not PanelRow { Item: OutlineEntry entry } row) return;
        _outlineAt = OutlineList.Items.IndexOf(row);
        if (entry.Page >= 0) JumpInto(entry.Page, entry.Top);
    }

    /// <summary>Jumps to a height on a page given as a fraction of the unturned page.</summary>
    private void JumpInto(int page, float top) =>
        Jump(new Place(page, new NormRect(0, top, 0, top).Turned(TurnOf(page)).Top is var turned && (TurnOf(page) & 1) == 0 ? turned : 0));

    // ---- personal bookmarks ----

    private void ShowBookmarks()
    {
        MarksList.Items.Clear();
        if (_record == 0 || Program.Library is not { } library) return;
        var bookmarks = library.Bookmarks(_record);
        if (bookmarks.Count == 0 && _resume is null) Empty("NoBookmarks");
        else PanelEmpty.Visibility = Visibility.Collapsed;

        // Where the reader stopped last time, kept at the top for as long as this document stays open.
        if (_resume is { } left && FromStored(left.Page) is var resumePage and >= 0)
        {
            var back = new PanelRow(Strings.Get("BookmarkResume"), string.Format(Strings.Get("PageName"), resumePage + 1)) { Item = new Place(resumePage, left.Down) };
            back.Lead(new FontIcon { Glyph = "", FontSize = 12, Margin = new Thickness(0, 4, 8, 0), VerticalAlignment = VerticalAlignment.Top });
            MarksList.Items.Add(back);
        }

        foreach (var bookmark in bookmarks)
        {
            int now = FromStored(bookmark.Page);
            if (now < 0) continue; // its page is deleted, and not yet saved away
            var pageName = string.Format(Strings.Get("PageName"), now + 1);
            // An unrenamed bookmark is already called by its page.
            var detail = string.Join(" · ", new[] { bookmark.Name == pageName ? "" : pageName, bookmark.Note }.Where(part => part.Length > 0));
            var row = new PanelRow(bookmark.Name, detail.Length > 0 ? detail : null) { Item = bookmark };
            row.Lead(new Ellipse
            {
                Width = 8,
                Height = 8,
                Margin = new Thickness(0, 6, 8, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Fill = new SolidColorBrush(BookmarkColours.FirstOrDefault(c => c.Name == bookmark.Colour).Colour),
            });

            var menu = new MenuFlyout();
            var edit = new MenuFlyoutItem { Text = Strings.Get("BookmarkEdit") };
            edit.Click += (_, _) => EditBookmark(bookmark);
            var delete = new MenuFlyoutItem { Text = Strings.Get("BookmarkDelete") };
            delete.Click += (_, _) =>
            {
                Guard(() => library.RemoveBookmark(bookmark.Id));
                ShowBookmarks();
            };
            menu.Items.Add(edit);
            menu.Items.Add(delete);
            row.ContextFlyout = menu;
            MarksList.Items.Add(row);
        }
    }

    private void OnBookmarkClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PanelRow { Item: Place resume }) Jump(resume);
        else if (e.ClickedItem is PanelRow { Item: Bookmark bookmark } && FromStored(bookmark.Page) is var page and >= 0) Jump(new Place(page, bookmark.Down));
    }

    private void OnBookmarkButton(object sender, RoutedEventArgs e) => AddBookmark();

    /// <summary>A bookmark here, called by the section it is in, else by the words at that spot, else by its page.</summary>
    private async void AddBookmark()
    {
        if (_record == 0 || _layout is null || Program.Library is not { } library) return;
        var here = Here();
        int page = _current, stored = ToStored(page);
        if (stored < 0)
        {
            Tell(InfoBarSeverity.Informational, "SaveBeforeBookmark");
            return;
        }
        double down = here.Page == page ? here.Down : 0;
        // Words and the outline are read from the file, which a quarter-turned page shows sideways.
        if ((TurnOf(page) & 1) != 0) down = 0;
        var name = await NameBookmarkAsync(page, stored, down);
        if (_disposed) return;
        Guard(() => library.AddBookmark(_record, stored, down, name));
        PanelTabs.SelectedItem = MarksTab;
        ShowPanel(true);
    }

    private async Task<string> NameBookmarkAsync(int page, int stored, double down)
    {
        var plain = string.Format(Strings.Get("PageName"), page + 1);
        try
        {
            _outline ??= await Program.Renderer.OutlineAsync(_document);
            var text = await TextOfAsync(page);
            return BookmarkNames.Suggest(_outline, stored, down, text, plain);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
        {
            Log.Warning("A bookmark could not be named from the page: {Error}", error.GetType().Name);
            return plain;
        }
    }

    private async void EditBookmark(Bookmark bookmark)
    {
        var name = new TextBox { Header = Strings.Get("BookmarkName"), Text = bookmark.Name };
        var colour = new ComboBox { Header = Strings.Get("BookmarkColour"), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (key, _) in BookmarkColours) colour.Items.Add(Strings.Get("Colour" + key));
        colour.SelectedIndex = Math.Max(Array.FindIndex(BookmarkColours, c => c.Name == bookmark.Colour), 0);
        var note = new TextBox { Header = Strings.Get("BookmarkNote"), Text = bookmark.Note, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 96 };
        var fields = new StackPanel { Spacing = 8 };
        fields.Children.Add(name);
        fields.Children.Add(colour);
        fields.Children.Add(note);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = Strings.Get("BookmarkEdit"),
            Content = fields,
            PrimaryButtonText = Strings.Get("Save"),
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || Program.Library is not { } library) return;

        var changed = bookmark with
        {
            Name = name.Text.Trim().Length > 0 ? name.Text.Trim() : bookmark.Name,
            Colour = BookmarkColours[Math.Max(colour.SelectedIndex, 0)].Name,
            Note = note.Text.Trim().ReplaceLineEndings(" "),
        };
        Guard(() => library.UpdateBookmark(changed));
        ShowBookmarks();
    }
}
