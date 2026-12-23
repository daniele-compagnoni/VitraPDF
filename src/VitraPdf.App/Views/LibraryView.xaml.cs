using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Serilog;
using VitraPdf.Core;
using VitraPdf.Library;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace VitraPdf.App.Views;

/// <summary>Everything kept: what is in watched folders and what was added, and finding it again.</summary>
public sealed partial class LibraryView : UserControl
{
    private enum PlaceKind { All, Fixed, Duplicates, Collection, Tag, Folder }

    /// <summary>A line of the left list: which documents it shows.</summary>
    private sealed record Place(PlaceKind Kind, string Name, LibraryQuery Query, string? Folder = null, Collection? Collection = null)
    {
        public (PlaceKind, string) Key => (Kind, Folder ?? Name);
    }

    private const int MostPictures = 300;

    private readonly Dictionary<long, WriteableBitmap?> _pictures = [];
    private readonly DispatcherQueueTimer _typing, _updates;
    private readonly List<Place> _places = [];
    private Place _place;
    private int _version; // a newer refresh makes an older one stop
    private bool _listening, _listingPlaces;

    public LibraryView()
    {
        InitializeComponent();
        NoticeLife.Attach(Notice);
        _place = new Place(PlaceKind.All, "", LibraryQuery.All);
        OrderBox.SelectedIndex = 0;

        _typing = DispatcherQueue.CreateTimer();
        _typing.Interval = TimeSpan.FromMilliseconds(200);
        _typing.IsRepeating = false;
        _typing.Tick += (_, _) => Refresh();

        // While files are being read, the list is brought up to date at most this often.
        _updates = DispatcherQueue.CreateTimer();
        _updates.Interval = TimeSpan.FromSeconds(2);
        _updates.IsRepeating = false;
        _updates.Tick += (_, _) =>
        {
            ListPlaces();
            Refresh();
        };

        Loaded += OnLoaded;

        var find = new KeyboardAccelerator { Key = VirtualKey.F, Modifiers = VirtualKeyModifiers.Control };
        find.Invoked += (_, args) =>
        {
            args.Handled = true;
            SearchBox.Focus(FocusState.Keyboard);
            SearchBox.SelectAll();
        };
        Root.KeyboardAccelerators.Add(find);
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }

    /// <summary>Searches the whole library for something typed elsewhere.</summary>
    internal void Search(string text)
    {
        if (_places.Count > 0)
        {
            _place = _places[0];
            _listingPlaces = true;
            Places.SelectedItem = Places.Items.Cast<ListViewItem>().FirstOrDefault(i => i.Tag is 0);
            _listingPlaces = false;
        }
        else _place = new Place(PlaceKind.All, "", LibraryQuery.All);
        SearchBox.Text = text;
        _typing.Stop();
        Refresh();
    }

    /// <summary>Documents were asked to be read, each at this page or -1 for where it was.</summary>
    public event Action<string, int>? OpenRequested;

    public event Action<IReadOnlyList<string>>? DeskRequested;

    /// <summary>Files were renamed or found again; desks may show them.</summary>
    public event Action? Repathed;

    /// <summary>Asked before a desk is read back from disk.</summary>
    public event Action? Repathing;

