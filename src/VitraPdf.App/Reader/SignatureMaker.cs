using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Windows.Storage.Pickers;
using Serilog;
using VitraPdf.Core;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace VitraPdf.App.Reader;

/// <summary>The dialog that makes a visual signature: drawn, typed, or taken from a picture.</summary>
internal sealed class SignatureMaker(XamlRoot root, ElementTheme theme, Func<Func<WindowId, Task<string?>>, Task<string?>> pick)
{
    private const double Width = 420, Height = 160;
    private const int MostAcross = 1000;

    // Always dark ink on white, whatever the theme: that is how it will look on the page.
    private static readonly SolidColorBrush Ink = new(Windows.UI.Color.FromArgb(255, 0x1C, 0x2F, 0x5C));
    private static readonly SolidColorBrush Paper = new(Colors.White);

    private readonly Canvas _strokes = new() { Width = Width, Height = Height };
    private readonly TextBlock _typed = new()
    {
        FontFamily = new FontFamily("Segoe Script"),
        FontSize = 64,
        Foreground = Ink,
        // Script letters reach outside their line, and what reaches out is not rendered.
        Padding = new Thickness(24, 12, 24, 12),
    };
    private string? _file;
    private bool _clearWhite = true;

    public async Task<SignaturePicture?> ShowAsync()
    {
        var name = new TextBox { Header = Strings.Get("SignatureTypeName"), Text = Program.Settings.AuthorName ?? "", MaxLength = 80 };
        _typed.Text = name.Text;
        name.TextChanged += (_, _) => _typed.Text = name.Text;

        var clear = new Button { Content = Strings.Get("SignatureClear") };
        clear.Click += (_, _) => _strokes.Children.Clear();
        var draw = new StackPanel { Spacing = 8, Children = { Framed(DrawingPad()), clear } };
        var type = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed, Children = { name, Framed(new Viewbox { Child = _typed, Width = Width, Height = Height }) } };

