using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using VitraPdf.Core;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace VitraPdf.Desk;

/// <summary>
/// An endless surface of cards: it selects, moves, pans and zooms. It owns nothing on the cards
/// and changes nothing by itself; it says what was asked and is shown the result.
/// </summary>
public sealed partial class DeskCanvas : Grid
{
    public const double Smallest = 0.1, Largest = 4;
    private const double Slop = 4; // how far a press may wander and still be a click

    private enum Gesture { None, Press, Cards, Band, Pan, ZonePress, Zone, Resize }

    private readonly Canvas _world = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly Canvas _overlay = new() { IsHitTestVisible = false };
    private readonly Rectangle _band = new() { Visibility = Visibility.Collapsed };
    private bool _bandExtends; // drawn with Ctrl or Shift: it only adds to the selection
    private readonly Dictionary<int, DeskCardView> _cards = [];
    private readonly HashSet<int> _selected = [];
    private readonly Dictionary<ZoneKind, DeskZoneView> _zones = [];
    private DeskZoneView? _zone; // the one pressed on
    private Size _sizeAtPress;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _wheelRest;

    private Gesture _gesture;
    private Point _pressed, _panAtPress;
    private HashSet<int> _selectedAtPress = [];
    private DeskCardView? _grabbed;
    private bool _rightButton, _narrowOnRelease;
    private int _current; // the card the keyboard is on

