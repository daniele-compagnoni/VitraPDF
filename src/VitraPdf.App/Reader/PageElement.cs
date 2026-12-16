using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Serilog;
using VitraPdf.Core;
using VitraPdf.RenderHost;
using Windows.Foundation;
using Windows.UI;

namespace VitraPdf.App.Reader;

/// <summary>
/// One page on screen: paper, a small preview, sharp tiles, then highlights. When the zoom changes,
/// the old tiles stay (stretched) until the new ones are all there.
/// </summary>
internal sealed partial class PageElement : Canvas, IDisposable
{
    private readonly DocumentRef _document;
    private readonly PageSize _size;
    private readonly int _source;
    private readonly int _turn;
    private readonly PageColours _colours;
    private readonly Image _preview = new() { Stretch = Stretch.Fill };
    private readonly Canvas _old = new(), _sharp = new(), _marks = new() { IsHitTestVisible = false };


    /// <summary>The frame around a picked annotation.</summary>
    public Canvas Picked { get; } = new() { IsHitTestVisible = false };
    private readonly HashSet<TileRect> _requested = [];
    private CancellationTokenSource _cancel = new();
    private InputSystemCursorShape _cursor = InputSystemCursorShape.Arrow;
    private int _width, _height, _arrived;
    private bool _previewRequested;
    private readonly string _name;

    /// <param name="page">The position in the document as shown.</param>
    /// <param name="source">The page of <paramref name="document"/> that is drawn there.</param>
    /// <param name="size">That page's size before turning.</param>
    public PageElement(DocumentRef document, int page, int source, PageSize size, PageBox box, string name, int turn, PageColours colours)
    {
        (_document, Page, _source, _size, _turn, _colours) = (document, page, source, size, turn, colours);
        Box = box;
        Width = _preview.Width = box.Width;
        Height = _preview.Height = box.Height;
        Background = new SolidColorBrush(Paper(colours));
        UseLayoutRounding = false; // tiles must meet exactly
        SetLeft(this, box.X);
        SetTop(this, box.Y);
        _name = name;
        Children.Add(_preview);
        Children.Add(_old);
        Children.Add(_sharp);
        Children.Add(_marks);
        Children.Add(Picked);
    }

    private static Color Paper(PageColours colours) => colours switch
    {
        PageColours.Sepia => Color.FromArgb(255, 0xF4, 0xEC, 0xD8),
        PageColours.Night => Color.FromArgb(255, 30, 30, 30),
        _ => Colors.White, // paper stays white in every theme
    };

    /// <summary>The words on the page, or null while they have not been read yet.</summary>
    public Func<string?> Words { get; set; } = () => null;

    // A Canvas has no peer of its own, and without one a screen reader does not know the page is there.
    protected override AutomationPeer OnCreateAutomationPeer() => new PagePeer(this);

    private sealed partial class PagePeer(PageElement page) : FrameworkElementAutomationPeer(page)
    {
        private const int MostRead = 20_000;

        protected override string GetClassNameCore() => "PdfPage";

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;

        protected override bool IsContentElementCore() => true;

        protected override bool IsControlElementCore() => true;

        protected override string GetNameCore() => page.Words() switch
        {
            null => page._name,
            var words when string.IsNullOrWhiteSpace(words) => string.Format(Strings.Get("PageNoText"), page._name),
            var words => $"{page._name}. {(words.Length > MostRead ? words[..MostRead] : words)}",
        };
    }

    public int Page { get; }

    /// <summary>Quarter turns the page is drawn with.</summary>
    public int Turn => _turn;

    public PageBox Box { get; }

    public event Action<PageElement>? Sharpened;

    public bool HasSomething => _preview.Source is not null || _sharp.Children.Count > 0 || _old.Children.Count > 0;

    public bool IsSharp => _requested.Count > 0 && _arrived == _requested.Count;

    public void SetCursor(InputSystemCursorShape shape)
    {
        if (shape == _cursor) return;
        _cursor = shape;
        ProtectedCursor = InputSystemCursor.Create(shape);
    }

    /// <param name="marks">Areas in the page's own coordinates, before turning.</param>
    public void SetMarks(IEnumerable<(NormRect Area, Brush Fill)> marks)
    {
        _marks.Children.Clear();
        foreach (var (area, fill) in marks)
        {
            var turned = area.Turned(_turn);
            if (turned.IsEmpty) continue;
            var mark = new Rectangle { Width = (turned.Right - turned.Left) * Width, Height = (turned.Bottom - turned.Top) * Height, Fill = fill };
            SetLeft(mark, turned.Left * Width);
            SetTop(mark, turned.Top * Height);
            _marks.Children.Add(mark);
        }
    }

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
        var key = (_document.Id, _source, _width, tile, _turn, _colours);
        int width = _width, height = _height;
        try
        {
            if (!Bitmaps.Pages.TryGet(key, out var bitmap))
            {
                using var rendered = await Program.Renderer.RenderAsync(_document, _source, width, height, tile, priority, cancel, _turn, _colours);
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
            var bitmap = await Bitmaps.ThumbnailAsync(_document, _source, _size, RenderPriority.Preview, _cancel.Token, _turn, _colours);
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
