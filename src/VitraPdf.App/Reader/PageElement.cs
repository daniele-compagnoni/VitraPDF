using Microsoft.UI;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Serilog;
using VitraPdf.Core;
using VitraPdf.RenderHost;
using Windows.Foundation;

namespace VitraPdf.App.Reader;

/// <summary>
/// One page on screen: white paper, a small preview, then sharp tiles. When the zoom changes,
/// the old tiles stay (stretched) until the new ones are all there.
/// </summary>
internal sealed partial class PageElement : Canvas, IDisposable
{
    private readonly DocumentRef _document;
    private readonly PageSize _size;
    private readonly Image _preview = new() { Stretch = Stretch.Fill };
    private readonly Canvas _old = new(), _sharp = new();
    private readonly HashSet<TileRect> _requested = [];
    private CancellationTokenSource _cancel = new();
    private int _width, _height, _arrived;
    private bool _previewRequested;

    public PageElement(DocumentRef document, int page, PageSize size, PageBox box, string name)
    {
        (_document, Page, _size) = (document, page, size);
        Width = _preview.Width = box.Width;
        Height = _preview.Height = box.Height;
        Background = new SolidColorBrush(Colors.White); // paper stays white in every theme
        UseLayoutRounding = false; // tiles must meet exactly
        SetLeft(this, box.X);
        SetTop(this, box.Y);
        AutomationProperties.SetName(this, name);
        Children.Add(_preview);
        Children.Add(_old);
        Children.Add(_sharp);
    }

    public int Page { get; }

    public event Action<PageElement>? Sharpened;

    public bool HasSomething => _preview.Source is not null || _sharp.Children.Count > 0 || _old.Children.Count > 0;

    public bool IsSharp => _requested.Count > 0 && _arrived == _requested.Count;

    /// <param name="scale">Pixels per device-independent pixel of the layout: zoom times display scale.</param>
    /// <param name="view">The visible part of this page, in layout units.</param>
    /// <param name="settled">False while the zoom is still changing; no new sharp render is started then.</param>
    public void Update(double scale, Rect view, bool visible, bool settled)
    {
        int width = Math.Max(1, (int)Math.Round(Width * scale)), height = Math.Max(1, (int)Math.Round(Height * scale));
        if (width != _width && (settled || _width == 0)) Retarget(width, height);
        if (visible && !IsSharp) RequestPreview();

        var tiles = Tiles.For(_width, _height);
        double perDip = _width / Width;
        foreach (var tile in tiles)
        {
            if (tiles.Count > 1 && (view.IsEmpty || !tile.Overlaps(view.Left * perDip - 256, view.Top * perDip - 256,
                    view.Right * perDip + 256, view.Bottom * perDip + 256))) continue;
            if (_requested.Add(tile)) _ = SharpenAsync(tile, visible ? RenderPriority.Visible : RenderPriority.Nearby, _cancel.Token);
        }
    }

    private void Retarget(int width, int height)
    {
        _cancel.Cancel();
        _cancel = new CancellationTokenSource();
        (_width, _height) = (width, height);
        _requested.Clear();
        _arrived = 0;

        // Keep what is on screen until its replacement has arrived.
        if (_sharp.Children.Count > 0)
        {
            _old.Children.Clear();
            foreach (var child in _sharp.Children.ToArray())
            {
                _sharp.Children.Remove(child);
                _old.Children.Add(child);
            }
        }
    }

    private async Task SharpenAsync(TileRect tile, RenderPriority priority, CancellationToken cancel)
    {
        var key = (_document.Id, Page, _width, tile);
        int width = _width, height = _height;
        try
        {
            if (!Bitmaps.Pages.TryGet(key, out var bitmap))
            {
                using var rendered = await Program.Renderer.RenderAsync(_document, Page, width, height, tile, priority, cancel);
                if (rendered is null || cancel.IsCancellationRequested) return;
                Bitmaps.Pages.Add(key, bitmap = Bitmaps.From(rendered));
            }
            Show(bitmap, tile);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Log.Warning("A page could not be rendered: {Error}", error.GetType().Name);
        }
    }

    private void Show(WriteableBitmap bitmap, TileRect tile)
    {
        double perDip = _width / Width;
        var image = new Image { Source = bitmap, Width = tile.Width / perDip, Height = tile.Height / perDip, Stretch = Stretch.Fill };
        SetLeft(image, tile.X / perDip);
        SetTop(image, tile.Y / perDip);
        _sharp.Children.Add(image);

        if (++_arrived < _requested.Count) return;
        _old.Children.Clear();
        Sharpened?.Invoke(this);
    }

    private async void RequestPreview()
    {
        if (_previewRequested) return;
        _previewRequested = true;
        try
        {
            // Not tied to the zoom: the preview is good at any size.
            var bitmap = await Bitmaps.ThumbnailAsync(_document, Page, _size, RenderPriority.Preview, _cancel.Token);
            _preview.Source = bitmap;
        }
        catch (OperationCanceledException)
        {
            _previewRequested = false;
        }
        catch (Exception error)
        {
            Log.Warning("A preview could not be rendered: {Error}", error.GetType().Name);
        }
    }

    public void Dispose() => _cancel.Cancel();
}
