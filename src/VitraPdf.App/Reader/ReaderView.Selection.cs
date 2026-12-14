using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Serilog;
using VitraPdf.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Windows.UI;

namespace VitraPdf.App.Reader;

/// <summary>Selecting and copying text, following links, and drawing highlights.</summary>
public sealed partial class ReaderView
{
    private static readonly SolidColorBrush HitBrush = new(Color.FromArgb(0x66, 0xFF, 0xD5, 0x4F));
    private static readonly SolidColorBrush CurrentHitBrush = new(Color.FromArgb(0x8C, 0xFF, 0x8F, 0x00));
    private static readonly SolidColorBrush SelectionBrush = new(Color.FromArgb(0x55, 0x3D, 0x7B, 0xE0));

    private readonly LruCache<(int Document, int Page), PageText> _texts = new(200, _ => 1);
    private readonly LruCache<(int Document, int Page), IReadOnlyList<PageLink>> _links = new(200, _ => 1);

    private (int Page, int Index)? _anchor, _focus;
    private PageLink? _pressedLink;
    private Point _pressedAt, _draggedAt;
    private bool _dragging;
    private DispatcherQueueTimer? _autoScroll;

    private bool HasSelection => _anchor is not null && _focus is not null;

    private void WireSelection()
    {
        Surface.PointerPressed += OnPressed;
        Surface.PointerMoved += OnMoved;
        Surface.PointerReleased += OnReleased;
        Surface.PointerCaptureLost += (_, _) => StopDragging();
        Surface.DoubleTapped += OnDoubleTapped;
        Surface.Tapped += OnTapped;
        Surface.RightTapped += OnRightTapped;
    }

    private async void LoadTextAndLinks(int page)
    {
        try
        {
            var (document, source) = At(page);
            var key = KeyOf(page);
            if (!_links.TryGet(key, out _))
                _links.Add(key, await Program.Renderer.LinksAsync(document, source));
            if (page >= _slots.Count || KeyOf(page) != key) return; // the pages moved meanwhile
            await TextOfAsync(page);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log.Warning("A page's text could not be read: {Error}", error.GetType().Name);
        }
    }

    private async Task<PageText> TextOfAsync(int page)
    {
        var key = KeyOf(page);
        if (_texts.TryGet(key, out var cached)) return cached;
        var (document, source) = At(page);
        var text = await Program.Renderer.TextAsync(document, source);
        _texts.Add(key, text);
        return text;
    }

    /// <summary>Forgets everything read from the old version of the file.</summary>
    private void ForgetText()
    {
        _texts.RemoveWhere(_ => true);
        _links.RemoveWhere(_ => true);
        _outline = null;
        _openEntries.Clear();
        ClearSelection();
        ClearHits();
    }

    // ---- highlights ----

    private void MarkAll()
    {
        foreach (var element in _elements.Values) Mark(element);
    }

    private void Mark(PageElement element)
    {
        var marks = new List<(NormRect, Brush)>();
        for (int i = 0; i < _hits.Count; i++)
            if (_hits[i].Page == element.Page)
                foreach (var area in _hits[i].Areas) marks.Add((area, i == _hit ? CurrentHitBrush : HitBrush));

        foreach (var area in FieldAreas(element.Page)) marks.Add((area, FieldBrush));
        if (SelectedOn(element.Page) is var (text, first, last))
            foreach (var line in text.Lines(first, last)) marks.Add((line, SelectionBrush));
        element.SetMarks(marks);
        ShowPicked(element);
    }

    private ((int Page, int Index) Start, (int Page, int Index) End) Ordered()
    {
        var (a, b) = (_anchor!.Value, _focus!.Value);
        return a.Page < b.Page || (a.Page == b.Page && a.Index <= b.Index) ? (a, b) : (b, a);
    }

