using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;
using Windows.UI;

namespace DeskSpike;

internal sealed partial class DeskWindow : Window
{
    private enum Gesture { None, Cards, Band, Pan }

    private readonly Options _options;
    private readonly Grid _viewport = new() { Background = new SolidColorBrush(Color.FromArgb(255, 0xF3, 0xF0, 0xE9)) };
    private readonly Canvas _world = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly Canvas _scaler = new(); // never given a RenderTransform, so it can take the Scale property
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };
    private readonly Rectangle _band = new()
    {
        Stroke = new SolidColorBrush(Color.FromArgb(255, 0x2F, 0x4B, 0x8F)), StrokeThickness = 1,
        Fill = new SolidColorBrush(Color.FromArgb(32, 0x2F, 0x4B, 0x8F)), Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock _status = new() { Margin = new Thickness(12, 8, 12, 8), Foreground = new SolidColorBrush(Color.FromArgb(255, 0x1F, 0x1D, 0x1A)) };
    private readonly CompositeTransform _camera = new();
    private readonly ThemeShadow _shadow = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _wheelRest;
    private readonly List<Card> _cards = [];

    private Gesture _gesture;
    private Point _pressed, _cameraAtPress;
    private HashSet<Card> _selectedAtPress = [];
    private Card? _grabbed;
    private int _topZ, _frames;
    private DateTime _framesSince = DateTime.UtcNow;
    private string _lastEvent = "";

    public DeskWindow(Options options)
    {
        _options = options;
        Title = "Desk spike";

        if (options.Bench is not null) _world.RenderTransform = _camera; // the first, slower technique, kept for comparison
        _overlay.Children.Add(_band);
        _scaler.Children.Add(_world);
        _viewport.Children.Add(_scaler);
        _viewport.Children.Add(_overlay);

        var root = new Grid { RequestedTheme = ElementTheme.Light, Background = _viewport.Background };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(_viewport, 1);
        root.Children.Add(_status);
        root.Children.Add(_viewport);
        Content = root;

        _viewport.SizeChanged += (_, e) => _viewport.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        _viewport.PointerPressed += OnPressed;
        _viewport.PointerMoved += OnMoved;
        _viewport.PointerReleased += OnReleased;
        _viewport.PointerCaptureLost += (_, _) => EndGesture();
        _viewport.PointerWheelChanged += OnWheel;
        _wheelRest = DispatcherQueue.CreateTimer();
        _wheelRest.Interval = TimeSpan.FromMilliseconds(150);
        _wheelRest.IsRepeating = false;
        _wheelRest.Tick += (_, _) => CommitCamera();

        AppWindow.Resize(new Windows.Graphics.SizeInt32(2000, 1300));
        root.Loaded += async (_, _) =>
        {
            Build(options.Cards, shadows: true);
            if (options.Bench is null) CompositionTarget.Rendering += CountFrames;
            else await RunBenchmarkAsync(options.Bench);
        };
    }

    private void Build(int count, bool shadows)
    {
        _world.Children.Clear();
        _cards.Clear();
        _camera.ScaleX = _camera.ScaleY = 1;
        _camera.TranslateX = _camera.TranslateY = 0;
        SetCamera(0, 0, 1);
        CommitCamera();

        var pictures = Thumbnails.Render(_options.Spec, count, 180, 240);
        int columns = (int)Math.Ceiling(Math.Sqrt(count * 2.2));
        for (int i = 0; i < count; i++)
        {
            var card = new Card(i, pictures[i], shadows ? _shadow : null);
            card.View.CanDrag = false; // drags are ours until the pointer leaves the window
            card.View.DragStarting += OnDragStarting;
            card.View.DropCompleted += (_, e) => Report($"drop finished: {e.DropResult}");
            card.MoveTo(24 + i % columns * (Card.Width + 16), 24 + i / columns * (Card.Height + 16));
            _cards.Add(card);
            _world.Children.Add(card.View);
        }
    }

    // ---- pointer gestures ----

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_viewport);
        var card = CardAt(e.OriginalSource as DependencyObject);
        bool control = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control) || e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        _pressed = point.Position;
        CommitCamera();

        if (card is not null && e.KeyModifiers.HasFlag(VirtualKeyModifiers.Menu))
        {
            _ = StartExportAsync(card, e.GetCurrentPoint(card.View)); // Alt+drag: straight to a system drag
            return;
        }

        if (point.Properties.IsMiddleButtonPressed || point.Properties.IsRightButtonPressed)
        {
            _gesture = Gesture.Pan;
            _cameraAtPress = new Point(_panX, _panY);
        }
        else if (card is null)
        {
            _gesture = Gesture.Band;
            _selectedAtPress = control ? _cards.Where(c => c.Selected).ToHashSet() : [];
            UpdateBand(_pressed);
            _band.Visibility = Visibility.Visible;
        }
        else
        {
            if (control) card.Selected = !card.Selected;
            else if (!card.Selected) SelectOnly(card);
            if (!card.Selected) return;
            _gesture = Gesture.Cards;
            _grabbed = card;
            BeginDrag(_cards.Where(c => c.Selected));
        }
        _viewport.CapturePointer(e.Pointer);
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        var position = e.GetCurrentPoint(_viewport).Position;
        double dx = position.X - _pressed.X, dy = position.Y - _pressed.Y;
        switch (_gesture)
        {
            case Gesture.Cards:
                // Leaving the window turns a move on the desk into a drag to another app.
                var inWindow = e.GetCurrentPoint(null).Position;
                if (inWindow.X < 0 || inWindow.Y < 0 || inWindow.X > Content.ActualSize.X || inWindow.Y > Content.ActualSize.Y)
                {
                    var grabbed = _grabbed!;
                    EndDrag(keep: false);
                    var pointer = e.GetCurrentPoint(grabbed.View);
                    _viewport.ReleasePointerCapture(e.Pointer);
                    EndGesture();
                    _ = StartExportAsync(grabbed, pointer);
                    return;
                }
                DragTo(dx / _zoom, dy / _zoom);
                break;
            case Gesture.Band:
                UpdateBand(position);
                break;
            case Gesture.Pan:
                SetCamera(_cameraAtPress.X + dx, _cameraAtPress.Y + dy, _zoom);
                break;
        }
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        _viewport.ReleasePointerCapture(e.Pointer);
        EndGesture();
    }

    private void EndGesture()
    {
        EndDrag();
        CommitCamera();
        _band.Visibility = Visibility.Collapsed;
        _gesture = Gesture.None;
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_viewport);
        int delta = point.Properties.MouseWheelDelta;
        if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control)) ZoomAt(point.Position, Math.Pow(1.0015, delta));
        else if (point.Properties.IsHorizontalMouseWheel) SetCamera(_panX - delta, _panY, _zoom);
        else if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift)) SetCamera(_panX + delta, _panY, _zoom);
        else SetCamera(_panX, _panY + delta, _zoom);
        _wheelRest.Stop();
        _wheelRest.Start();
    }

    private void UpdateBand(Point to)
    {
        var rect = new Rect(_pressed, to);
        Canvas.SetLeft(_band, rect.X);
        Canvas.SetTop(_band, rect.Y);
        _band.Width = rect.Width;
        _band.Height = rect.Height;

        var inWorld = new Rect(
            (rect.X - _panX) / _zoom, (rect.Y - _panY) / _zoom,
            rect.Width / _zoom, rect.Height / _zoom);
        foreach (var card in _cards)
        {
            var overlap = card.Bounds;
            overlap.Intersect(inWorld);
            card.Selected = !overlap.IsEmpty || _selectedAtPress.Contains(card);
        }
    }

    private void SelectOnly(Card card)
    {
        foreach (var c in _cards) c.Selected = c == card;
    }

    private static Card? CardAt(DependencyObject? source)
    {
        for (; source is not null; source = VisualTreeHelper.GetParent(source))
            if (source is Border { Tag: Card card }) return card;
        return null;
    }

    // ---- dragging out to Explorer and other apps ----

    private async Task StartExportAsync(Card card, PointerPoint pointer)
    {
        if (!card.Selected) SelectOnly(card);
        try
        {
            card.View.CanDrag = true;
            var result = await card.View.StartDragAsync(pointer);
            Report($"system drag ended: {result}");
        }
        catch (Exception error)
        {
            Report($"system drag failed: {error.GetType().Name} 0x{error.HResult:X8}");
        }
        finally
        {
            card.View.CanDrag = false;
        }
    }

    private async void OnDragStarting(UIElement sender, DragStartingEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vitra-desk-spike");
            Directory.CreateDirectory(folder);
            var files = new List<IStorageItem>();
            foreach (var card in _cards.Where(c => c.Selected))
            {
                var path = System.IO.Path.Combine(folder, $"Document {card.Index + 1}.pdf");
                await File.WriteAllBytesAsync(path, TinyPdf($"Card {card.Index + 1} from the Desk spike"));
                files.Add(await StorageFile.GetFileFromPathAsync(path));
            }
            args.Data.SetStorageItems(files, readOnly: false);
            args.Data.RequestedOperation = DataPackageOperation.Copy;
            args.AllowedOperations = DataPackageOperation.Copy;
            Report($"dragging {files.Count} file(s)");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private static byte[] TinyPdf(string text)
    {
        var stream = $"BT /F 24 Tf 60 750 Td ({text}) Tj ET";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream",
        ];
        var pdf = new System.Text.StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        offsets.ForEach(o => pdf.Append($"{o:D10} 00000 n \n"));
        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return System.Text.Encoding.ASCII.GetBytes(pdf.ToString());
    }

    // ---- status line ----

    private void Report(string message)
    {
        _lastEvent = message;
        File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vitra-desk-spike.log"), $"{DateTime.Now:HH:mm:ss} {message}\n");
    }

    private void CountFrames(object? sender, object e)
    {
        _frames++;
        var elapsed = (DateTime.UtcNow - _framesSince).TotalSeconds;
        if (elapsed < 0.5) return;
        _status.Text = $"{_cards.Count} cards · {_cards.Count(c => c.Selected)} selected · zoom {_zoom:P0} · {_frames / elapsed:F0} fps    "
            + $"Drag cards or empty space · wheel pans, Ctrl+wheel zooms, right-drag pans · drag a card out of the window (or Alt+drag) to export    {_lastEvent}";
        _frames = 0;
        _framesSince = DateTime.UtcNow;
    }
}