        var preview = new Image { Width = Width, Height = Height, Stretch = Stretch.Uniform };
        AutomationProperties.SetName(preview, Strings.Get("SignatureImage"));
        var choose = new Button { Content = Strings.Get("SignatureChooseImage") };
        choose.Click += async (_, _) =>
        {
            var path = await pick(async window =>
            {
                var picker = new FileOpenPicker(window);
                foreach (var kind in (string[])[".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff"]) picker.FileTypeFilter.Add(kind);
                return (await picker.PickSingleFileAsync())?.Path;
            });
            if (path is null) return;
            _file = path;
            try
            {
                preview.Source = new BitmapImage(new Uri(path));
            }
            catch (UriFormatException)
            {
                preview.Source = null; // no preview; it may still decode
            }
        };
        var white = new CheckBox { Content = Strings.Get("SignatureClearWhite"), IsChecked = true };
        white.Click += (_, _) => _clearWhite = white.IsChecked == true;
        var image = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed, Children = { Framed(preview), choose, white } };

        var ways = new StackPanel[] { draw, type, image };
        var tabs = new SelectorBar();
        foreach (var label in (string[])["SignatureDraw", "SignatureType", "SignatureImage"]) tabs.Items.Add(new SelectorBarItem { Text = Strings.Get(label) });
        tabs.SelectedItem = tabs.Items[0];
        int way = 0;
        tabs.SelectionChanged += (bar, _) =>
        {
            way = Math.Max(bar.Items.IndexOf(bar.SelectedItem), 0);
            for (int i = 0; i < ways.Length; i++) ways[i].Visibility = i == way ? Visibility.Visible : Visibility.Collapsed;
        };

        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(problem, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        SignaturePicture? made = null;
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = theme,
            Title = Strings.Get("SignatureNewTitle"),
            Content = new StackPanel { Spacing = 8, Width = Width + 4, Children = { tabs, draw, type, image, problem } },
            PrimaryButtonText = Strings.Get("SignatureKeep"),
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        // The drawing is read off the screen, so this has to happen before the dialog goes.
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                made = way switch
                {
                    0 => _strokes.Children.Count > 0 ? await RenderAsync(_strokes) : null,
                    1 => string.IsNullOrWhiteSpace(_typed.Text) ? null : await RenderAsync(_typed),
                    _ => _file is null ? null : await FromFileAsync(_file, _clearWhite),
                };
            }
            catch (Exception error)
            {
                Log.Warning("A signature could not be made: {Error}", error.GetType().Name);
            }
            if (made is null)
            {
                args.Cancel = true;
                problem.Text = Strings.Get("SignatureEmpty" + way);
                problem.Visibility = Visibility.Visible;
            }
            deferral.Complete();
        };

        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary ? made : null;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null; // another dialog is already open
        }
    }

    private static Border Framed(UIElement content) => new()
    {
        Background = Paper,
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
        HorizontalAlignment = HorizontalAlignment.Left,
        Child = content,
    };

    private Grid DrawingPad()
    {
        // The strokes have no background of their own, so that what is rendered is see-through around them.
        var input = new Border { Background = new SolidColorBrush(Colors.Transparent) };
        AutomationProperties.SetName(input, Strings.Get("SignatureDraw"));
        Polyline? stroke = null;
        Point Kept(Point point) => new(Math.Clamp(point.X, 2, Width - 2), Math.Clamp(point.Y, 2, Height - 2));
        input.PointerPressed += (_, e) =>
        {
            var at = Kept(e.GetCurrentPoint(input).Position);
            stroke = new Polyline
            {
                Stroke = Ink,
                StrokeThickness = 2.5,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            };
            stroke.Points.Add(at);
            stroke.Points.Add(new Point(at.X + 0.5, at.Y + 0.5)); // so that a tap leaves a dot
            _strokes.Children.Add(stroke);
            input.CapturePointer(e.Pointer);
            e.Handled = true;
        };
        input.PointerMoved += (_, e) =>
        {
            if (stroke is null) return;
            foreach (var point in e.GetIntermediatePoints(input).Reverse()) stroke.Points.Add(Kept(point.Position));
            e.Handled = true;
        };
        input.PointerReleased += (_, e) =>
        {
            stroke = null;
            input.ReleasePointerCapture(e.Pointer);
        };
        input.PointerCaptureLost += (_, _) => stroke = null;
        return new Grid { Width = Width, Height = Height, Children = { _strokes, input } };
    }

    private static async Task<SignaturePicture?> RenderAsync(UIElement element)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        if (bitmap.PixelWidth == 0 || bitmap.PixelHeight == 0) return null;
        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        return SignaturePicture.FromBgra(bitmap.PixelWidth, bitmap.PixelHeight, pixels);
    }

    internal static async Task<SignaturePicture?> FromFileAsync(string path, bool clearWhite, int mostAcross = MostAcross)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        return await FromStreamAsync(stream, clearWhite, mostAcross);
    }

    /// <summary>A picture of any kind Windows can read, no larger than asked across and with transparency kept.</summary>
    internal static async Task<SignaturePicture?> FromStreamAsync(Windows.Storage.Streams.IRandomAccessStream stream, bool clearWhite, int mostAcross = MostAcross)
    {
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if ((long)decoder.PixelWidth * decoder.PixelHeight > 100_000_000) return null;

        double scale = Math.Min(1, (double)mostAcross / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(decoder.PixelWidth * scale, 1),
            ScaledHeight = (uint)Math.Max(decoder.PixelHeight * scale, 1),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var pixels = data.DetachPixelData();
        // A quarter turn from the camera swaps the sides.
        bool swapped = decoder.OrientedPixelWidth != decoder.PixelWidth;
        int width = (int)(swapped ? transform.ScaledHeight : transform.ScaledWidth);
        int height = (int)(swapped ? transform.ScaledWidth : transform.ScaledHeight);

        if (clearWhite)
            for (int i = 0; i < pixels.Length; i += 4)
            {
                // Paper goes, ink stays, and the greys between fade.
                int light = (pixels[i] * 114 + pixels[i + 1] * 587 + pixels[i + 2] * 299) / 1000;
                int keep = Math.Clamp((235 - light) * 255 / 75, 0, 255);
                for (int c = 0; c < 4; c++) pixels[i + c] = (byte)(pixels[i + c] * keep / 255);
            }
        return SignaturePicture.FromBgra(width, height, pixels);
    }
}
