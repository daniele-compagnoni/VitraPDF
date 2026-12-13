using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;
using VitraPdf.Core;
using VitraPdf.RenderHost;
using Windows.Foundation;
using Windows.System;

namespace VitraPdf.App.Reader;

/// <summary>Shows one document. Scrolling and pinch zoom belong to the ScrollViewer; this decides what to draw.</summary>
public sealed partial class ReaderView : UserControl, IDisposable
{
    private enum Fit { None, Width, Page }

    private readonly string _path;
    private readonly Stopwatch _sinceOpen = Stopwatch.StartNew();
    private readonly Dictionary<int, PageElement> _elements = [];
    private readonly Dictionary<Image, CancellationTokenSource> _thumbnailRequests = [];
    private DocumentRef _document;
    private IReadOnlyList<PageSize> _pages = [];
    private DocumentLayout? _layout;
    private Fit _fit = Fit.Width;
    private double _fitZoom = 1, _scaleSeen;
    private int _current;
    private (double Horizontal, double Vertical, float Zoom) _place = (0, 0, 1);
    private bool _placed, _locked, _prompting, _shownFirstPage, _disposed;

    public ReaderView(string path)
    {
        _path = path;
        _document = DocumentRef.For(path);
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Scroller.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnWheel), handledEventsToo: true);
        Watch();
        OpenDocument(); // before the view is on screen, so the worker gets going at once
    }

    private bool Single => SingleButton.IsChecked == true;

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
                    Ready(info.Pages);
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

    private void Ready(IReadOnlyList<PageSize> pages)
    {
        _locked = false;
        _pages = pages;
        Busy.IsActive = false;
        Message.Visibility = Visibility.Collapsed;
        if (pages.Count == 0)
        {
            ShowMessage(Strings.Get("CannotOpen"));
            return;
        }

        _current = Math.Clamp(_current, 0, pages.Count - 1);
        Tools.IsHitTestVisible = true;
        Tools.Opacity = 1;
        PageCountText.Text = $"/ {pages.Count}";
        PageBox.Text = $"{_current + 1}";
        Arrange();
        FillThumbnails();
        if (IsLoaded) Scroller.Focus(FocusState.Programmatic);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Place);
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

    /// <summary>Lays out the column (or the single page) and drops what was drawn for the old layout.</summary>
    private void Arrange()
    {
        ClearElements();
        _layout = new DocumentLayout(Single ? [_pages[_current]] : _pages);
        Surface.Width = _layout.Width;
        Surface.Height = _layout.Height;
    }

    private PageBox BoxOf(int page) => _layout![Single ? 0 : page];

    /// <summary>First view of a new layout: apply the zoom and go to the current page.</summary>
    private void Place()
    {
        if (_disposed || !IsLoaded || _layout is null || Scroller.ViewportWidth <= 0) return;
        _placed = true;
        var zoom = FitZoom() ?? Scroller.ZoomFactor;
        var top = _current == 0 ? 0 : (BoxOf(_current).Y - DocumentLayout.Gap) * zoom;
        Scroller.ChangeView(0, top, (float)zoom, disableAnimation: true);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Update(settled: true));
    }

    private double? FitZoom()
    {
        if (_fit == Fit.None || _layout is null) return null;
        _fitZoom = (float)(_fit == Fit.Width
            ? Zoom.FitWidth(Scroller.ViewportWidth, _layout)
            : Zoom.FitPage(Scroller.ViewportWidth, Scroller.ViewportHeight, BoxOf(_current)));
        return _fitZoom;
    }

    private void Update(bool settled)
    {
        if (_disposed || !_placed || _layout is null || Scroller.ViewportHeight <= 0 || !IsLoaded) return;

        double zoom = Scroller.ZoomFactor;
        double top = Scroller.VerticalOffset / zoom, height = Scroller.ViewportHeight / zoom;
        // When the column is narrower than the window it is centred, and the offset stays at zero.
        double left = Scroller.HorizontalOffset / zoom, width = Scroller.ViewportWidth / zoom;

        var (first, last) = Single ? (_current, _current) : _layout.Visible(top, top + height);
        int from = Single ? _current : Math.Max(0, first - 1), to = Single ? _current : Math.Min(_pages.Count - 1, last + 1);

        foreach (var page in _elements.Keys.Where(p => p < from || p > to).ToArray())
        {
            _elements[page].Dispose();
            Surface.Children.Remove(_elements[page]);
            _elements.Remove(page);
        }

        _scaleSeen = DisplayScale;
        // Visible pages are asked for last, so they are served first.
        for (int page = from; page <= to; page++) if (page < first || page > last) Draw(page, false);
        for (int page = last; page >= first; page--) Draw(page, true);

        if (!Single) SetCurrent(_layout.PageAt(top + height * 0.4));

        void Draw(int page, bool visible)
        {
            var box = BoxOf(page);
            if (!_elements.TryGetValue(page, out var element))
            {
                element = new PageElement(_document, page, _pages[page], box, string.Format(Strings.Get("PageName"), page + 1));
                element.Sharpened += OnSharpened;
                _elements.Add(page, element);
                Surface.Children.Add(element);
            }
            var view = new Rect(left - box.X, top - box.Y, width, height);
            view.Intersect(new Rect(0, 0, box.Width, box.Height));
            element.Update(zoom * _scaleSeen, view, visible, settled);
        }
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
        foreach (var element in _elements.Values) element.Dispose();
        _elements.Clear();
        Surface.Children.Clear();
    }

    private void SetCurrent(int page)
    {
        if (page == _current) return;
        _current = page;
        if (PageBox.FocusState == FocusState.Unfocused) PageBox.Text = $"{page + 1}";
        if (Thumbs.Visibility == Visibility.Visible)
        {
            Thumbs.SelectedIndex = page;
            Thumbs.ScrollIntoView(Thumbs.SelectedItem);
        }
    }

    private void GoTo(int page, bool atEnd = false)
    {
        if (_layout is null) return;
        page = Math.Clamp(page, 0, _pages.Count - 1);
        if (Single)
        {
            if (page == _current) return;
            SetCurrent(page);
            Arrange();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                Place();
                if (atEnd) Scroller.ChangeView(null, double.MaxValue, null, true);
            });
        }
        else
        {
            Scroller.ChangeView(null, (BoxOf(page).Y - DocumentLayout.Gap) * Scroller.ZoomFactor, null, true);
            SetCurrent(page);
        }
        PageBox.Text = $"{page + 1}";
    }

    // ---- events ----

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        XamlRoot.Changed += OnDisplayChanged;
        if (_locked) AskPassword();
        if (_layout is null) return;
        if (!_placed)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Place);
            return;
        }
        // Back from another tab: return to where we were.
        var place = _place;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            Scroller.ChangeView(place.Horizontal, place.Vertical, place.Zoom, true);
            Scroller.Focus(FocusState.Programmatic);
            Update(settled: true);
        });
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is not null) XamlRoot.Changed -= OnDisplayChanged;
        if (!IsLoaded) ClearElements(); // hidden tabs hold no bitmaps outside the cache
    }

    private void OnDisplayChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (sender.RasterizationScale != _scaleSeen) Update(settled: true); // moved to another monitor
    }

    private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!IsLoaded || !_placed) return;
        _place = (Scroller.HorizontalOffset, Scroller.VerticalOffset, Scroller.ZoomFactor);
        if (Math.Abs(Scroller.ZoomFactor - _fitZoom) > 0.001) _fit = Fit.None; // zoomed by hand
        ZoomButton.Content = $"{Scroller.ZoomFactor * 100:F0}%";
        Update(settled: !e.IsIntermediate);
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
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Update(settled: true));
    }

    /// <summary>Changes the zoom around the middle of the window.</summary>
    private void SetZoom(double zoom)
    {
        double old = Scroller.ZoomFactor, halfWidth = Scroller.ViewportWidth / 2, halfHeight = Scroller.ViewportHeight / 2;
        Scroller.ChangeView((Scroller.HorizontalOffset + halfWidth) / old * zoom - halfWidth,
            (Scroller.VerticalOffset + halfHeight) / old * zoom - halfHeight, (float)zoom, true);
        ZoomButton.Content = $"{zoom * 100:F0}%";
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
        if (fit == Fit.Page && !Single) GoTo(_current);
    }

    private void OnZoomIn(object sender, RoutedEventArgs e) => ZoomByHand(Zoom.In(Scroller.ZoomFactor));

    private void OnZoomOut(object sender, RoutedEventArgs e) => ZoomByHand(Zoom.Out(Scroller.ZoomFactor));

    private void OnFitWidth(object sender, RoutedEventArgs e) => UseFit(Fit.Width);

    private void OnFitPage(object sender, RoutedEventArgs e) => UseFit(Fit.Page);

    private void OnActualSize(object sender, RoutedEventArgs e) => ZoomByHand(1);

    private void OnSingleClick(object sender, RoutedEventArgs e)
    {
        if (_layout is null) return;
        Arrange();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Place);
    }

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
        if (!Single || _layout is null) return;
        bool atTop = Scroller.VerticalOffset <= 1, atEnd = Scroller.VerticalOffset >= Scroller.ScrollableHeight - 1;
        bool fitsAcross = Scroller.ScrollableWidth <= 1;
        int step = e.Key switch
        {
            VirtualKey.PageDown or VirtualKey.Down when atEnd => 1,
            VirtualKey.PageUp or VirtualKey.Up when atTop => -1,
            VirtualKey.Right when fitsAcross => 1,
            VirtualKey.Left when fitsAcross => -1,
            _ => 0,
        };
        if (step == 0) return;
        e.Handled = true;
        GoTo(_current + step, atEnd: step < 0 && e.Key is VirtualKey.PageUp or VirtualKey.Up);
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (!Single || _layout is null || Scroller.ScrollableHeight > 1) return;
        if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
        var delta = e.GetCurrentPoint(Scroller).Properties.MouseWheelDelta;
        if (delta != 0) GoTo(_current - Math.Sign(delta));
    }

    private void OnThumbnailsKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        ThumbnailsButton.IsChecked = ThumbnailsButton.IsChecked != true;
        ShowThumbnails();
    }

    private void OnGoToKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        PageBox.Focus(FocusState.Keyboard);
        PageBox.SelectAll();
    }

    private void OnFitPageKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { args.Handled = true; UseFit(Fit.Page); }

    private void OnActualSizeKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { args.Handled = true; ZoomByHand(1); }

    private void OnFitWidthKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { args.Handled = true; UseFit(Fit.Width); }

    private void OnZoomInKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { args.Handled = true; ZoomByHand(Zoom.In(Scroller.ZoomFactor)); }

    private void OnZoomOutKey(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { args.Handled = true; ZoomByHand(Zoom.Out(Scroller.ZoomFactor)); }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopWatching();
        ClearElements();
        foreach (var request in _thumbnailRequests.Values) request.Cancel();
        Forget(_document);
    }

    private static void Forget(DocumentRef document)
    {
        Program.Renderer.Close(document);
        Bitmaps.Forget(document);
    }
}