    public DeskCanvas()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); // or presses on empty space go nowhere
        _overlay.Children.Add(_band);
        SetUpPairing();
        Children.Add(_world);
        Children.Add(_overlay);

        _wheelRest = DispatcherQueue.CreateTimer();
        _wheelRest.Interval = TimeSpan.FromMilliseconds(150);
        _wheelRest.IsRepeating = false;
        _wheelRest.Tick += (_, _) =>
        {
            CommitCamera();
            CameraChanged?.Invoke();
        };

        SizeChanged += (_, e) => Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCaptureLost += (_, _) => EndGesture(keep: true);
        PointerWheelChanged += OnWheel;
        DoubleTapped += (_, e) =>
        {
            if (CardAt(e.OriginalSource as DependencyObject) is { } card) Opened?.Invoke(card.Id);
        };
        KeyDown += OnKey;
        ContextRequested += OnContextRequested;
    }

    /// <summary>The selected cards were dragged or nudged by this much, in desk units.</summary>
    public event Action<double, double>? Moved;

    public event Action? SelectionChanged;

    public event Action<int>? Opened;

    public event Action? RemoveAsked;

    /// <summary>A menu was asked for, at this point of the canvas, on a zone or on no particular one.</summary>
    public event Action<Point, ZoneKind?>? MenuAsked;

    /// <summary>A zone was clicked or given focus.</summary>
    public event Action<ZoneKind>? ZoneChosen;

    /// <summary>A rectangle was drawn on the empty desk: where on the desk it is, and where the pointer let go.</summary>
    public event Action<Rect, Point>? BandDrawn;

    /// <summary>A zone, and the cards in it, were dragged or nudged by this much.</summary>
    public event Action<ZoneKind, double, double>? ZoneMoved;

    public event Action<ZoneKind, double, double>? ZoneResized;

    /// <summary>The selection is being dragged off the desk, towards another program.</summary>
    public event Action<DeskCardView, PointerPoint>? DraggedOut;

    public event Action? CameraChanged;

    public Style BandStyle
    {
        set => _band.Style = value;
    }

    public IReadOnlyCollection<int> Selection => _selected;

    public IReadOnlyDictionary<int, DeskCardView> Cards => _cards;

    public IReadOnlyDictionary<ZoneKind, DeskZoneView> Zones => _zones;

    /// <summary>The topmost zone at a point of the desk.</summary>
    public DeskZoneView? ZoneAt(Point desk) =>
        _zones.Values.Where(z => z.Contains(desk.X, desk.Y)).OrderByDescending(Canvas.GetZIndex).FirstOrDefault();

    private static bool Visible(DeskCardView card) => card.Visibility == Visibility.Visible;

    // ---- what is shown ----

    /// <summary>Shows exactly these zones, and these cards over them, bottom first, at these places.</summary>
    public void Show(IReadOnlyList<(DeskZoneView View, DeskZone Zone)> zones,
        IReadOnlyList<(DeskCardView View, double X, double Y, bool Hidden)> cards)
    {
        EndGesture(keep: false);
        foreach (var gone in _zones.Values.Where(v => !zones.Any(z => ReferenceEquals(z.View, v))).ToArray())
        {
            gone.GotFocus -= OnZoneFocused;
            _world.Children.Remove(gone);
            _zones.Remove(gone.Kind);
        }
        for (int i = 0; i < zones.Count; i++)
        {
            var (view, zone) = zones[i];
            if (_zones.TryAdd(view.Kind, view))
            {
                view.GotFocus += OnZoneFocused;
                _world.Children.Add(view);
            }
            view.Place(zone);
            Canvas.SetZIndex(view, i);
        }

        var keep = cards.Select(c => c.View).ToHashSet();
        foreach (var gone in _cards.Values.Where(v => !keep.Contains(v)).ToArray())
        {
            gone.SelectionAsked -= OnSelectionAsked;
            gone.OpenAsked -= OnOpenAsked;
            _world.Children.Remove(gone);
            _cards.Remove(gone.Id);
        }
        for (int i = 0; i < cards.Count; i++)
        {
            var (view, x, y, hidden) = cards[i];
            if (!_cards.ContainsKey(view.Id))
            {
                view.SelectionAsked += OnSelectionAsked;
                view.OpenAsked += OnOpenAsked;
                _cards.Add(view.Id, view);
                _world.Children.Add(view);
            }
            view.MoveTo(x, y);
            view.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            Canvas.SetZIndex(view, zones.Count + i);
        }
        _selected.RemoveWhere(id => !_cards.TryGetValue(id, out var card) || !Visible(card));
        if (!_cards.ContainsKey(_current)) SetCurrent(cards.Count > 0 ? cards[0].View : null);
        foreach (var view in _cards.Values) view.Selected = _selected.Contains(view.Id);
    }

    public void Select(IEnumerable<int> ids)
    {
        var wanted = ids.Where(id => _cards.TryGetValue(id, out var card) && Visible(card)).ToHashSet();
        if (wanted.SetEquals(_selected)) return;
        _selected.Clear();
        _selected.UnionWith(wanted);
        foreach (var view in _cards.Values) view.Selected = wanted.Contains(view.Id);
        SelectionChanged?.Invoke();
    }

    private void Toggle(int id)
    {
        var next = _selected.ToHashSet();
        if (!next.Remove(id)) next.Add(id);
        Select(next);
    }

    private void OnSelectionAsked(DeskCardView card, bool add)
    {
        if (add) Toggle(card.Id);
        else Select([card.Id]);
        SetCurrent(card);
    }

    private void OnOpenAsked(DeskCardView card) => Opened?.Invoke(card.Id);

    private void SetCurrent(DeskCardView? card)
    {
        if (_cards.TryGetValue(_current, out var old)) old.IsTabStop = false;
        _current = card?.Id ?? 0;
        if (card is not null) card.IsTabStop = true;
    }

    public DeskCardView? Current => _cards.GetValueOrDefault(_current);

    // ---- gestures ----

    private static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private static DeskCardView? CardAt(DependencyObject? source)
    {
        for (; source is not null; source = VisualTreeHelper.GetParent(source))
            if (source is DeskCardView card) return card;
        return null;
    }

    private static DeskZoneView? ZoneOf(DependencyObject? source)
    {
        for (; source is not null; source = VisualTreeHelper.GetParent(source))
            if (source is DeskZoneView zone) return zone;
        return null;
    }

    private void OnZoneFocused(object sender, RoutedEventArgs e)
    {
        if (sender is DeskZoneView zone) ZoneChosen?.Invoke(zone.Kind);
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_gesture != Gesture.None) return;
        var point = e.GetCurrentPoint(this);
        var source = e.OriginalSource as DependencyObject;
        var card = CardAt(source);
        _zone = card is null ? ZoneOf(source) : null;
        bool extend = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control) || e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        _pressed = point.Position;
        _rightButton = point.Properties.IsRightButtonPressed;
        _narrowOnRelease = false;
        CommitCamera();
        if (card is not null)
        {
            SetCurrent(card);
            card.Focus(FocusState.Pointer);
        }
        else if (_zone is not null)
        {
            _zone.Focus(FocusState.Pointer);
            ZoneChosen?.Invoke(_zone.Kind);
        }
        else if (Current is { } current) current.Focus(FocusState.Pointer);

        if (card is not null && e.KeyModifiers.HasFlag(VirtualKeyModifiers.Menu))
        {
            if (!card.Selected) Select([card.Id]);
            DraggedOut?.Invoke(card, e.GetCurrentPoint(card));
            e.Handled = true;
            return;
        }

        bool touchOnDesk = card is null && e.Pointer.PointerDeviceType == PointerDeviceType.Touch;
        if (point.Properties.IsMiddleButtonPressed || _rightButton || touchOnDesk)
        {
            if (_rightButton && card is not null && !card.Selected) Select([card.Id]);
            if (_rightButton && card is null) Select([]);
            _gesture = Gesture.Pan;
            _panAtPress = new Point(_panX, _panY);
        }
        else if (_zone is not null && _zone.OnGrip(source))
        {
            _gesture = Gesture.Resize;
            _sizeAtPress = new Size(_zone.Width, _zone.Height);
        }
        else if (_zone is not null && _zone.OnHeader(source)) _gesture = Gesture.ZonePress;
        else if (card is null)
        {
            _gesture = Gesture.Band;
            _bandExtends = extend;
            _selectedAtPress = extend ? [.. _selected] : [];
            Select(_selectedAtPress);
        }
        else
        {
            if (extend) Toggle(card.Id);
            else if (!card.Selected) Select([card.Id]);
            else _narrowOnRelease = true; // a click without a drag selects just this one
            if (!card.Selected) return;
            _gesture = Gesture.Press;
            _grabbed = card;
        }
        CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_gesture == Gesture.None) return;
        var position = e.GetCurrentPoint(this).Position;
        double dx = position.X - _pressed.X, dy = position.Y - _pressed.Y;
        bool far = Math.Abs(dx) > Slop || Math.Abs(dy) > Slop;

        if (_gesture == Gesture.Press)
        {
            if (!far) return;
            _gesture = Gesture.Cards;
            BeginDrag(_cards.Values.Where(c => c.Selected));
        }
        else if (_gesture == Gesture.ZonePress)
        {
            if (!far) return;
            _gesture = Gesture.Zone;
            BeginDrag(_zone!.Members.Where(_cards.ContainsKey).Select(id => _cards[id]), _zone);
        }
        switch (_gesture)
        {
            case Gesture.Zone:
                DragTo(dx / _zoom, dy / _zoom);
                break;
            case Gesture.Resize:
                _zone!.Width = Math.Max(_sizeAtPress.Width + dx / _zoom, DeskZone.SmallestWidth);
                _zone.Height = Math.Max(_sizeAtPress.Height + dy / _zoom, DeskZone.SmallestHeight);
                break;
            case Gesture.Cards:
                // Leaving the desk turns a move into a drag to somewhere else.
                if (position.X < 0 || position.Y < 0 || position.X > ActualWidth || position.Y > ActualHeight)
                {
                    var grabbed = _grabbed!;
                    var pointer = e.GetCurrentPoint(grabbed);
                    EndGesture(keep: false);
                    ReleasePointerCapture(e.Pointer);
                    DraggedOut?.Invoke(grabbed, pointer);
                    return;
                }
                DragTo(dx / _zoom, dy / _zoom);
                var centre = new Point(_grabbed!.X + dx / _zoom + DeskState.CardWidth / 2, _grabbed.Y + dy / _zoom + DeskState.CardHeight / 2);
                LightUnder(centre);
                OfferTo(dx / _zoom, dy / _zoom, centre);
                break;
            case Gesture.Band:
                UpdateBand(position);
                break;
            case Gesture.Pan:
                if (far) _narrowOnRelease = true; // here: it was a drag, so no menu
                SetCamera(_panAtPress.X + dx, _panAtPress.Y + dy, _zoom);
                break;
        }
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_gesture == Gesture.None) return;
        var gesture = _gesture;
        bool click = _gesture == Gesture.Press && _narrowOnRelease;
        bool menu = _gesture == Gesture.Pan && _rightButton && !_narrowOnRelease;
        var grabbed = _grabbed;
        var at = e.GetCurrentPoint(this).Position;
        var zone = _zone?.Kind;
        var offered = _gesture == Gesture.Cards ? _offered : null;
        var dropped = offered is null ? null : _selected.Order().ToArray();
        var drawn = gesture == Gesture.Band && !_bandExtends ? new Rect(_pressed, at) : Rect.Empty;
        EndGesture(keep: offered is null);
        ReleasePointerCapture(e.Pointer);
        if (!drawn.IsEmpty && drawn.Width >= 24 && drawn.Height >= 24)
        {
            ShowBand(drawn);
            var corner = ToDesk(new Point(drawn.X, drawn.Y));
            BandDrawn?.Invoke(new Rect(corner.X, corner.Y, drawn.Width / _zoom, drawn.Height / _zoom), at);
        }
        if (offered is not null && dropped is not null)
            PairDropped?.Invoke(offered.Id, dropped, new Point(offered.X * _zoom + _panX + DeskState.CardWidth * _zoom / 2, offered.Y * _zoom + _panY + DeskState.CardHeight * _zoom));
        if (click && grabbed is not null) Select([grabbed.Id]);
        if (menu) MenuAsked?.Invoke(at, zone);
    }

    /// <summary>Shows which zone a card let go here would land in.</summary>
    public void LightUnder(Point? desk)
    {
        var under = desk is { } point ? ZoneAt(point) : null;
        foreach (var zone in _zones.Values) zone.Highlight(ReferenceEquals(zone, under));
    }

    private void EndGesture(bool keep)
    {
        var gesture = _gesture;
        _gesture = Gesture.None;
        _band.Visibility = Visibility.Collapsed;
        LightUnder(null);
        Withdraw();
        if (gesture == Gesture.Cards) EndDrag(keep);
        else if (gesture == Gesture.Zone) EndDrag(keep, _zone);
        else if (gesture == Gesture.Resize && _zone is { } sized)
        {
            if (keep) ZoneResized?.Invoke(sized.Kind, sized.Width, sized.Height);
            else (sized.Width, sized.Height) = (_sizeAtPress.Width, _sizeAtPress.Height);
        }
        CommitCamera();
        if (gesture == Gesture.Pan) CameraChanged?.Invoke();
    }

    /// <summary>Keeps the rectangle on show, while a menu asks what to make of it.</summary>
    private void ShowBand(Rect rect)
    {
        _band.Visibility = Visibility.Visible;
        Canvas.SetLeft(_band, rect.X);
        Canvas.SetTop(_band, rect.Y);
        _band.Width = rect.Width;
        _band.Height = rect.Height;
    }

    /// <summary>Takes the rectangle away again.</summary>
    public void HideBand() => _band.Visibility = Visibility.Collapsed;

    private void UpdateBand(Point to)
    {
        var rect = new Rect(_pressed, to);
        ShowBand(rect);

        var from = ToDesk(new Point(rect.X, rect.Y));
        var inside = new Rect(from.X, from.Y, rect.Width / _zoom, rect.Height / _zoom);
        Select(_cards.Values.Where(card =>
        {
            var overlap = card.Bounds;
            overlap.Intersect(inside);
            return Visible(card) && (!overlap.IsEmpty || _selectedAtPress.Contains(card.Id));
        }).Select(c => c.Id));
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_gesture != Gesture.None) return;
        var point = e.GetCurrentPoint(this);
        int delta = point.Properties.MouseWheelDelta;
        if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control)) ZoomAt(point.Position, Math.Pow(1.0015, delta));
        else if (point.Properties.IsHorizontalMouseWheel) SetCamera(_panX - delta, _panY, _zoom);
        else if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift)) SetCamera(_panX + delta, _panY, _zoom);
        else SetCamera(_panX, _panY + delta, _zoom);
        _wheelRest.Stop();
        _wheelRest.Start();
        e.Handled = true;
    }

    // ---- the keyboard ----

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        bool control = Down(VirtualKey.Control), shift = Down(VirtualKey.Shift);
        var (dx, dy) = e.Key switch
        {
            VirtualKey.Left => (-1, 0),
            VirtualKey.Right => (1, 0),
            VirtualKey.Up => (0, -1),
            VirtualKey.Down => (0, 1),
            _ => (0, 0),
        };
        if (e.OriginalSource is DeskZoneView zone)
        {
            // On a zone the arrows move it, and with Shift change its size.
            if (dx == 0 && dy == 0 && e.Key != VirtualKey.Enter) return;
            if (e.Key == VirtualKey.Enter) ZoneChosen?.Invoke(zone.Kind);
            else if (shift) ZoneResized?.Invoke(zone.Kind, zone.Width + dx * DeskState.Gap, zone.Height + dy * DeskState.Gap);
            else ZoneMoved?.Invoke(zone.Kind, dx * DeskState.Gap, dy * DeskState.Gap);
        }
        else if (dx != 0 || dy != 0)
        {
            double step = shift ? 1 : DeskState.Gap;
            if (control && _selected.Count > 0) Moved?.Invoke(dx * step, dy * step);
            else Step(dx, dy, extend: shift);
            if (Current is { } moved) Reveal(moved);
        }
        else if (e.Key == VirtualKey.Space && Current is { } toggled) Toggle(toggled.Id);
        else if (e.Key == VirtualKey.Enter && Current is { } opened) Opened?.Invoke(opened.Id);
        else if (e.Key == VirtualKey.Delete && _selected.Count > 0) RemoveAsked?.Invoke();
        else if (e.Key == VirtualKey.Escape && _selected.Count > 0) Select([]);
        else if (e.Key == VirtualKey.A && control) Select(_cards.Keys);
        else if (e.Key is VirtualKey.Add || (int)e.Key == 187) ZoomBy(1.2);
        else if (e.Key is VirtualKey.Subtract || (int)e.Key == 189) ZoomBy(1 / 1.2);
        else return;
        e.Handled = true;
    }

    /// <summary>To the nearest card in that direction.</summary>
    private void Step(int dx, int dy, bool extend)
    {
        if (Current is not { } from) return;
        DeskCardView? best = null;
        double nearest = double.MaxValue;
        foreach (var card in _cards.Values)
        {
            double along = (card.X - from.X) * dx + (card.Y - from.Y) * dy;
            double across = Math.Abs((card.X - from.X) * dy) + Math.Abs((card.Y - from.Y) * dx);
            if (card == from || along <= 0 || !Visible(card)) continue;
            double distance = along + 3 * across; // prefers a card straight ahead
            if (distance < nearest) (best, nearest) = (card, distance);
        }
        if (best is null)
        {
            if (!extend) Select([from.Id]);
            return;
        }
        SetCurrent(best);
        best.Focus(FocusState.Keyboard);
        Select(extend ? _selected.Append(from.Id).Append(best.Id) : [best.Id]);
    }

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        if (e.TryGetPosition(this, out _)) return; // the pointer's own menu comes from the gesture
        Point Near(double x, double y) => new((x + 24) * _zoom + _panX, (y + 24) * _zoom + _panY);
        if (e.OriginalSource is DeskZoneView zone) MenuAsked?.Invoke(Near(zone.X, zone.Y), zone.Kind);
        else if (Current is { } card && Visible(card))
        {
            if (!card.Selected && _selected.Count == 0) Select([card.Id]);
            MenuAsked?.Invoke(Near(card.X, card.Y), null);
        }
        else MenuAsked?.Invoke(new Point(24, 24), null);
    }

    // ---- measuring ----

    /// <summary>Drags every card in circles and reports frames per second, as a real drag would run.</summary>
    public async Task<double> MeasureDragAsync(TimeSpan duration)
    {
        Select(_cards.Keys);
        if (_cards.Count == 0) return 0;
        BeginDrag(_cards.Values.Where(c => c.Selected));
        int frames = 0;
        var clock = Stopwatch.StartNew();
        void Frame(object? sender, object e)
        {
            frames++;
            double angle = clock.Elapsed.TotalSeconds * Math.PI;
            DragTo(120 * Math.Cos(angle), 120 * Math.Sin(angle));
        }
        CompositionTarget.Rendering += Frame;
        await Task.Delay(duration);
        CompositionTarget.Rendering -= Frame;
        double rate = frames / clock.Elapsed.TotalSeconds;
        EndDrag(keep: false);
        return rate;
    }
}
