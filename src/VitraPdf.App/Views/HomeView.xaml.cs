using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Serilog;
using VitraPdf.App.Reader;
using VitraPdf.Core;
using VitraPdf.Library;
using VitraPdf.RenderHost;

namespace VitraPdf.App.Views;

/// <summary>What was being read, to carry on with, and what else was opened lately.</summary>
public sealed partial class HomeView : UserControl
{
    private const int MostCards = 5, MostListed = 24;

    private readonly Dictionary<(string Path, int Page), WriteableBitmap> _pictures = [];
    private int _version; // a newer refresh makes an older one stop

    public HomeView()
    {
        InitializeComponent();
        PanelRow.OfferMenus(Cards);
        PanelRow.OfferMenus(RecentList);
        PanelRow.OfferMenus(FavouritesList);
        // Low priority: when files are opened at start-up, this view is gone again before it does any work.
        Loaded += (_, _) => ((App)Application.Current).Post(DispatcherQueue, Refresh, DispatcherQueuePriority.Low);
    }

    public event EventHandler? OpenRequested;

    public event Action<string>? FileRequested;

    private void OnOpen(object sender, RoutedEventArgs e) => OpenRequested?.Invoke(this, EventArgs.Empty);

    public event EventHandler? TourRequested;

    public event EventHandler? GuideRequested;

    /// <summary>The introduction was closed, or its tour taken, so it need not come again.</summary>
    public event EventHandler? IntroSeen;

    /// <summary>Shows the introduction to this release, until it has been seen.</summary>
    public void OfferIntro(bool show) => IntroBar.IsOpen = show;

    private void OnTour(object sender, RoutedEventArgs e)
    {
        IntroBar.IsOpen = false;
        IntroSeen?.Invoke(this, EventArgs.Empty);
        TourRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnGuide(object sender, RoutedEventArgs e) => GuideRequested?.Invoke(this, EventArgs.Empty);

    private void OnIntroClosed(InfoBar sender, InfoBarClosedEventArgs args) => IntroSeen?.Invoke(this, EventArgs.Empty);

    /// <summary>Empties the lists, after the history was cleared.</summary>
    public void Forget()
    {
        _version++;
        _pictures.Clear();
        Show([]);
        Refresh();
    }

    private async void Refresh()
    {
        if (!IsLoaded) return;
        int version = ++_version;
        try
        {
            var recent = await Task.Run(() => Program.Library?.Recent(MostListed * 2)
                .Where(d => File.Exists(d.Path)).Take(MostListed).ToList() ?? []);
            if (version != _version) return;
            var favourites = await Task.Run(() => Program.Library?.Find(new LibraryQuery(Favourite: true), LibraryOrder.Name)
                .Where(d => !d.Missing).Take(MostListed).ToList() ?? []);
            if (version != _version) return;
            ShowFavourites(favourites);
            Show(recent);
        }
        catch (Exception error) when (error is IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Warning("The history could not be read: {Error}", error.GetType().Name);
        }
    }

    private void ShowFavourites(IReadOnlyList<LibraryItem> favourites)
    {
        FavouritesList.Items.Clear();
        FavouritesHeading.Visibility = FavouritesList.Visibility = favourites.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var document in favourites)
            FavouritesList.Items.Add(new PanelRow(Path.GetFileName(document.Path), Path.GetDirectoryName(document.Path)) { Item = document });
    }

    private void Show(IReadOnlyList<RecentDocument> recent)
    {
        Cards.Items.Clear();
        RecentList.Items.Clear();
        ContinueHeading.Visibility = Cards.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentHeading.Visibility = RecentList.Visibility = recent.Count > MostCards ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var document in recent.Take(MostCards))
        {
            var card = new HomeCard(document);
            card.ContextFlyout = MenuFor(document);
            Cards.Items.Add(card);
            Picture(card);
        }
        foreach (var document in recent.Skip(MostCards))
        {
            var detail = $"{document.LastOpened.ToLocalTime():d} · {Path.GetDirectoryName(document.Path)}";
            var row = new PanelRow(Path.GetFileName(document.Path), detail) { Item = document };
            row.ContextFlyout = MenuFor(document);
            RecentList.Items.Add(row);
        }
    }

    private MenuFlyout MenuFor(RecentDocument document)
    {
        var remove = new MenuFlyoutItem { Text = Strings.Get("RemoveFromHistory") };
        remove.Click += (_, _) =>
        {
            try
            {
                Program.Library?.Forget(document.Id);
            }
            catch (Exception error) when (error is IOException or Microsoft.Data.Sqlite.SqliteException)
            {
                Log.Warning("The history could not be written: {Error}", error.GetType().Name);
            }
            Refresh();
        };
        var menu = new MenuFlyout();
        menu.Items.Add(remove);
        return menu;
    }

    /// <summary>Draws the page the reader was on. The document is opened just for this.</summary>
    private async void Picture(HomeCard card)
    {
        var key = (card.Document.Path, card.Document.Page);
        if (_pictures.TryGetValue(key, out var cached))
        {
            card.Picture.Source = cached;
            return;
        }

        var document = DocumentRef.For(card.Document.Path);
        try
        {
            var info = await Program.Renderer.OpenAsync(document);
            if (info.Status != OpenStatus.Ok || info.Pages.Count == 0) return; // a locked file keeps a blank cover
            int page = Math.Clamp(card.Document.Page, 0, info.Pages.Count - 1);
            var bitmap = await Bitmaps.ThumbnailAsync(document, page, info.Pages[page], RenderPriority.Thumbnail, default);
            if (bitmap is null) return;
            _pictures[key] = bitmap;
            card.Picture.Source = bitmap;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log.Warning("A cover could not be drawn: {Error}", error.GetType().Name);
        }
        finally
        {
            Program.Renderer.Close(document);
            Bitmaps.Forget(document);
        }
    }

    private void OnCardClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is HomeCard card) FileRequested?.Invoke(card.Document.Path);
    }

    private void OnRecentClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PanelRow { Item: RecentDocument document }) FileRequested?.Invoke(document.Path);
        else if (e.ClickedItem is PanelRow { Item: LibraryItem favourite }) FileRequested?.Invoke(favourite.Path);
    }
}