    private (PageText Text, int First, int Last)? SelectedOn(int page)
    {
        if (!HasSelection) return null;
        var (start, end) = Ordered();
        if (page < start.Page || page > end.Page || !_texts.TryGet(KeyOf(page), out var text)) return null;
        return (text, page == start.Page ? start.Index : 0, page == end.Page ? end.Index : text.Count - 1);
    }

    private void ClearSelection()
    {
        _anchor = _focus = null;
        MarkAll();
    }

    private async void SelectPage()
    {
        if (_pages.Count == 0) return;
        int page = _current;
        var text = await TextOfAsync(page);
        if (text.Count == 0) return;
        (_anchor, _focus) = ((page, 0), (page, text.Count - 1));
        MarkAll();
    }

    private async void CopySelection()
    {
        if (!HasSelection) return;
        var (start, end) = Ordered();
        var parts = new List<string>();
        for (int page = start.Page; page <= end.Page; page++)
        {
            var text = await TextOfAsync(page);
            parts.Add(text.Substring(page == start.Page ? start.Index : 0, page == end.Page ? end.Index : text.Count - 1));
        }
        var copied = string.Join(Environment.NewLine, parts);
        if (copied.Length == 0) return;

        var data = new DataPackage();
        data.SetText(copied);
        Clipboard.SetContent(data);
    }

    // ---- the pointer ----

    /// <summary>The page under a point of the surface, or the nearest one, and the point as fractions of that page.</summary>
    private (PageElement Element, float X, float Y, bool Inside)? Under(Point point)
    {
        PageElement? best = null;
        double closest = double.MaxValue;
        foreach (var element in _elements.Values)
        {
            var box = element.Box;
            double across = Math.Max(Math.Max(box.X - point.X, point.X - box.X - box.Width), 0);
            double down = Math.Max(Math.Max(box.Y - point.Y, point.Y - box.Bottom), 0);
            double distance = down * 10 + across;
            if (distance < closest) (best, closest) = (element, distance);
        }
        if (best is null) return null;
        var (x, y) = Core.Turn.ToPage((float)((point.X - best.Box.X) / best.Box.Width), (float)((point.Y - best.Box.Y) / best.Box.Height), best.Turn);
        return (best, x, y, closest == 0);
    }

