using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using VitraPdf.Core;
using Windows.Foundation;
using Windows.System;
using Path = System.IO.Path;

namespace VitraPdf.App.Reader;

/// <summary>The annotation bar, and what the pointer does with each of its tools.</summary>
public sealed partial class ReaderView
{
    private enum Tool { None, Select, Highlight, Underline, StrikeOut, Note, Pen, Rectangle, Ellipse, Line, Arrow, Text, Stamp, Signature, SignArea }

    private static readonly (string Name, int Colour)[] Palette =
    [
        ("Yellow", 0xFFD54F), ("Green", 0x2E6B47), ("Blue", 0x2F4B8F), ("Red", 0xD1433A),
        ("Purple", 0x7B4FB3), ("Orange", 0xE8872B), ("Black", 0x1F1D1A),
    ];

    private static readonly float[] Widths = [1, 2, 4, 8];
    private static readonly float[] TextSizes = [10, 12, 16, 24];
    private static readonly string[] Stamps = ["Approved", "Draft", "Confidential", "Reviewed"];

    private Tool _tool;
    private int _highlightColour = 0xFFD54F, _inkColour = 0xD1433A;
    private float _lineWidth = 2, _textSize = 12;
    private string _stamp1 = "Approved";

    private Mark? _picked;

    // What the pointer is in the middle of.
    private PageElement? _drawingOn;
    private readonly List<PagePoint> _stroke = [];
    private Polyline? _ink;
    private float _fromX, _fromY;
    private Mark? _draggedMark;
    private bool _resizing;

    private void WireMarks()
    {
        foreach (var (name, colour) in Palette)
        {
            var item = new MenuFlyoutItem { Text = Strings.Get("Colour" + name), Icon = new FontIcon { Glyph = "\uEA3B", Foreground = BrushOf(colour) } };
            item.Click += (_, _) => PickColour(colour);
            ColourMenu.Items.Add(item);
        }
        foreach (var width in Widths)
        {
            var item = new RadioMenuFlyoutItem { Text = string.Format(Strings.Get("LineWidth"), width), GroupName = "width", IsChecked = width == _lineWidth };
            item.Click += (_, _) => PickSize(width, null);
            SizeMenu.Items.Add(item);
        }
        SizeMenu.Items.Add(new MenuFlyoutSeparator());
        foreach (var size in TextSizes)
        {
            var item = new RadioMenuFlyoutItem { Text = string.Format(Strings.Get("TextSize"), size), GroupName = "text", IsChecked = size == _textSize };
            item.Click += (_, _) => PickSize(null, size);
            SizeMenu.Items.Add(item);
        }
        foreach (var stamp in Stamps)
        {
            var item = new RadioMenuFlyoutItem { Text = Strings.Get("Stamp" + stamp), GroupName = "stamp", IsChecked = stamp == _stamp1 };
            item.Click += (_, _) =>
            {
                _stamp1 = stamp;
                UseTool(Tool.Stamp);
            };
            StampMenu.Items.Add(item);
        }
        var own = new MenuFlyoutItem { Text = Strings.Get("StampOwn") };
        own.Click += async (_, _) =>
        {
            if (await AskWordsAsync("StampOwn", "", drawn: true) is not { Length: > 0 } words) return;
            _stamp1 = "\n" + words.ReplaceLineEndings(" "); // marked as the reader's own
            UseTool(Tool.Stamp);
        };
        StampMenu.Items.Add(own);
    }

    // ---- choosing ----

    private void OnAnnotateButton(object sender, RoutedEventArgs e) => ShowAnnotate(AnnotateButton.IsChecked == true);

