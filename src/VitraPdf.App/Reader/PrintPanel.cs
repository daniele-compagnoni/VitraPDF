using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Serilog;
using VitraPdf.Core;
using VitraPdf.RenderHost;

namespace VitraPdf.App.Reader;

/// <summary>What to print and how.</summary>
internal sealed record PrintChoice(string Printer, byte[]? Settings, IReadOnlyList<int> Pages, int Copies, PrintScale Scale);

/// <summary>The contents of the print dialog: the choices on the left, the sheet as it will come out on the right.</summary>
internal sealed partial class PrintPanel : Grid
{
    private const double PreviewSize = 260; // the longer side of the sheet on screen

    // Kept while the program runs, so the next print starts from the same choices.
    private static string? _lastPrinter;
    private static byte[]? _lastSettings;

    private readonly DocumentRef _document;
    private readonly IReadOnlyList<PageSize> _pages;
    private readonly int _current;
    private readonly nint _window;

    private readonly ComboBox _printer = new() { Header = Strings.Get("Printer"), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _properties = new() { Content = Strings.Get("PrinterSettings") };
    private readonly RadioButton _all = new() { Content = Strings.Get("PrintAll"), GroupName = "pages", IsChecked = true };
    private readonly RadioButton _this = new() { GroupName = "pages" };
    private readonly RadioButton _some = new() { Content = Strings.Get("PrintSome"), GroupName = "pages" };
    private readonly TextBox _range = new() { PlaceholderText = Strings.Get("PrintRangeHint") };
    private readonly NumberBox _copies = new()
    {
        Header = Strings.Get("PrintCopies"),
        Minimum = 1,
        Maximum = 999,
        Value = 1,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
    };
    private readonly ComboBox _scale = new() { Header = Strings.Get("PrintSize"), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Canvas _sheet = new() { Background = new SolidColorBrush(Colors.White) };
    private readonly Image _picture = new() { Stretch = Stretch.Fill };
    private readonly TextBlock _which = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 80, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _previous = new() { Content = new FontIcon { Glyph = "\uE76B", FontSize = 12 } };
    private readonly Button _next = new() { Content = new FontIcon { Glyph = "\uE76C", FontSize = 12 } };

    private byte[]? _settings;
    private int _shown; // position in the chosen pages
    private CancellationTokenSource? _drawing;

    public PrintPanel(DocumentRef document, IReadOnlyList<PageSize> pages, int current, nint window)
    {
        (_document, _pages, _current, _window) = (document, pages, current, window);
        ColumnSpacing = 24;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(PreviewSize) });

        _this.Content = string.Format(Strings.Get("PrintThis"), current + 1);
        foreach (var name in Printers.All()) _printer.Items.Add(name);
        var preferred = _lastPrinter ?? Printers.Default();
        _printer.SelectedItem = _printer.Items.Contains(preferred) ? preferred : _printer.Items.FirstOrDefault();
        _settings = (string?)_printer.SelectedItem == _lastPrinter ? _lastSettings : null;
        _scale.Items.Add(Strings.Get("PrintFit"));
        _scale.Items.Add(Strings.Get("PrintActual"));
        _scale.SelectedIndex = 0;

        var choices = new StackPanel { Spacing = 8 };
        foreach (var element in new FrameworkElement[] { _printer, _properties, _all, _this, _some, _range, _copies, _scale, _problem })
            choices.Children.Add(element);
        Children.Add(choices);

        AutomationProperties.SetName(_range, Strings.Get("PrintSome"));
        AutomationProperties.SetName(_previous, Strings.Get("PreviewPrevious"));
        AutomationProperties.SetName(_next, Strings.Get("PreviewNext"));
        AutomationProperties.SetName(_sheet, Strings.Get("PrintPreview"));
        var turner = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 4 };
        turner.Children.Add(_previous);
        turner.Children.Add(_which);
        turner.Children.Add(_next);

