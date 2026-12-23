using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;
using VitraPdf.Core;
using VitraPdf.RenderHost;
using Windows.Foundation;
using Windows.System;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace VitraPdf.App.Reader;

/// <summary>Shows one document. Scrolling and pinch zoom belong to the ScrollViewer; this decides what to draw.</summary>
public sealed partial class ReaderView : UserControl, IDisposable
{
    private enum Fit { None, Width, Page }

    private string _path;
    private readonly Stopwatch _sinceOpen = Stopwatch.StartNew();
    private readonly Dictionary<int, PageElement> _elements = [];
    private DocumentRef _document;
    private IReadOnlyList<PageSize> _pages = [];
    private DocumentLayout? _layout;
    private LayoutMode _mode = LayoutMode.Continuous;
    private PageColours _colours;
    private Fit _fit = Fit.Width;
    private double _fitZoom = 1, _scaleSeen, _startDown, _placedDown, _startZoom = 1;
    private DispatcherQueueTimer? _arriving;
    private int _current, _turn;
    private (double Horizontal, double Vertical, float Zoom) _view = (0, 0, 1);
    private bool _placed, _settling, _locked, _prompting, _shownFirstPage, _disposed;

    public ReaderView(string path, PageColours colours)
    {
        _path = path;
        _colours = colours;
        _document = DocumentRef.For(path);
        InitializeComponent();
        NoticeLife.Attach(Notice);
        PanelTabs.SelectedItem = PagesTab;
        ShowChoices();
        AddShortcuts();
        PanelRow.OfferMenus(MarksList);
        PanelRow.OfferMenus(OutlineList);
        PanelRow.OfferMenus(NotesList);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Scroller.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnWheel), handledEventsToo: true);
        WireSelection();
        WireMarks();
        Watch();
        OpenDocument(); // before the view is on screen, so the worker gets going at once
    }

    /// <summary>The page colours were changed from this tab's menu.</summary>
    public event Action<PageColours>? ColoursChanged;

    public event Action? FullScreenRequested;

    private bool Single => _mode == LayoutMode.Single;

    private double DisplayScale => XamlRoot?.RasterizationScale ?? 1;

    // ---- opening ----

    private async void OpenDocument()
    {
        try
        {
            var info = await Program.Renderer.OpenAsync(_document);
            if (_disposed) return;
            switch (info.Status)
            {
                case OpenStatus.Ok:
                    _mayPrint = info.MayPrint;
                    StartSession(info);
                    await RememberAsync(info.Pages.Count);
                    if (!_disposed) Ready();
                    break;
                case OpenStatus.NeedsPassword:
                    _locked = true;
                    ShowMessage(Strings.Get(_document.Password is null ? "Locked" : "WrongPassword"), askPassword: true);
                    if (IsLoaded) AskPassword();
                    break;
                default:
                    ShowMessage(Strings.Get(File.Exists(_path) ? "CannotOpen" : "FileMissing"));
                    break;
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log.Error("Opening failed: {Error}", error.GetType().Name);
            ShowMessage(Strings.Get("CannotOpen"));
        }
    }

    private void Ready()
    {
        var pages = _pages;
        _locked = false;
        Busy.IsActive = false;
        Message.Visibility = Visibility.Collapsed;
        if (pages.Count == 0)
        {
            ShowMessage(Strings.Get("CannotOpen"));
            return;
        }

        if (_wantedPage >= 0) (_current, _startDown, _wantedPage) = (_wantedPage, 0, -1);
        _current = Math.Clamp(_current, 0, pages.Count - 1);
        Tools.IsHitTestVisible = true;
        Tools.Opacity = 1;
        PageCountText.Text = $"/ {pages.Count}";
        PageBox.Text = $"{_current + 1}";
        Arrange();
        FillPanel();
        if (IsLoaded) Scroller.Focus(FocusState.Programmatic);
        Later(Place);
    }

    private void ShowMessage(string text, bool askPassword = false)
    {
        Busy.IsActive = false;
        MessageText.Text = text;
        PasswordButton.Visibility = askPassword ? Visibility.Visible : Visibility.Collapsed;
        Message.Visibility = Visibility.Visible;
    }

    private void OnPasswordClick(object sender, RoutedEventArgs e) => AskPassword();

    private async void AskPassword()
    {
        if (_prompting || XamlRoot is null) return;
        _prompting = true;
        try
        {
            var box = new PasswordBox();
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = Strings.Get("PasswordTitle"),
                Content = box,
                PrimaryButtonText = Strings.Get("PasswordOpen"),
                CloseButtonText = Strings.Get("Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _disposed) return;

            _document = DocumentRef.For(_path, box.Password);
            Message.Visibility = Visibility.Collapsed;
            Busy.IsActive = true;
            OpenDocument();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another dialog is already open; the button stays.
        }
        finally
        {
            _prompting = false;
        }
    }

    // ---- layout and drawing ----

    /// <summary>Lays out the pages (or the single page) and drops what was drawn for the old layout.</summary>
    private void Arrange()
    {
        ClearElements();
        // Until the view is placed again, scroll positions say nothing about where the reader is:
        // a smaller surface makes the ScrollViewer report clamped ones, some of them late.
        _placed = false;
        _settling = true;
        _layout = Single
            ? new DocumentLayout([_pages[_current].Turned(_turn)])
            : new DocumentLayout(_pages.Select(p => p.Turned(_turn)).ToArray(), _mode);
        Surface.Width = _layout.Width;
        Surface.Height = _layout.Height;
        ShowStepButtons();
    }

    private PageBox BoxOf(int page) => _layout![Single ? 0 : page];

    private void Later(Action work) => ((App)Application.Current).Post(DispatcherQueue, work, DispatcherQueuePriority.Low);

    /// <summary>First view of a new layout: apply the zoom and go to where the reader should be.</summary>
    private void Place()
    {
        if (_disposed || !IsLoaded || _layout is null || Scroller.ViewportWidth <= 0) return;
        _placed = true;
        Scroller.UpdateLayout(); // so the new size is known before scrolling in it
        var zoom = FitZoom() ?? _startZoom;
        var box = BoxOf(_current);
        var top = _startDown > 0 ? box.Y + _startDown * box.Height
            : _current == 0 ? 0 : box.Y - DocumentLayout.Gap;
        _placedDown = _startDown;
        _startDown = 0;
        Scroller.ChangeView(0, top * zoom, (float)zoom, disableAnimation: true);
        ShowZoom(zoom);
        PageBox.Text = $"{_current + 1}";
        Later(() => Update(settled: true));
        Settle(top * zoom, zoom);
    }

    /// <summary>
    /// Waits for the ScrollViewer to get where Place sent it, which takes a frame or a few, and only
    /// then believes its positions again.
    /// </summary>
    private void Settle(double offset, double zoom)
    {
        _arriving?.Stop();
        var timer = _arriving = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(30);
        int waited = 0;
        timer.Tick += (_, _) =>
        {
            bool there = Math.Abs(Scroller.ZoomFactor - zoom) < 0.001
                && Math.Abs(Scroller.VerticalOffset - Math.Clamp(offset, 0, Scroller.ScrollableHeight)) < 2;
            if (!there && ++waited < 30) return;
            timer.Stop();
            _settling = false;
            _view = (Scroller.HorizontalOffset, Scroller.VerticalOffset, Scroller.ZoomFactor);
            Update(settled: true);
        };
        timer.Start();
    }

    /// <summary>The zoom the view is heading for; the ScrollViewer reports a new one only a little later.</summary>
    private double TargetZoom => _fit == Fit.None ? Scroller.ZoomFactor : _fitZoom;

    private double? FitZoom()
    {
        if (_fit == Fit.None || _layout is null) return null;
        _fitZoom = (float)(_fit == Fit.Width
            ? Zoom.FitWidth(Scroller.ViewportWidth, _layout)
            : Zoom.FitPage(Scroller.ViewportWidth, Scroller.ViewportHeight, Single ? _layout[0] : _layout.Spread(_current)));
        return _fitZoom;
    }

    private void Update(bool settled)
    {
        if (_disposed || !_placed || _layout is null || Scroller.ViewportHeight <= 0 || !IsLoaded) return;

        double zoom = Scroller.ZoomFactor;
        double top = Scroller.VerticalOffset / zoom, height = Scroller.ViewportHeight / zoom;
        // When the pages are narrower than the window they are centred, and the offset stays at zero.
        double left = Scroller.HorizontalOffset / zoom, width = Scroller.ViewportWidth / zoom;

        var (first, last) = Single ? (_current, _current) : _layout.Visible(top, top + height);
        int from = Single ? _current : Math.Max(0, first - 1), to = Single ? _current : Math.Min(_pages.Count - 1, last + 1);

        foreach (var page in _elements.Keys.Where(p => p < from || p > to).ToArray())
        {
            _elements[page].Dispose();
            Surface.Children.Remove(_elements[page]);
            _elements.Remove(page);
            if (_outgoing.Remove(page, out var covering)) Surface.Children.Remove(covering);
            if (_drafts.Remove(page, out var drawn)) Surface.Children.Remove(drawn);
        }

        _scaleSeen = DisplayScale;
        // Visible pages are asked for last, so they are served first.
        for (int page = from; page <= to; page++) if (page < first || page > last) Draw(page, false);
        for (int page = last; page >= first; page--) Draw(page, true);

        if (!Single && !_settling) SetCurrent(_layout.PageAt(top + height * 0.4));

        void Draw(int page, bool visible)
        {
            var box = BoxOf(page);
            if (!_elements.TryGetValue(page, out var element))
            {
                element = MakeElement(page);
                _elements.Add(page, element);
                Surface.Children.Add(element);
                Mark(element);
                LoadTextAndLinks(page);
                EnsurePreview(_slots[page]);
            }
            var view = new Rect(left - box.X, top - box.Y, width, height);
            view.Intersect(new Rect(0, 0, box.Width, box.Height));
            element.Update(zoom * _scaleSeen, view, visible, settled);
        }
    }

    private PageElement MakeElement(int page)
    {
        var (document, source) = Drawn(page);
        var element = new PageElement(document, page, source, SourceSize(_slots[page]), BoxOf(page),
            string.Format(Strings.Get("PageName"), page + 1), TurnOf(page), _colours);
        element.Words = () => page < _slots.Count && _texts.TryGet(KeyOf(page), out var text) ? text.Substring(0, text.Count - 1) : null;
        element.Sharpened += OnSharpened;
        return element;
    }

    private void OnSharpened(PageElement element)
    {
        if (_shownFirstPage) return;
        _shownFirstPage = true;
        using var process = Process.GetCurrentProcess();
        Log.Information("First page sharp {SinceOpen:F0} ms after opening ({SinceStart:F0} ms after start)",
            _sinceOpen.Elapsed.TotalMilliseconds, (DateTime.Now - process.StartTime).TotalMilliseconds);
        RunBenchmarkIfAsked();
    }

    private void ClearElements()
    {
        CloseField(keep: !_disposed);
        foreach (var element in _elements.Values) element.Dispose();
        _elements.Clear();
        Surface.Children.Clear();
        _outgoing.Clear();
        _drafts.Clear();
    }

    private void SetCurrent(int page)
    {
        if (page == _current) return;
        _current = page;
        if (PageBox.FocusState == FocusState.Unfocused) PageBox.Text = $"{page + 1}";
        ShowStepButtons();
        SelectThumbnail();
        if (ShownSection == Section.Labels) FillInspector(); // it speaks of this page
    }

    private int _wantedPage = -1; // asked for before the document was ready

    /// <summary>Goes to a page, now or once the document has opened.</summary>
    internal void ShowPage(int page)
    {
        if (_layout is null || !_placed) _wantedPage = page;
        else Show(new Place(Math.Clamp(page, 0, _pages.Count - 1), 0));
    }

    // ---- moving around ----

    /// <summary>Where the top of the window is now.</summary>
    private Place Here()
    {
        if (_layout is null || !_placed) return new Place(_current, _startDown);
        if (_settling) return new Place(_current, _placedDown);
        double top = Scroller.VerticalOffset / Scroller.ZoomFactor;
        int page = Single ? _current : _layout.PageAt(top + 1);
        var box = BoxOf(page);
        return new Place(page, Math.Clamp((top - box.Y) / box.Height, 0, 1));
    }

    /// <summary>Scrolls so the given point of a page is at the top of the window.</summary>
    private void Show(Place place)
    {
        if (_layout is null) return;
        int page = Math.Clamp(place.Page, 0, _pages.Count - 1);
        if (Single && page != _current)
        {
            SetCurrent(page);
            _startDown = place.Down;
            _startZoom = Scroller.ZoomFactor;
            Arrange();
            Later(Place);
        }
        else
        {
            var box = BoxOf(page);
            var top = place.Down > 0 ? box.Y + place.Down * box.Height : box.Y - DocumentLayout.Gap;
            Scroller.ChangeView(null, top * TargetZoom, (float)TargetZoom, true);
            SetCurrent(page);
        }
        PageBox.Text = $"{page + 1}";
    }

    /// <summary>A jump the reader can go back from.</summary>
    private void Jump(Place place)
    {
        _navigation.Leaving(Here());
        Show(place);
        ShowHistory();
    }

    private void GoTo(int page) => Jump(new Place(Math.Clamp(page, 0, Math.Max(_pages.Count - 1, 0)), 0));

    /// <summary>Goes to the page, or the row of two pages, before or after this one. Where a layout has several on view, from the first.</summary>
    private void Turn1(int step)
    {
        if (_layout is null || !_placed || _pages.Count == 0) return;
        int to = Single ? Math.Clamp(_current + step, 0, _pages.Count - 1) : _layout.Step(_current, step);
        if (to != _current) Show(new Place(to, 0));
    }

    private void ShowStepButtons()
    {
        bool ready = _layout is not null && _pages.Count > 0;
        PreviousPageButton.IsEnabled = ready && _current > 0;
        NextPageButton.IsEnabled = ready && (Single ? _current < _pages.Count - 1 : _layout!.Step(_current, 1) != _current);
    }

    private void OnPreviousPage(object sender, RoutedEventArgs e) => StepByButton(-1);

    private void OnNextPage(object sender, RoutedEventArgs e) => StepByButton(1);

    private void StepByButton(int step)
    {
        Turn1(step);
        Scroller.Focus(FocusState.Programmatic); // so the arrow keys carry on from here
    }

    // ---- events ----

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        XamlRoot.Changed += OnDisplayChanged;
        if (_locked) AskPassword();
        if (_layout is null) return;
        if (!_placed)
        {
            Later(Place);
            return;
        }
        // Back from another tab: return to where we were.
        var view = _view;
        Later(() =>
        {
            Scroller.ChangeView(view.Horizontal, view.Vertical, view.Zoom, true);
            Scroller.Focus(FocusState.Programmatic);
            Update(settled: true);
        });
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is not null) XamlRoot.Changed -= OnDisplayChanged;
        if (IsLoaded) return;
        SaveState();
        ClearElements(); // hidden tabs hold no bitmaps outside the cache
    }

    private void OnDisplayChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (sender.RasterizationScale != _scaleSeen) Update(settled: true); // moved to another monitor
    }

    private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!IsLoaded || !_placed) return;
        if (_settling)
        {
            Update(settled: !e.IsIntermediate); // draw, but take nothing else from this report
            return;
        }
        var last = _view.Zoom;
        _view = (Scroller.HorizontalOffset, Scroller.VerticalOffset, Scroller.ZoomFactor);
        // Zoomed by hand. A report of the old zoom arriving late, after the window changed size, is not that.
        if (Math.Abs(Scroller.ZoomFactor - last) > 0.001 && Math.Abs(Scroller.ZoomFactor - _fitZoom) > 0.001) _fit = Fit.None;
        ShowZoom(Scroller.ZoomFactor);
        Update(settled: !e.IsIntermediate);
        if (!e.IsIntermediate) SaveSoon();
    }

    private void OnScrollerSize(object sender, SizeChangedEventArgs e)
    {
        if (_layout is null) return;
        if (!_placed)
        {
            Place();
            return;
        }
        if (FitZoom() is { } zoom) SetZoom(zoom);
        Later(() => Update(settled: true));
    }

    private void ShowZoom(double zoom) => ZoomButton.Content = $"{zoom * 100:F0}%";

    /// <summary>Changes the zoom around the middle of the window.</summary>
    private void SetZoom(double zoom)
    {
        double old = Scroller.ZoomFactor, halfWidth = Scroller.ViewportWidth / 2, halfHeight = Scroller.ViewportHeight / 2;
        Scroller.ChangeView((Scroller.HorizontalOffset + halfWidth) / old * zoom - halfWidth,
            (Scroller.VerticalOffset + halfHeight) / old * zoom - halfHeight, (float)zoom, true);
        ShowZoom(zoom);
    }

    private void ZoomByHand(double zoom)
    {
        _fit = Fit.None;
        SetZoom(zoom);
    }

    private void UseFit(Fit fit)
    {
        _fit = fit;
        if (FitZoom() is not { } zoom) return;
        SetZoom(zoom);
        if (fit == Fit.Page && !Single) Show(new Place(_current, 0));
    }

    private void OnZoomIn(object sender, RoutedEventArgs e) => ZoomByHand(Zoom.In(Scroller.ZoomFactor));

    private void OnZoomOut(object sender, RoutedEventArgs e) => ZoomByHand(Zoom.Out(Scroller.ZoomFactor));

    private void OnFitWidth(object sender, RoutedEventArgs e) => UseFit(Fit.Width);

    private void OnFitPage(object sender, RoutedEventArgs e) => UseFit(Fit.Page);

    private void OnActualSize(object sender, RoutedEventArgs e) => ZoomByHand(1);

    private void OnPageBoxKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        if (int.TryParse(PageBox.Text, out var number)) GoTo(number - 1);
        PageBox.Text = $"{_current + 1}";
        Scroller.Focus(FocusState.Programmatic);
    }

    /// <summary>In single-page view, moving past the end of a page turns it.</summary>
    private void OnScrollerKey(object sender, KeyRoutedEventArgs e)
    {
        if (OnMarkKey(e.Key)) e.Handled = true;
        if (e.Handled || _layout is null) return;
        bool fitsAcross = Scroller.ScrollableWidth <= 1, plain = !Held(VirtualKey.Menu) && !Held(VirtualKey.Control);
        // Sideways, with nothing to scroll that way, always means another page, in any layout.
        int sideways = !fitsAcross || !plain ? 0 : e.Key switch { VirtualKey.Right => 1, VirtualKey.Left => -1, _ => 0 };
        if (sideways != 0)
        {
            e.Handled = true;
            Turn1(sideways);
            return;
        }
        if (!Single) return;
        bool atTop = Scroller.VerticalOffset <= 1, atEnd = Scroller.VerticalOffset >= Scroller.ScrollableHeight - 1;
        int step = e.Key switch
        {
            VirtualKey.PageDown or VirtualKey.Down when atEnd => 1,
            VirtualKey.PageUp or VirtualKey.Up when atTop => -1,
            _ => 0,
        };
        if (step == 0) return;
        e.Handled = true;
        // Paging backwards lands at the end of the previous page.
        if (step < 0 && _current > 0) Show(new Place(_current - 1, 0.999));
        else Turn1(step);
    }

    private long _lastTurned;

    /// <summary>
    /// In single-page view the wheel carries on from the end of a page to the next, and back. One notch
    /// turns one page: the rest of a free-spinning wheel is let go by.
    /// </summary>
    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (!Single || _layout is null || Held(VirtualKey.Control)) return;
        var delta = e.GetCurrentPoint(Scroller).Properties.MouseWheelDelta;
        if (delta == 0) return;
        int step = -Math.Sign(delta);
        bool atEdge = step > 0 ? Scroller.VerticalOffset >= Scroller.ScrollableHeight - 1 : Scroller.VerticalOffset <= 1;
        if (!atEdge || Environment.TickCount64 - _lastTurned < 350) return;
        _lastTurned = Environment.TickCount64;
        if (step < 0 && _current > 0) Show(new Place(_current - 1, 0.999));
        else Turn1(step);
    }

    private static bool Held(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    public void Dispose()
    {
        if (_disposed) return;
        SaveState();
        _disposed = true;
        StopWatching();
        _search?.Cancel();
        ClearElements();
        foreach (var request in _thumbnailRequests.Values) request.Cancel();
        EndSession();
        Forget(_document);
    }

    private static void Forget(DocumentRef document)
    {
        Program.Renderer.Close(document);
        Bitmaps.Forget(document);
    }
}