    private void ShowAnnotate(bool show)
    {
        AnnotateButton.IsChecked = show;
        AnnotateBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) UseTool(Tool.None);
        ShowFieldTools();
    }

    private void OnTool(object sender, RoutedEventArgs e)
    {
        var button = (ToggleButton)sender;
        var tool = Enum.Parse<Tool>((string)button.Tag);
        // Marking text already selected needs no tool to be held.
        if (tool is Tool.Highlight or Tool.Underline or Tool.StrikeOut && HasSelection)
        {
            button.IsChecked = false;
            MarkSelection(tool);
            return;
        }
        UseTool(button.IsChecked == true ? tool : Tool.None);
    }

    private void UseTool(Tool tool)
    {
        if (tool != Tool.None && AnnotateBar.Visibility != Visibility.Visible) ShowAnnotate(true);
        _tool = tool;
        foreach (var button in ToolButtons.Children.OfType<ToggleButton>())
            button.IsChecked = (string?)button.Tag == tool.ToString();
        StampButton.Opacity = tool == Tool.Stamp ? 1 : 0.8;
        if (tool != Tool.SignArea) _signChoice = null;
        CancelDrawing();
        if (tool != Tool.Select && _picked is not null) _picked = null;
        if (tool is not (Tool.None or Tool.Highlight or Tool.Underline or Tool.StrikeOut)) ClearSelection();
        MarkAll();
    }

    private void PickColour(int colour)
    {
        if (_picked is { } picked && picked.Kind is not (MarkKind.Other or MarkKind.Signature))
        {
            _ = ReviseMarksAsync(state => state.Put(picked with { Colour = colour, Redraw = true }));
            return;
        }
        if (_tool == Tool.Highlight) _highlightColour = colour;
        else _inkColour = colour;
    }

    private void PickSize(float? width, float? text)
    {
        if (width is { } line) _lineWidth = line;
        if (text is { } size) _textSize = size;
        if (_picked is not { } picked) return;
        var changed = width is { } w && picked.Kind is MarkKind.Ink or MarkKind.Rectangle or MarkKind.Ellipse or MarkKind.Line or MarkKind.Arrow
            ? picked with { Width = w, Redraw = true }
            : text is { } s && picked.Kind == MarkKind.Text ? FitText(picked with { FontSize = s }) : picked;
        if (!ReferenceEquals(changed, picked)) _ = ReviseMarksAsync(state => state.Put(changed));
    }

    // ---- marking text ----

    private void MarkupReleased(Point point)
    {
        if (_tool is Tool.Highlight or Tool.Underline or Tool.StrikeOut)
        {
            if (HasSelection) MarkSelection(_tool);
            return;
        }
        // Reading: a click that selected nothing.
        if (_tool == Tool.None && !HasSelection && Math.Abs(point.X - _pressedAt.X) + Math.Abs(point.Y - _pressedAt.Y) <= 3) ClickedAt(point);
    }

    private async void MarkSelection(Tool tool)
    {
        if (!HasSelection) return;
        var (start, end) = Ordered();
        var made = new List<Mark>();
        var slots = _slots;
        for (int page = start.Page; page <= end.Page; page++)
        {
            var text = await TextOfAsync(page);
            if (slots != _slots) return; // the pages moved meanwhile
            var quads = text.Lines(page == start.Page ? start.Index : 0, page == end.Page ? end.Index : text.Count - 1);
            if (quads.Count == 0) continue;
            var area = new NormRect(quads.Min(q => q.Left), quads.Min(q => q.Top), quads.Max(q => q.Right), quads.Max(q => q.Bottom));
            var kind = tool switch { Tool.Underline => MarkKind.Underline, Tool.StrikeOut => MarkKind.StrikeOut, _ => MarkKind.Highlight };
            made.Add(Core.Mark.Added(_slots[page].Ref, kind, area) with
            {
                Quads = quads,
                Colour = kind == MarkKind.Highlight ? _highlightColour : _inkColour,
                Author = Program.Settings.AuthorName ?? "",
            });
        }
        ClearSelection();
        if (made.Count > 0) await ReviseMarksAsync(state => made.Aggregate(state, (all, mark) => all.Put(mark)));
    }

    /// <summary>Whether clicking an annotation says something: its comment or its picture, unless its words are drawn on the page already.</summary>
    private static bool Shows(Mark mark) => mark.Kind is not (MarkKind.Text or MarkKind.Stamp) && (mark.Text.Length > 0 || (mark.Kind == MarkKind.Note && mark.Picture is not null));

    private void ShowComment(Mark mark, Point at)
    {
        var panel = new StackPanel { Spacing = 8, MaxWidth = 320 };
        if (mark.Author.Length > 0) panel.Children.Add(new TextBlock { Text = mark.Author, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (mark.Text.Length > 0) panel.Children.Add(new TextBlock { Text = mark.Text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        if (mark.Picture is { } picture) panel.Children.Add(ImageOf(picture, 240));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var edit = new Button { Content = Strings.Get("EditComment") };
        var delete = new Button { Content = Strings.Get("DeleteMark") };
        buttons.Children.Add(edit);
        buttons.Children.Add(delete);
        panel.Children.Add(buttons);
        var flyout = new Flyout { Content = panel };
        edit.Click += (_, _) =>
        {
            flyout.Hide();
            EditWords(mark);
        };
        delete.Click += (_, _) =>
        {
            flyout.Hide();
            RemoveMark(mark);
        };
        flyout.ShowAt(Surface, new FlyoutShowOptions { Position = at });
    }

    // ---- the pointer ----

    /// <summary>How far a point is from a line between two others, in points of the page.</summary>
    private static double Distance(PageSize size, float x, float y, PagePoint a, PagePoint b)
    {
        double ax = a.X * size.Width, ay = a.Y * size.Height, bx = b.X * size.Width - ax, by = b.Y * size.Height - ay;
        double px = x * size.Width - ax, py = y * size.Height - ay;
        double length = bx * bx + by * by;
        double along = length <= 0 ? 0 : Math.Clamp((px * bx + py * by) / length, 0, 1);
        return Math.Sqrt(Math.Pow(px - along * bx, 2) + Math.Pow(py - along * by, 2));
    }

    /// <summary>The topmost annotation at a point of a page.</summary>
    private Mark? MarkAt(int page, float x, float y)
    {
        var size = SourceSize(_slots[page]);
        const double near = 5;
        float nearX = (float)(near / size.Width), nearY = (float)(near / size.Height);
        return MarksOn(page).LastOrDefault(mark =>
        {
            var area = mark.Area;
            bool around = new NormRect(area.Left - nearX, area.Top - nearY, area.Right + nearX, area.Bottom + nearY).Contains(x, y);
            if (!around) return false;
            if (mark.IsMarkup) return mark.Quads.Count == 0 || mark.Quads.Any(q => q.Contains(x, y));
            if (mark.Strokes.Count == 0) return true;
            return mark.Strokes.Any(s => s.Count == 1 ? Distance(size, x, y, s[0], s[0]) <= near + mark.Width
                : Enumerable.Range(1, s.Count - 1).Any(i => Distance(size, x, y, s[i - 1], s[i]) <= near + mark.Width / 2));
        });
    }

    private bool ClickableAt(Point point) => _tool == Tool.None && Under(point) is { Inside: true } hit
        && (BoxAt(hit.Element.Page, hit.X, hit.Y) is not null
            || MarkAt(hit.Element.Page, hit.X, hit.Y) is { } shown && Shows(shown));

    /// <returns>Whether the press belongs to a tool, so that it neither selects text nor follows a link.</returns>
    private bool ToolPressed(PointerRoutedEventArgs e)
    {
        if (_tool is Tool.None or Tool.Highlight or Tool.Underline or Tool.StrikeOut) return false;
        var point = e.GetCurrentPoint(Surface);
        if (Under(point.Position) is not { Inside: true } hit)
        {
            _picked = null;
            MarkAll();
            return true;
        }
        e.Handled = true;
        int page = hit.Element.Page;

        if (_tool == Tool.Select)
        {
            _resizing = _picked is { CanResize: true } held && held.Page == _slots[page].Ref && OnHandle(hit.Element, held, point.Position);
            if (!_resizing) _picked = MarkAt(page, hit.X, hit.Y);
            MarkAll();
            _draggedMark = _picked;
            if (_draggedMark is not { CanMove: true }) return true;
        }
        else if (_tool is Tool.Note or Tool.Stamp or Tool.Signature)
        {
            Place(hit.Element, hit.X, hit.Y);
            return true;
        }

        (_drawingOn, _fromX, _fromY) = (hit.Element, hit.X, hit.Y);
        _stroke.Clear();
        _stroke.Add(new PagePoint(hit.X, hit.Y, Pressure(point)));
        Surface.CancelDirectManipulations(); // a pen would otherwise scroll the page
        Surface.CapturePointer(e.Pointer);
        if (_tool == Tool.Pen)
        {
            _ink = new Polyline { Stroke = BrushOf(_inkColour), StrokeThickness = OnScreen(_lineWidth), StrokeLineJoin = PenLineJoin.Round };
            _ink.Points.Add(Local(hit.Element, hit.X, hit.Y));
            Drafts(hit.Element).Children.Add(_ink);
        }
        return true;
    }

    private static float Pressure(PointerPoint point) =>
        point.PointerDeviceType == PointerDeviceType.Pen ? point.Properties.Pressure : 0.5f;

    private static double OnScreen(float points) => points * DocumentLayout.DipsPerPoint;

    /// <summary>A place on a page, as fractions before turning, within its element.</summary>
    private static Point Local(PageElement element, float x, float y)
    {
        var (u, v) = Core.Turn.ToView(x, y, element.Turn);
        return new Point(u * element.Width, v * element.Height);
    }

    /// <summary>A point of the surface as fractions of one page, kept on it.</summary>
    private static (float X, float Y) OnPage(PageElement element, Point point)
    {
        var box = element.Box;
        float u = (float)Math.Clamp((point.X - box.X) / box.Width, 0, 1), v = (float)Math.Clamp((point.Y - box.Y) / box.Height, 0, 1);
        return Core.Turn.ToPage(u, v, element.Turn);
    }

    private bool ToolMoved(PointerRoutedEventArgs e)
    {
        if (_drawingOn is not { } element) return _tool is not (Tool.None or Tool.Highlight or Tool.Underline or Tool.StrikeOut);
        var point = e.GetCurrentPoint(Surface);
        var (x, y) = OnPage(element, point.Position);

        switch (_tool)
        {
            case Tool.Pen:
                // Every point the device reported, so a fast pen still draws smooth curves.
                foreach (var between in e.GetIntermediatePoints(Surface).Reverse())
                {
                    var (bx, by) = OnPage(element, between.Position);
                    var last = Local(element, _stroke[^1].X, _stroke[^1].Y);
                    var next = Local(element, bx, by);
                    if (Math.Abs(next.X - last.X) + Math.Abs(next.Y - last.Y) < 0.75) continue;
                    _stroke.Add(new PagePoint(bx, by, Pressure(between)));
                    _ink?.Points.Add(next);
                }
                break;
            case Tool.Select when _draggedMark is { } mark:
                Outline(element, Dragged(mark, x, y).Area);
                break;
            default:
                Preview(element, x, y);
                break;
        }
        return true;
    }

    private Mark Dragged(Mark mark, float x, float y)
    {
        float across = x - _fromX, down = y - _fromY;
        if (!_resizing) return mark.Moved(across, down);
        // The handle is at the bottom right as seen, which is another corner of a turned page.
        var seen = mark.Area.Turned(_drawingOn!.Turn);
        var (u, v) = Core.Turn.ToView(x, y, _drawingOn.Turn);
        var sized = seen with { Right = Math.Max(u, seen.Left + 0.01f), Bottom = Math.Max(v, seen.Top + 0.01f) };
        // A signature keeps its proportions.
        if (mark.Kind == MarkKind.Signature && seen.Right > seen.Left)
            sized = sized with { Bottom = seen.Top + (sized.Right - seen.Left) * (seen.Bottom - seen.Top) / (seen.Right - seen.Left) };
        return mark.Fitted(sized.Turned(4 - _drawingOn.Turn));
    }

    private void Preview(PageElement element, float x, float y)
    {
        DropUnfinished(element.Page);
        var a = Local(element, _fromX, _fromY);
        var b = Local(element, x, y);
        var brush = BrushOf(_inkColour);
        Shape shape;
        if (_tool is Tool.Line or Tool.Arrow) shape = new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y };
        else
        {
            shape = _tool == Tool.Ellipse ? new Ellipse() : new Rectangle();
            shape.Width = Math.Abs(b.X - a.X);
            shape.Height = Math.Abs(b.Y - a.Y);
            Canvas.SetLeft(shape, Math.Min(a.X, b.X));
            Canvas.SetTop(shape, Math.Min(a.Y, b.Y));
        }
        shape.Stroke = brush;
        shape.StrokeThickness = _tool == Tool.Text ? 1 : OnScreen(_lineWidth);
        Drafts(element).Children.Add(shape);
    }

    private bool ToolReleased(PointerRoutedEventArgs e)
    {
        if (_drawingOn is not { } element) return _tool is not (Tool.None or Tool.Highlight or Tool.Underline or Tool.StrikeOut);
        var (x, y) = OnPage(element, e.GetCurrentPoint(Surface).Position);
        _drawingOn = null;
        Surface.ReleasePointerCapture(e.Pointer);
        var page = element.Page;
        if (page >= _slots.Count) return true;

        if (_tool == Tool.Select)
        {
            var seen = Local(element, x, y);
            var from = Local(element, _fromX, _fromY);
            if (_draggedMark is { } mark && Math.Abs(seen.X - from.X) + Math.Abs(seen.Y - from.Y) > 3)
            {
                _drawingOn = element; // for the size worked out from it
                var changed = Dragged(mark, x, y);
                _drawingOn = null;
                _picked = changed;
                _ = ReviseMarksAsync(state => state.Put(changed));
            }
            _draggedMark = null;
            MarkAll();
            return true;
        }

        if (_tool == Tool.Pen)
        {
            var stroke = _stroke.ToArray();
            Add(element, Core.Mark.Added(_slots[page].Ref, MarkKind.Ink, Core.Mark.Around(stroke)) with
            {
                Strokes = [stroke],
                Colour = _inkColour,
                Width = _lineWidth,
            });
            return true;
        }

        var area = new NormRect(Math.Min(_fromX, x), Math.Min(_fromY, y), Math.Max(_fromX, x), Math.Max(_fromY, y));
        var size = SourceSize(_slots[page]);
        double width = (area.Right - area.Left) * size.Width, height = (area.Bottom - area.Top) * size.Height;
        if (_tool == Tool.Text)
        {
            DropUnfinished(element.Page);
            PlaceText(element, _fromX, _fromY, x, y);
            return true;
        }
        if (width + height < 6)
        {
            DropUnfinished(element.Page); // a click, not a shape
            return true;
        }
        if (_tool == Tool.SignArea)
        {
            DropUnfinished(element.Page);
            SignAreaDrawn(page, area);
            return true;
        }
        var kind = _tool switch { Tool.Ellipse => MarkKind.Ellipse, Tool.Line => MarkKind.Line, Tool.Arrow => MarkKind.Arrow, _ => MarkKind.Rectangle };
        Add(element, Core.Mark.Added(_slots[page].Ref, kind, area) with
        {
            Strokes = kind is MarkKind.Line or MarkKind.Arrow ? [[new PagePoint(_fromX, _fromY), new PagePoint(x, y)]] : [],
            Colour = _inkColour,
            Width = _lineWidth,
        });
        return true;
    }

    private async void Add(PageElement element, Mark mark)
    {
        var made = mark with { Author = Program.Settings.AuthorName ?? "" };
        int page = element.Page;
        if (_drafts.TryGetValue(page, out var layer))
            foreach (var shape in layer.Children.OfType<FrameworkElement>().Where(s => s.Tag is null)) shape.Tag = made;
        if (!await ReviseMarksAsync(state => state.Put(made))) DropDrafts(page, tag => ReferenceEquals(tag, made));
    }

    private void CancelDrawing()
    {
        if (_drawingOn is { } drawing) DropUnfinished(drawing.Page);
        _drawingOn = null;
        _draggedMark = null;
        Surface.ReleasePointerCaptures();
    }

    /// <summary>An area of a size in points as seen, with a given point at its top left or middle, kept on the page.</summary>
    private NormRect AreaAt(PageElement element, float x, float y, float width, float height, bool centred)
    {
        var shown = SourceSize(_slots[element.Page]).Turned(element.Turn);
        var (u, v) = Core.Turn.ToView(x, y, element.Turn);
        float w = Math.Min(width / shown.Width, 1), h = Math.Min(height / shown.Height, 1);
        float left = Math.Clamp(centred ? u - w / 2 : u, 0, 1 - w), top = Math.Clamp(centred ? v - h / 2 : v, 0, 1 - h);
        return new NormRect(left, top, left + w, top + h).Turned(4 - element.Turn);
    }

    /// <summary>A note or stamp, placed with one click.</summary>
    private async void Place(PageElement element, float x, float y)
    {
        if (_tool == Tool.Signature)
        {
            PlaceSignature(element, x, y);
            return;
        }
        var slot = _slots[element.Page];
        Mark mark;
        if (_tool == Tool.Note)
        {
            var area = AreaAt(element, x, y, Appearance.NoteSize, Appearance.NoteSize, centred: true);
            if (await AskNoteAsync("NewNote", "", null) is not { } note) return;
            mark = Core.Mark.Added(slot.Ref, MarkKind.Note, area) with { Text = note.Text, Picture = note.Picture, Colour = 0xFFD54F, Upright = element.Turn };
        }
        else
        {
            var words = _stamp1.StartsWith('\n') ? _stamp1[1..] : Strings.Get("Stamp" + _stamp1).ToUpperInvariant();
            float wide = Math.Max(Appearance.Measure(words, Appearance.Bold, 20) + 28, 90);
            mark = Core.Mark.Added(slot.Ref, MarkKind.Stamp, AreaAt(element, x, y, wide, 36, centred: true)) with
            {
                Text = words,
                Colour = _inkColour,
                Upright = element.Turn,
            };
        }
        if (element.Page < _slots.Count && _slots[element.Page] == slot) Add(element, mark);
    }

    private async void PlaceText(PageElement element, float fromX, float fromY, float toX, float toY)
    {
        var slot = _slots[element.Page];
        var shown = SourceSize(slot).Turned(element.Turn);
        var (u1, v1) = Core.Turn.ToView(fromX, fromY, element.Turn);
        var (u2, v2) = Core.Turn.ToView(toX, toY, element.Turn);
        // A click gives a box of a usual width; a drag, the width drawn.
        float width = Math.Abs(u2 - u1) * shown.Width;
        if (width < 40) width = 200;
        var (x, y) = Core.Turn.ToPage(Math.Min(u1, u2), Math.Min(v1, v2), element.Turn);

        if (await AskWordsAsync("NewText", "", drawn: true) is not { Length: > 0 } words) return;
        if (element.Page >= _slots.Count || _slots[element.Page] != slot) return;
        float height = Appearance.TextHeight(words, _textSize, width);
        Add(element, Core.Mark.Added(slot.Ref, MarkKind.Text, AreaAt(element, x, y, width, height, centred: false)) with
        {
            Text = words,
            Colour = _inkColour,
            FontSize = _textSize,
            Upright = element.Turn,
        });
    }

    // ---- the picked annotation ----

    private const double HandleSize = 10;

    private bool OnHandle(PageElement element, Mark mark, Point point)
    {
        var area = mark.Area.Turned(element.Turn);
        double x = element.Box.X + area.Right * element.Width, y = element.Box.Y + area.Bottom * element.Height;
        double reach = HandleSize / Scroller.ZoomFactor + 2;
        return Math.Abs(point.X - x) <= reach && Math.Abs(point.Y - y) <= reach;
    }

    private void ShowPicked(PageElement element)
    {
        element.Picked.Children.Clear();
        if (_picked is not { } mark || element.Page >= _slots.Count || _slots[element.Page].Ref != mark.Page) return;
        Frame(element.Picked, element, mark.Area, mark.CanResize);
    }

    private void Outline(PageElement element, NormRect area)
    {
        element.Picked.Children.Clear();
        Frame(element.Picked, element, area, handle: false);
    }

    private void Frame(Canvas on, PageElement element, NormRect area, bool handle)
    {
        var turned = area.Turned(element.Turn);
        var brush = BrushOf(0x3D7BE0);
        double left = turned.Left * element.Width, top = turned.Top * element.Height;
        double width = Math.Max((turned.Right - turned.Left) * element.Width, 1), height = Math.Max((turned.Bottom - turned.Top) * element.Height, 1);
        var frame = new Rectangle { Width = width + 4, Height = height + 4, Stroke = brush, StrokeThickness = 1.5, StrokeDashArray = [3, 2] };
        Canvas.SetLeft(frame, left - 2);
        Canvas.SetTop(frame, top - 2);
        on.Children.Add(frame);
        if (!handle) return;
        double size = HandleSize / Scroller.ZoomFactor;
        var grip = new Rectangle { Width = size, Height = size, Fill = brush };
        Canvas.SetLeft(grip, left + width - size / 2);
        Canvas.SetTop(grip, top + height - size / 2);
        on.Children.Add(grip);
    }

    /// <summary>Keys for the picked annotation: delete it, edit its words, or nudge it.</summary>
    private bool OnMarkKey(VirtualKey key)
    {
        if (_tool != Tool.Select || _picked is not { } mark) return false;
        if (key == VirtualKey.Delete) RemoveMark(mark);
        else if (key == VirtualKey.Enter && mark.Kind != MarkKind.Signature) EditWords(mark);
        else if (mark.CanMove && key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)
        {
            int page = -1;
            for (int i = 0; i < _slots.Count && page < 0; i++)
                if (_slots[i].Ref == mark.Page) page = i;
            if (page < 0) return false;
            // Two points at a time, in the direction seen on screen.
            var shown = SourceSize(_slots[page]).Turned(TurnOf(page));
            var seen = mark.Area.Turned(TurnOf(page));
            float du = (key == VirtualKey.Left ? -2 : key == VirtualKey.Right ? 2 : 0) / shown.Width;
            float dv = (key == VirtualKey.Up ? -2 : key == VirtualKey.Down ? 2 : 0) / shown.Height;
            var to = new NormRect(seen.Left + du, seen.Top + dv, seen.Right + du, seen.Bottom + dv).Turned(4 - TurnOf(page));
            var moved = mark.Fitted(to);
            _picked = moved;
            _ = ReviseMarksAsync(state => state.Put(moved));
        }
        else return false;
        return true;
    }

    // ---- what has been drawn and is not yet on the page ----

    /// <summary>
    /// Strokes and shapes are kept above the pages, not in them: a page is drawn anew after each
    /// one, and the next must stay in sight meanwhile.
    /// </summary>
    private readonly Dictionary<int, Canvas> _drafts = [];

    private Canvas Drafts(PageElement element)
    {
        if (_drafts.TryGetValue(element.Page, out var layer)) return layer;
        layer = new Canvas { Width = element.Box.Width, Height = element.Box.Height, IsHitTestVisible = false };
        Canvas.SetLeft(layer, element.Box.X);
        Canvas.SetTop(layer, element.Box.Y);
        Canvas.SetZIndex(layer, 5);
        Surface.Children.Add(layer);
        return _drafts[element.Page] = layer;
    }

    private void DropDrafts(int page, Func<object?, bool> unwanted)
    {
        if (!_drafts.TryGetValue(page, out var layer)) return;
        foreach (var shape in layer.Children.OfType<FrameworkElement>().Where(s => unwanted(s.Tag)).ToArray())
            layer.Children.Remove(shape);
    }

    /// <summary>What is still being drawn, and belongs to no annotation yet.</summary>
    private void DropUnfinished(int page) => DropDrafts(page, tag => tag is null);

    /// <summary>Those the page now shows for itself.</summary>
    private void DropDrafts(int page, object[] shown) => DropDrafts(page, tag => tag is Mark mark && shown.Contains(mark));

    /// <summary>Those whose annotation has since been undone or changed.</summary>
    private void DropStaleDrafts()
    {
        foreach (var page in _drafts.Keys.ToArray())
        {
            var marks = MarksOn(page);
            DropDrafts(page, tag => tag is Mark mark && !marks.Contains(mark));
        }
    }

    /// <summary>A click or tap while reading: fill a field, or show what an annotation says.</summary>
    private void ClickedAt(Point point)
    {
        if (LinkAt(point) is not null || Under(point) is not { Inside: true } hit) return;
        if (BoxAt(hit.Element.Page, hit.X, hit.Y) is { } box) UseField(hit.Element.Page, box);
        else if (MarkAt(hit.Element.Page, hit.X, hit.Y) is { } mark && Shows(mark))
            ShowComment(mark, point);
    }

    private void TappedAt(Point point)
    {
        if (_tool == Tool.None) ClickedAt(point);
        else if (_tool is Tool.Note or Tool.Stamp or Tool.Signature && Under(point) is { Inside: true } hit) Place(hit.Element, hit.X, hit.Y);
    }
}