        _sheet.Children.Add(_picture);
        var preview = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Top };
        preview.Children.Add(new Border { Height = PreviewSize, Child = _sheet });
        preview.Children.Add(turner);
        SetColumn(preview, 1);
        Children.Add(preview);

        _printer.SelectionChanged += (_, _) =>
        {
            _settings = null;
            Changed();
        };
        _properties.Click += (_, _) => EditSettings();
        _all.Checked += (_, _) => Changed();
        _this.Checked += (_, _) => Changed();
        _some.Checked += (_, _) => Changed();
        _range.TextChanged += (_, _) =>
        {
            _some.IsChecked = true;
            Changed();
        };
        _scale.SelectionChanged += (_, _) => Changed();
        _previous.Click += (_, _) => Turn(-1);
        _next.Click += (_, _) => Turn(1);
        Unloaded += (_, _) => _drawing?.Cancel();
        Changed();
    }

    /// <summary>Raised when the choices start or stop making sense.</summary>
    public event Action<bool>? ReadyChanged;

    public bool Ready { get; private set; }

    /// <summary>The choices, once they make sense.</summary>
    public PrintChoice Choice()
    {
        _lastPrinter = (string)_printer.SelectedItem;
        _lastSettings = _settings;
        int copies = double.IsNaN(_copies.Value) ? 1 : (int)Math.Clamp(_copies.Value, 1, 999);
        return new PrintChoice(_lastPrinter, _settings, Selected()!, copies, Sizing);
    }

    private PrintScale Sizing => _scale.SelectedIndex == 1 ? PrintScale.ActualSize : PrintScale.Fit;

    private IReadOnlyList<int>? Selected() =>
        _this.IsChecked == true ? [_current]
        : _some.IsChecked == true ? Printing.Pages(_range.Text, _pages.Count)
        : Enumerable.Range(0, _pages.Count).ToList();

    private void EditSettings()
    {
        if (_printer.SelectedItem is not string printer) return;
        // The driver's window runs its own message loop; start it outside this input event.
        ((App)Application.Current).Post(DispatcherQueue, () =>
        {
            if (Printers.EditSettings(_window, printer, _settings) is { } changed) _settings = changed;
            Changed();
        });
    }

    private void Changed()
    {
        var pages = Selected();
        Ready = pages is not null && _printer.SelectedItem is not null;
        _problem.Text = _printer.SelectedItem is null ? Strings.Get("NoPrinters")
            : pages is null && _range.Text.Length > 0 ? string.Format(Strings.Get("PrintBadRange"), _pages.Count)
            : "";
        _shown = Math.Clamp(_shown, 0, Math.Max((pages?.Count ?? 1) - 1, 0));
        ReadyChanged?.Invoke(Ready);
        Preview();
    }

    private void Turn(int step)
    {
        int count = Selected()?.Count ?? 0;
        if (count == 0) return;
        _shown = Math.Clamp(_shown + step, 0, count - 1);
        Preview();
    }

    private async void Preview()
    {
        _drawing?.Cancel();
        var drawing = _drawing = new CancellationTokenSource();
        var pages = Selected();
        bool any = pages is not null && _printer.SelectedItem is not null;
        _previous.IsEnabled = any && _shown > 0;
        _next.IsEnabled = any && _shown < pages!.Count - 1;
        _picture.Source = null;
        _which.Text = any ? string.Format(Strings.Get("HitCount"), _shown + 1, pages!.Count) : "";
        _sheet.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (!any || Printers.Paper((string)_printer.SelectedItem!, _settings) is not { } paper) return;

        int page = pages![_shown];
        var placed = Printing.Place(_pages[page], paper, Sizing);
        // Dots to screen units. Printers can have different resolutions across and down.
        double inchesWide = (double)paper.Width / paper.DpiX, inchesHigh = (double)paper.Height / paper.DpiY;
        double perInch = PreviewSize / Math.Max(inchesWide, inchesHigh);
        double across = perInch / paper.DpiX, down = perInch / paper.DpiY;

        _sheet.Width = inchesWide * perInch;
        _sheet.Height = inchesHigh * perInch;
        _sheet.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, _sheet.Width, _sheet.Height) };
        _picture.Width = placed.Width * across;
        _picture.Height = placed.Height * down;
        Canvas.SetLeft(_picture, (paper.Left + placed.X) * across);
        Canvas.SetTop(_picture, (paper.Top + placed.Y) * down);

        double sharp = XamlRoot?.RasterizationScale ?? 1.5;
        double shrink = Math.Min(1, 1600 / (Math.Max(_picture.Width, _picture.Height) * sharp));
        int width = Math.Max((int)(_picture.Width * sharp * shrink), 1), height = Math.Max((int)(_picture.Height * sharp * shrink), 1);
        try
        {
            using var rendered = await Program.Renderer.RenderAsync(_document, page, width, height,
                new TileRect(0, 0, width, height), RenderPriority.Visible, drawing.Token, placed.Turn);
            if (rendered is not null && !drawing.IsCancellationRequested) _picture.Source = Bitmaps.From(rendered);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Log.Warning("The print preview could not be drawn: {Error}", error.GetType().Name);
        }
    }
}