    /// <summary>Whether a document has a tab; its file is left alone then.</summary>
    internal Func<string, bool> IsOpen { get; set; } = _ => false;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (Program.Library is null)
        {
            Empty.Text = Strings.Get("LibraryUnavailable");
            return;
        }
        if (!_listening && Program.Indexer is { } indexer)
        {
            _listening = true;
            var queue = DispatcherQueue;
            indexer.Changed += waiting => ((App)Application.Current).Post(queue, () => OnIndexed(waiting));
        }
        ListPlaces();
        Refresh();
    }

    private void OnIndexed(int waiting)
    {
        ShowWaiting(waiting);
        if (!IsLoaded) return; // it reads afresh when shown
        if (waiting == 0)
        {
            _updates.Stop();
            ListPlaces();
            Refresh();
        }
        else if (!_updates.IsRunning) _updates.Start();
    }

    private void ShowWaiting(int waiting) =>
        Status.Text = waiting == 0 ? "" : string.Format(Strings.Get(waiting == 1 ? "IndexingOne" : "IndexingMany"), waiting);

    // ---- the left list ----

    private void ListPlaces()
    {
        if (Program.Library is not { } library) return;
        IReadOnlyList<Collection> collections = [];
        IReadOnlyList<string> tags = [], folders = [];
        Keep(() => (collections, tags, folders) = (library.Collections(), library.Tags(), library.Folders()));

        var places = new List<Place>
        {
            new(PlaceKind.All, Strings.Get("PlaceAll"), LibraryQuery.All),
            new(PlaceKind.Fixed, Strings.Get("PlaceFavourites"), new LibraryQuery(Favourite: true)),
            new(PlaceKind.Fixed, Strings.Get("StatusToRead"), new LibraryQuery(Status: ReadingStatus.ToRead)),
            new(PlaceKind.Fixed, Strings.Get("StatusReading"), new LibraryQuery(Status: ReadingStatus.Reading)),
            new(PlaceKind.Fixed, Strings.Get("StatusDone"), new LibraryQuery(Status: ReadingStatus.Done)),
            new(PlaceKind.Fixed, Strings.Get("PlaceMissing"), new LibraryQuery(Missing: true)),
            new(PlaceKind.Duplicates, Strings.Get("PlaceDuplicates"), LibraryQuery.All),
        };
        places.AddRange(collections.Select(c => new Place(PlaceKind.Collection, c.Name, c.Query ?? new LibraryQuery(Collection: c.Id), Collection: c)));
        places.AddRange(tags.Select(t => new Place(PlaceKind.Tag, t, new LibraryQuery(Tag: t))));
        places.AddRange(folders.Select(f => new Place(PlaceKind.Folder, Path.GetFileName(f) is { Length: > 0 } name ? name : f, LibraryQuery.All, Folder: f)));

        // The chosen one may be gone, or its saved search changed.
        _place = places.FirstOrDefault(p => p.Key == _place.Key) ?? places[0];
        if (places.SequenceEqual(_places) && Places.Items.Count > 0) return;
        _places.Clear();
        _places.AddRange(places);

        _listingPlaces = true;
        Places.Items.Clear();
        PlaceKind? last = null;
        foreach (var place in places)
        {
            var heading = place.Kind switch
            {
                PlaceKind.Collection => "HeadingCollections",
                PlaceKind.Tag => "HeadingTags",
                PlaceKind.Folder => "HeadingFolders",
                _ => null,
            };
            if (heading is not null && place.Kind != last) Places.Items.Add(Heading(Strings.Get(heading)));
            last = place.Kind;

            var text = place.Collection is { IsSmart: true } ? string.Format(Strings.Get("SmartName"), place.Name) : place.Name;
            var item = new ListViewItem { Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = places.IndexOf(place), MinHeight = 32 };
            if (place.Folder is not null) ToolTipService.SetToolTip(item, place.Folder);
            Places.Items.Add(item);
            if (place.Key == _place.Key) Places.SelectedItem = item;
        }
        _listingPlaces = false;

        static ListViewItem Heading(string text) => new()
        {
            Content = new TextBlock { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 12, Opacity = 0.75 },
            IsHitTestVisible = false,
            IsTabStop = false,
            MinHeight = 28,
            Margin = new Thickness(0, 10, 0, 0),
        };
    }

    private void OnPlaceChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_listingPlaces || Places.SelectedItem is not ListViewItem { Tag: int at }) return;
        _place = _places[at];
        Documents.SelectedItems.Clear();
        Refresh();
    }

    private void OnPlaceMenu(UIElement sender, ContextRequestedEventArgs args)
    {
        if (Above<ListViewItem>(args.OriginalSource) is not { Tag: int at } item || Program.Library is not { } library) return;
        var place = _places[at];
        var menu = new MenuFlyout();
        if (place.Folder is { } folder)
        {
            menu.Items.Add(Item("MenuOpenFolder", () => OpenFolder(folder)));
            menu.Items.Add(Item("MenuStopWatching", () => Change(() => library.RemoveFolder(folder))));
        }
        else if (place.Collection is { } collection) menu.Items.Add(Item("MenuDeleteCollection", () => Change(() => library.DeleteCollection(collection.Id))));
        else if (place.Kind == PlaceKind.Tag) menu.Items.Add(Item("MenuDeleteTag", () => Change(() => library.DeleteTag(place.Name))));
        else return;
        args.Handled = true;
        menu.ShowAt(item);
    }

    // ---- what is shown ----

    /// <summary>The place and what is typed, as one query: what a smart collection keeps.</summary>
    private LibraryQuery CurrentQuery()
    {
        var text = string.Join(' ', new[] { _place.Query.Text, SearchBox.Text.Trim() }.Where(t => t.Length > 0));
        return _place.Query with { Text = text };
    }

    private LibraryOrder Order => (LibraryOrder)Math.Max(OrderBox.SelectedIndex, 0);

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        _typing.Stop();
        _typing.Start();
    }

    private void OnSearchKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) SearchBox.Text = "";
        else if (e.Key is VirtualKey.Down or VirtualKey.Enter && Documents.Items.Count > 0)
        {
            if (Documents.SelectedIndex < 0) Documents.SelectedIndex = 0;
            (Documents.ContainerFromIndex(Documents.SelectedIndex) as Control)?.Focus(FocusState.Keyboard);
        }
        else return;
        e.Handled = true;
    }

    private void OnOrderChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_typing is not null) Refresh();
    }

    private async void Refresh()
    {
        if (Program.Library is not { } library) return;
        int version = ++_version;
        var place = _place;
        var query = CurrentQuery();
        var order = Order;
        SaveSearchButton.IsEnabled = query != LibraryQuery.All && place.Kind is not (PlaceKind.Duplicates or PlaceKind.Folder or PlaceKind.Collection);

        List<LibraryEntry> entries = [];
        try
        {
            entries = await Task.Run(() => Entries(library, place, query, order));
        }
        catch (Exception error) when (error is IOException or SqliteException)
        {
            Log.Warning("The library could not be read: {Error}", error.GetType().Name);
        }
        if (version != _version) return;
        Show(entries);

        Empty.Text = entries.Count > 0 ? "" : Strings.Get(query.Text.Length > 0 ? "NothingFound"
            : place.Kind == PlaceKind.Duplicates ? "NoDuplicates"
            : place.Kind == PlaceKind.All ? "LibraryEmpty" : "PlaceEmpty");
    }

    private static List<LibraryEntry> Entries(LibraryStore library, Place place, LibraryQuery query, LibraryOrder order)
    {
        if (place.Kind == PlaceKind.Duplicates)
        {
            var terms = SearchText.Terms(query.Text);
            return library.Duplicates()
                .Where(g => terms.Count == 0 || g.Documents.Any(d => terms.All(t => Matching.Contains(d.Path, t.Text))))
                .SelectMany(g => g.Documents.Select((d, i) => new LibraryEntry(d, i > 0 ? null : Strings.Get(g.SameFile ? "SameFile" : "SameWords"))))
                .ToList();
        }

        var found = library.Find(query, order);
        return found.Where(i => place.Folder is null || LibraryStore.IsUnder(i.Path, place.Folder))
            .Select(i => new LibraryEntry(i)).ToList();
    }

    private void Show(List<LibraryEntry> entries)
    {
        var shown = Documents.Items.Cast<LibraryEntry>().ToList();

        // The same documents in the same order: rows are updated where they are, so nothing jumps.
        if (shown.Select(e => (e.Item.Id, e.Heading)).SequenceEqual(entries.Select(e => (e.Item.Id, e.Heading))))
        {
            for (int i = 0; i < shown.Count; i++)
            {
                var before = shown[i].Item;
                shown[i].Item = entries[i].Item;
                if (before.PageCount != entries[i].Item.PageCount || before.Index != entries[i].Item.Index) _pictures.Remove(before.Id);
                if (Documents.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: LibraryRow row }) Fill(row, shown[i]);
            }
            return;
        }

        var chosen = Documents.SelectedItems.Cast<LibraryEntry>().Select(e => e.Item.Id).ToHashSet();
        Documents.Items.Clear();
        foreach (var entry in entries) Documents.Items.Add(entry);
        foreach (var entry in entries.Where(e => chosen.Contains(e.Item.Id))) Documents.SelectedItems.Add(entry);
    }

    private void OnRowNeeded(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.ItemContainer.ContentTemplateRoot is not LibraryRow row || args.Item is not LibraryEntry entry) return;
        Fill(row, entry);
        args.Handled = true;
    }

    private async void Fill(LibraryRow row, LibraryEntry entry)
    {
        row.Show(entry);
        long id = entry.Item.Id;
        if (_pictures.TryGetValue(id, out var cached))
        {
            row.Picture.Source = cached;
            return;
        }
        row.Picture.Source = null;
        if (Program.Library is not { } library) return;
        try
        {
            var cover = await Task.Run(() => library.Cover(id));
            WriteableBitmap? bitmap = null;
            if (cover is not null)
            {
                bitmap = new WriteableBitmap(cover.Width, cover.Height);
                using var pixels = bitmap.PixelBuffer.AsStream();
                pixels.Write(cover.Pixels);
            }
            if (_pictures.Count >= MostPictures) _pictures.Clear();
            // A file not read yet has no cover to remember.
            if (bitmap is not null || entry.Item.Index != IndexStatus.Pending) _pictures[id] = bitmap;
            if (row.Id == id) row.Picture.Source = bitmap; // the row may show another by now
        }
        catch (Exception error) when (error is IOException or SqliteException or InvalidDataException)
        {
            Log.Warning("A cover could not be read: {Error}", error.GetType().Name);
        }
    }

    // ---- helpers ----

    /// <summary>Makes a change to the library, then shows it as it is now.</summary>
    private void Change(Action change)
    {
        Keep(change);
        ListPlaces();
        Refresh();
    }

    private static void Keep(Action work)
    {
        try
        {
            work();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException)
        {
            Log.Warning("The library could not be used: {Error}", error.GetType().Name);
        }
    }

    private static MenuFlyoutItem Item(string name, Action action)
    {
        var item = new MenuFlyoutItem { Text = Strings.Get(name) };
        item.Click += (_, _) => action();
        return item;
    }

    private static T? Above<T>(object? element) where T : DependencyObject
    {
        for (var at = element as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
            if (at is T found) return found;
        return null;
    }

    private static void OpenFolder(string folder)
    {
        if (Directory.Exists(folder))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
    }

    private void OnDragStarting(object sender, DragItemsStartingEventArgs e)
    {
        var paths = e.Items.Cast<LibraryEntry>().Select(i => i.Item.Path).Where(File.Exists).ToArray();
        if (paths.Length == 0)
        {
            e.Cancel = true;
            return;
        }
        e.Data.SetData(DeskView.CardsFormat, string.Join('\n', paths));
        e.Data.RequestedOperation = DataPackageOperation.Copy;
    }
}