    /// <summary>The link under a point, leading to where its page is now. One to a deleted page is no link.</summary>
    private PageLink? LinkAt(Point point)
    {
        if (Under(point) is not { Inside: true } hit || !_links.TryGet(KeyOf(hit.Element.Page), out var links)) return null;
        var link = links.LastOrDefault(l => l.Area.Contains(hit.X, hit.Y));
        if (link is null || link.Page < 0) return link;
        int now = ViewOf(_slots[hit.Element.Page].Source, link.Page);
        return now < 0 ? null : link with { Page = now };
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface);
        // A finger pans; only a mouse or pen selects.
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch || !point.Properties.IsLeftButtonPressed) return;
        Scroller.Focus(FocusState.Pointer);
        _pressedAt = point.Position;
        if (ToolPressed(e)) return;
        _pressedLink = LinkAt(point.Position);
        if (_pressedLink is not null) return;

        if (Under(point.Position) is not { } hit || !_texts.TryGet(KeyOf(hit.Element.Page), out var text) || text.Count == 0)
        {
            ClearSelection();
            return;
        }
        int index = text.CharAt(hit.X, hit.Y);
        if (index < 0) return;
        if (Held(VirtualKey.Shift) && _anchor is not null) _focus = (hit.Element.Page, index);
        else
        {
            _anchor = (hit.Element.Page, index);
            _focus = null;
        }
        _dragging = Surface.CapturePointer(e.Pointer);
        MarkAll();
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface).Position;
        if (ToolMoved(e)) return;
        if (_dragging)
        {
            _draggedAt = e.GetCurrentPoint(Scroller).Position;
            if (Math.Abs(point.X - _pressedAt.X) + Math.Abs(point.Y - _pressedAt.Y) < 3 && _focus is null) return;
            DragTo(point);
            ScrollWhileDragging();
            return;
        }

        if (Under(point) is not { } hit) return;
        var shape = LinkAt(point) is not null || ClickableAt(point) ? InputSystemCursorShape.Hand
            : hit.Inside && _texts.TryGet(KeyOf(hit.Element.Page), out var text) && text.Boxes.Any(b => b.Contains(hit.X, hit.Y)) ? InputSystemCursorShape.IBeam
            : InputSystemCursorShape.Arrow;
        hit.Element.SetCursor(shape);
    }

    private void DragTo(Point point)
    {
        if (Under(point) is not { } hit || !_texts.TryGet(KeyOf(hit.Element.Page), out var text) || text.Count == 0) return;
        int index = text.CharAt(hit.X, hit.Y);
        if (index < 0 || _focus == (hit.Element.Page, index)) return;
        _focus = (hit.Element.Page, index);
        MarkAll();
    }

    /// <summary>Keeps scrolling while the pointer is held near the top or bottom edge.</summary>
    private void ScrollWhileDragging()
    {
        if (_autoScroll is null)
        {
            _autoScroll = DispatcherQueue.CreateTimer();
            _autoScroll.Interval = TimeSpan.FromMilliseconds(30);
            _autoScroll.Tick += (_, _) =>
            {
                double step = _draggedAt.Y < 32 ? _draggedAt.Y - 32 : _draggedAt.Y > Scroller.ViewportHeight - 32 ? _draggedAt.Y - (Scroller.ViewportHeight - 32) : 0;
                if (!_dragging || step == 0) return;
                Scroller.ChangeView(null, Scroller.VerticalOffset + step, null, true);
                var onSurface = Scroller.TransformToVisual(Surface).TransformPoint(_draggedAt);
                DragTo(onSurface);
            };
        }
        if (!_autoScroll.IsRunning) _autoScroll.Start();
    }

    private void StopDragging()
    {
        _dragging = false;
        _autoScroll?.Stop();
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface).Position;
        if (ToolReleased(e)) return;
        if (_dragging)
        {
            StopDragging();
            Surface.ReleasePointerCapture(e.Pointer);
        }
        if (_pressedLink is { } link && LinkAt(point) == link) Follow(link);
        _pressedLink = null;
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch
            && e.GetCurrentPoint(Surface).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonReleased) MarkupReleased(point);
    }

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        if (e.PointerDeviceType != PointerDeviceType.Touch) return;
        var at = e.GetPosition(Surface);
        if (LinkAt(at) is { } link) Follow(link);
        else TappedAt(at);
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (Under(e.GetPosition(Surface)) is not { Inside: true } hit || !_texts.TryGet(KeyOf(hit.Element.Page), out var text)) return;
        int index = text.CharAt(hit.X, hit.Y);
        if (index < 0) return;
        var (first, last) = text.WordAt(index);
        (_anchor, _focus) = ((hit.Element.Page, first), (hit.Element.Page, last));
        MarkAll();
    }

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (!HasSelection) return;
        var copy = new MenuFlyoutItem { Text = Strings.Get("Copy") };
        copy.Click += (_, _) => CopySelection();
        var menu = new MenuFlyout();
        menu.Items.Add(copy);
        menu.ShowAt(Surface, e.GetPosition(Surface));
    }

    private async void Follow(PageLink link)
    {
        if (link.Page >= 0)
        {
            JumpInto(link.Page, link.Top);
            return;
        }

        // An address from inside a document is not to be trusted: web and mail only, and only after asking.
        if (!Uri.TryCreate(link.Uri, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https" or "mailto"))
        {
            Tell(InfoBarSeverity.Warning, "LinkRefused");
            return;
        }
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = Strings.Get("LinkTitle"),
            Content = new TextBlock { Text = address.AbsoluteUri, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxLines = 8 },
            PrimaryButtonText = Strings.Get("LinkOpen"),
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await Launcher.LaunchUriAsync(address);
    }
}
