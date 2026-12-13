using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using VitraPdf.RenderHost;

namespace VitraPdf.App.Reader;

public sealed partial class ReaderView
{
    private void FillThumbnails()
    {
        Thumbs.Items.Clear();
        if (Thumbs.Visibility != Visibility.Visible) return;
        for (int i = 0; i < _pages.Count; i++) Thumbs.Items.Add(i); // only visible rows get controls
        Thumbs.SelectedIndex = _current;
        Thumbs.ScrollIntoView(Thumbs.SelectedItem);
    }

    private void OnThumbnailsClick(object sender, RoutedEventArgs e) => ShowThumbnails();

    private void ShowThumbnails()
    {
        Thumbs.Visibility = ThumbnailsButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        FillThumbnails();
    }

    private void OnThumbnailClick(object sender, ItemClickEventArgs e) => GoTo((int)e.ClickedItem);

    private async void OnThumbnailContainer(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.ItemContainer.ContentTemplateRoot is not PageThumbnail row) return;
        var image = row.Image;
        if (_thumbnailRequests.Remove(image, out var old)) old.Cancel();
        image.Source = null;
        if (args.InRecycleQueue || args.Item is not int page || page >= _pages.Count) return;

        var size = _pages[page];
        row.Show(page + 1, size.Height / size.Width);
        AutomationProperties.SetName(args.ItemContainer, string.Format(Strings.Get("PageName"), page + 1));

        var cancel = new CancellationTokenSource();
        _thumbnailRequests[image] = cancel;
        try
        {
            var bitmap = await Bitmaps.ThumbnailAsync(_document, page, size, RenderPriority.Thumbnail, cancel.Token);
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
}
