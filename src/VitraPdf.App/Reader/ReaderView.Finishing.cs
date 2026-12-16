using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Windows.Storage.Pickers;
using Serilog;
using VitraPdf.Core;
using VitraPdf.Qpdf;
using VitraPdf.RenderHost;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Path = System.IO.Path;

namespace VitraPdf.App.Reader;

/// <summary>Copies of the document with something done to them: cropped, numbered, smaller, or as pictures or text.</summary>
public sealed partial class ReaderView
{
    private bool _finishing;

    private void OnCropItem(object sender, RoutedEventArgs e) => CropPages();

    private void OnNumbersItem(object sender, RoutedEventArgs e) => AddNumbers();

    private void OnReduceItem(object sender, RoutedEventArgs e) => ReduceSize();

    private void OnImagesItem(object sender, RoutedEventArgs e) => ExportImages();

    private void OnTextItem(object sender, RoutedEventArgs e) => ExportText();

    /// <summary>One of these at a time, and only with a document that may be used this way.</summary>
    private async void Finishing(DocumentRights needed, Func<Task> work)
    {
        if (_finishing) return;
        _finishing = true;
        try
        {
            TakeTyping();
            if (!await MayEditAsync(needed) || _pages.Count == 0) return;
            await work();
        }
        catch (OperationCanceledException)
        {
            if (!_disposed) Notice.IsOpen = false;
        }
        catch (Exception error)
        {
            Log.Warning("A copy could not be made: {Error}", error.GetType().Name);
            if (!_disposed)
            {
                Notice.ActionButton = null;
                Tell(InfoBarSeverity.Warning, "FinishFailed");
            }
        }
        finally
        {
            _finishing = false;
        }
    }

    /// <summary>The document as it is now, unsaved changes and all, in a private file.</summary>
    private async Task<SourceFile> WorkCopyAsync(Finish? finish = null, CancellationToken cancel = default)
    {
        if (_session is not { } session) throw new OperationCanceledException();
        var made = session.NewWorkFile();
        var password = session.History.Current.Security switch
        {
            null => session.Original.Password,
            { Remove: true } => null,
            var changed => changed.OwnerPassword,
        };
        if (await session.ExportAsync(made, finish: finish, cancel: cancel) != EditStatus.Ok || _disposed)
            throw new IOException("The copy was not written.");
        return new SourceFile(made, password);
    }

    /// <summary>Asks where a finished copy goes, puts it there and opens it.</summary>
    private async Task KeepCopyAsync(string suffix, Func<Task<SourceFile>> make)
    {
        var target = await PickTargetAsync($"{Path.GetFileNameWithoutExtension(_path)} - {Strings.Get(suffix)}");
        if (target is null || _disposed) return;
        if (string.Equals(target, _path, StringComparison.OrdinalIgnoreCase) || IsOpenElsewhere(target))
        {
            Tell(InfoBarSeverity.Warning, "TargetInUse");
            return;
        }
        Tell(InfoBarSeverity.Informational, "FinishWorking");
        var started = DateTime.UtcNow;
        var made = await make();
        SafeFile.Copy(made.Path, target);
        if (_disposed) return;
        Notice.IsOpen = false;
        Notifications.Finished(started, "NotifyCopyReady");
        OpenRequested?.Invoke(target);
    }

    private static StackPanel Column(params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = 12, MinWidth = 320 };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private static TextBlock Words(string key) => new() { Text = Strings.Get(key), TextWrapping = TextWrapping.Wrap };

    // ---- sharing ----

    private void OnShareButton(object sender, RoutedEventArgs e) => Share();

    /// <summary>Offers the file to other apps. What is shared is what is on disk, so changes are saved first.</summary>
    internal async void Share()
    {
        TakeTyping();
        if (_session is null || _saving || XamlRoot is null) return;
        if (HasUnsavedChanges && (!await AskAsync("ShareSaveTitle", Words("ShareSaveText"), "ShareSaveContinue") || !await SaveAsync())) return;
        if (_disposed || XamlRoot is null) return;
        Sharing.Send(Microsoft.UI.Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId), _path);
    }

    // ---- page numbers and watermark ----

    internal void AddNumbers() => Finishing(DocumentRights.Modify, async () =>
    {
        var place = new ComboBox { Header = Strings.Get("NumbersPlace"), HorizontalAlignment = HorizontalAlignment.Stretch };
        place.Items.Add(Strings.Get("NumbersNone"));
        foreach (var corner in Enum.GetValues<Corner>()) place.Items.Add(Strings.Get("Corner" + corner));
        place.SelectedIndex = 1 + (int)Corner.BottomCentre;
        var style = new ComboBox { Header = Strings.Get("NumbersStyle"), HorizontalAlignment = HorizontalAlignment.Stretch };
        string[] styles = ["{page}", "{page} / {pages}", Strings.Get("NumbersLong")];
        foreach (var one in styles) style.Items.Add(Finish.Fill(one, 1, 12));
        style.SelectedIndex = 0;
        var first = new NumberBox { Header = Strings.Get("NumbersFirst"), Value = 1, Minimum = 0, Maximum = 999_999, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var skip = new CheckBox { Content = Strings.Get("NumbersSkip") };
        var header = new TextBox { Header = Strings.Get("NumbersHeader") };
        var footer = new TextBox { Header = Strings.Get("NumbersFooter") };
        var mark = new TextBox { Header = Strings.Get("WatermarkText"), PlaceholderText = Strings.Get("WatermarkExample") };
        var strength = new Slider { Header = Strings.Get("WatermarkStrength"), Minimum = 5, Maximum = 80, Value = 20 };
        var diagonal = new CheckBox { Content = Strings.Get("WatermarkDiagonal"), IsChecked = true };
        var trouble = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"] };

        var form = Column(place, style, first, skip, header, footer, mark, strength, diagonal, trouble);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = Strings.Get("NumbersTitle"),
            Content = new ScrollViewer { Content = form, Padding = new Thickness(0, 0, 16, 0) },
            PrimaryButtonText = Strings.Get("SaveCopy"),
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        void Check()
        {
            bool writable = WinAnsi.CanShow(header.Text + footer.Text + mark.Text);
            trouble.Text = writable ? "" : Strings.Get("NumbersLetters");
            trouble.Visibility = writable ? Visibility.Collapsed : Visibility.Visible;
            bool any = place.SelectedIndex > 0 || !string.IsNullOrWhiteSpace(header.Text + footer.Text + mark.Text);
            dialog.IsPrimaryButtonEnabled = writable && any;
            style.IsEnabled = first.IsEnabled = place.SelectedIndex > 0;
            strength.IsEnabled = diagonal.IsEnabled = !string.IsNullOrWhiteSpace(mark.Text);
        }
        place.SelectionChanged += (_, _) => Check();
        header.TextChanged += (_, _) => Check();
        footer.TextChanged += (_, _) => Check();
        mark.TextChanged += (_, _) => Check();
        Check();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || _disposed) return;

        var lines = new List<PageLine>();
        if (place.SelectedIndex > 0) lines.Add(new PageLine(styles[Math.Max(style.SelectedIndex, 0)], (Corner)(place.SelectedIndex - 1)));
        if (!string.IsNullOrWhiteSpace(header.Text)) lines.Add(new PageLine(header.Text.Trim(), Corner.TopCentre));
        if (!string.IsNullOrWhiteSpace(footer.Text)) lines.Add(new PageLine(footer.Text.Trim(), Corner.BottomCentre));
        var finish = new Finish(lines, double.IsNaN(first.Value) ? 1 : (int)first.Value, skip.IsChecked == true,
            string.IsNullOrWhiteSpace(mark.Text) ? null : new Watermark(mark.Text.Trim(), (float)strength.Value / 100, diagonal.IsChecked == true));
        await KeepCopyAsync(finish.Watermark is not null && lines.Count == 0 ? "WatermarkedName" : "NumberedName", () => WorkCopyAsync(finish));
    });

    // ---- cropping ----

    internal void CropPages() => Finishing(DocumentRights.Modify, async () =>
    {
        int page = Math.Clamp(_current, 0, _pages.Count - 1);
        var chosen = Chosen();
        var plain = await WorkCopyAsync();
        var picture = await PagePictureAsync(plain, page, 380);

        var image = new Image { Source = picture, Width = picture.PixelWidth, Height = picture.PixelHeight };
        var frame = new Rectangle { StrokeThickness = 1.5, Stroke = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] };
        var shade = new Microsoft.UI.Xaml.Shapes.Path { Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(110, 0, 0, 0)) };
        var stage = new Canvas { Width = image.Width, Height = image.Height, HorizontalAlignment = HorizontalAlignment.Center };
        stage.Children.Add(image);
        stage.Children.Add(shade);
        stage.Children.Add(frame);

        NumberBox Side(string key) => new() { Header = Strings.Get(key), Value = 0, Minimum = 0, Maximum = 45, SmallChange = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        NumberBox left = Side("CropLeft"), top = Side("CropTop"), right = Side("CropRight"), bottom = Side("CropBottom");
        var sides = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int i = 0; i < 2; i++)
        {
            sides.ColumnDefinitions.Add(new ColumnDefinition());
            sides.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        NumberBox[] boxes = [left, right, top, bottom];
        for (int i = 0; i < boxes.Length; i++)
        {
            Grid.SetColumn(boxes[i], i % 2);
            Grid.SetRow(boxes[i], i / 2);
            sides.Children.Add(boxes[i]);
        }

        var which = new ComboBox { Header = Strings.Get("CropWhich"), HorizontalAlignment = HorizontalAlignment.Stretch };
        which.Items.Add(Strings.Get("CropAll"));
        which.Items.Add(chosen.Length > 1 ? string.Format(Strings.Get("CropChosen"), chosen.Length) : string.Format(Strings.Get("CropThis"), (chosen.Length == 1 ? chosen[0] : page) + 1));
        which.SelectedIndex = 0;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = Strings.Get("CropTitle"),
            Content = new ScrollViewer { Content = Column(stage, sides, which, Words("CropNote")), Padding = new Thickness(0, 0, 16, 0) },
            PrimaryButtonText = Strings.Get("SaveCopy"),
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        static float Share(NumberBox box) => double.IsNaN(box.Value) ? 0 : (float)Math.Clamp(box.Value, 0, 45) / 100;
        void Show()
        {
            double w = stage.Width, h = stage.Height;
            var kept = new Windows.Foundation.Rect(w * Share(left), h * Share(top), w * (1 - Share(left) - Share(right)), h * (1 - Share(top) - Share(bottom)));
            Canvas.SetLeft(frame, kept.X);
            Canvas.SetTop(frame, kept.Y);
            (frame.Width, frame.Height) = (kept.Width, kept.Height);
            shade.Data = new GeometryGroup
            {
                FillRule = FillRule.EvenOdd,
                Children = { new RectangleGeometry { Rect = new(0, 0, w, h) }, new RectangleGeometry { Rect = kept } },
            };
            dialog.IsPrimaryButtonEnabled = boxes.Any(b => Share(b) > 0);
        }
        foreach (var box in boxes) box.ValueChanged += (_, _) => Show();
        Show();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || _disposed) return;

        var crop = new Crop(Share(left), Share(top), Share(right), Share(bottom),
            which.SelectedIndex == 0 ? null : chosen.Length > 0 ? chosen : [page]);
        await KeepCopyAsync("CroppedName", () => WorkCopyAsync(new Finish(Crop: crop)));
    });

    /// <summary>One page of a private copy, drawn to fit in a square.</summary>
    private static async Task<WriteableBitmap> PagePictureAsync(SourceFile file, int page, int side)
    {
        var document = DocumentRef.For(file.Path, file.Password);
        try
        {
            var info = await Program.Renderer.OpenAsync(document);
            if (info.Status != OpenStatus.Ok || page >= info.Pages.Count) throw new IOException("The copy could not be read.");
            var size = info.Pages[page];
            double scale = side / Math.Max(size.Width, size.Height);
            int width = Math.Max((int)(size.Width * scale), 1), height = Math.Max((int)(size.Height * scale), 1);
            using var rendered = await Program.Renderer.RenderAsync(document, page, width, height, new TileRect(0, 0, width, height), RenderPriority.Visible);
            return rendered is null ? throw new IOException("The page could not be drawn.") : Bitmaps.From(rendered);
        }
        finally
        {
            Program.Renderer.Close(document);
        }
    }

    // ---- reducing the size ----

    internal void ReduceSize() => Finishing(DocumentRights.Modify, async () =>
    {
        int page = Math.Clamp(_current, 0, _pages.Count - 1);
        var plain = await WorkCopyAsync();
        long before = new FileInfo(plain.Path).Length;
        var original = await PagePictureAsync(plain, page, 230);

        var how = new ComboBox { Header = Strings.Get("ReduceHow"), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var level in Enum.GetValues<Compression>()) how.Items.Add(Strings.Get("Reduce" + level));
        var sizes = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var ring = new ProgressRing { Width = 28, Height = 28 };
        var after = new Image { Width = original.PixelWidth, Height = original.PixelHeight };
        StackPanel Sheet(string key, UIElement content) => new()
        {
            Spacing = 4,
            Children = { new Border { Child = content, Background = new SolidColorBrush(Microsoft.UI.Colors.White), Width = original.PixelWidth, Height = original.PixelHeight },
                new TextBlock { Text = Strings.Get(key), HorizontalAlignment = HorizontalAlignment.Center } },
        };
        var pair = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { Sheet("ReduceBefore", new Image { Source = original }), Sheet("ReduceAfter", new Grid { Children = { after, ring } }) },
        };

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = Strings.Get("ReduceTitle"),
            Content = new ScrollViewer { Content = Column(how, pair, sizes), Padding = new Thickness(0, 0, 16, 0) },
            PrimaryButtonText = Strings.Get("SaveCopy"),
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        SourceFile? smaller = null;
        CancellationTokenSource? trying = null;
        async void Try()
        {
            trying?.Cancel();
            var mine = trying = new CancellationTokenSource();
            smaller = null;
            dialog.IsPrimaryButtonEnabled = false;
            after.Source = null;
            ring.IsActive = true;
            sizes.Text = Strings.Get("ReduceWorking");
            try
            {
                var made = await WorkCopyAsync(new Finish(Compress: (Compression)how.SelectedIndex), mine.Token);
                var picture = await PagePictureAsync(made, page, 230);
                if (mine.IsCancellationRequested) return;
                long now = new FileInfo(made.Path).Length;
                after.Source = picture;
                sizes.Text = now < before
                    ? string.Format(Strings.Get("ReduceResult"), Megabytes(before), Megabytes(now), (int)Math.Round(100 - 100.0 * now / before))
                    : Strings.Get("ReduceNoGain");
                if (now < before)
                {
                    smaller = made;
                    dialog.IsPrimaryButtonEnabled = true;
                }
            }
            catch (OperationCanceledException)
            {
                return; // another choice was made, or the dialog closed
            }
            catch (Exception error)
            {
                Log.Warning("A smaller copy could not be made: {Error}", error.GetType().Name);
                if (mine.IsCancellationRequested) return;
                sizes.Text = Strings.Get("FinishFailed");
            }
            ring.IsActive = false;
        }
        how.SelectionChanged += (_, _) => Try();
        how.SelectedIndex = (int)Compression.Balanced;

        ContentDialogResult answer;
        try
        {
            answer = await dialog.ShowAsync();
        }
        finally
        {
            trying?.Cancel();
        }
        if (answer != ContentDialogResult.Primary || smaller is not { } chosen || _disposed) return;
        await KeepCopyAsync("ReducedName", () => Task.FromResult(chosen));
    });

    private static string Megabytes(long bytes) =>
        bytes < 1024 * 1024 ? $"{Math.Max(bytes / 1024, 1):N0} KB" : $"{bytes / 1024.0 / 1024:N1} MB";

    // ---- as pictures ----

    internal void ExportImages() => Finishing(DocumentRights.Copy, async () =>
    {
        var chosen = Chosen();
        var which = new ComboBox { Header = Strings.Get("ImagesWhich"), HorizontalAlignment = HorizontalAlignment.Stretch };
        which.Items.Add(Strings.Get("CropAll"));
        which.Items.Add(chosen.Length > 1 ? string.Format(Strings.Get("CropChosen"), chosen.Length) : string.Format(Strings.Get("CropThis"), (chosen.Length == 1 ? chosen[0] : _current) + 1));
        which.SelectedIndex = 0;
        var kind = new ComboBox { Header = Strings.Get("ImagesKind"), HorizontalAlignment = HorizontalAlignment.Stretch, Items = { "PNG", "JPEG" }, SelectedIndex = 0 };
        int[] densities = [96, 150, 300];
        var sharp = new ComboBox { Header = Strings.Get("ImagesSharpness"), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var dpi in densities) sharp.Items.Add(Strings.Get($"Images{dpi}"));
        sharp.SelectedIndex = 1;
        if (!await AskAsync("ImagesTitle", Column(which, kind, sharp), "ImagesChoose")) return;

        var folder = await PickAsync(async window => (await new FolderPicker(window).PickSingleFolderAsync())?.Path);
        if (folder is null || _disposed) return;
        int[] pages = which.SelectedIndex == 0 ? Enumerable.Range(0, _pages.Count).ToArray() : chosen.Length > 0 ? chosen : [_current];
        bool jpeg = kind.SelectedIndex == 1;
        int density = densities[Math.Max(sharp.SelectedIndex, 0)];

        using var cancel = new CancellationTokenSource();
        var stop = new Button { Content = Strings.Get("Cancel") };
        stop.Click += (_, _) => cancel.Cancel();
        Notice.ActionButton = stop;
        Notice.Severity = InfoBarSeverity.Informational;
        Notice.IsOpen = true;
        var started = DateTime.UtcNow;

        var copy = await WorkCopyAsync(cancel: cancel.Token);
        var document = DocumentRef.For(copy.Path, copy.Password);
        int done = 0;
        try
        {
            var info = await Program.Renderer.OpenAsync(document, cancel.Token);
            if (info.Status != OpenStatus.Ok) throw new IOException("The copy could not be read.");
            var stem = Path.GetFileNameWithoutExtension(_path);
            string digits = new('0', info.Pages.Count.ToString().Length);
            foreach (int page in pages)
            {
                cancel.Token.ThrowIfCancellationRequested();
                Notice.Message = string.Format(Strings.Get("ImagesWorking"), done + 1, pages.Length);
                var size = info.Pages[page];
                double scale = density / 72.0;
                scale = Math.Min(scale, Math.Sqrt(15_000_000 / Math.Max(size.Width * size.Height, 1))); // what one picture from a worker can hold
                int width = Math.Max((int)(size.Width * scale), 1), height = Math.Max((int)(size.Height * scale), 1);
                using var rendered = await Program.Renderer.RenderAsync(document, page, width, height, new TileRect(0, 0, width, height), RenderPriority.Visible, cancel.Token)
                    ?? throw new IOException("A page could not be drawn.");
                var encoded = await EncodeAsync(rendered.Pixels.ToArray(), width, height, jpeg, density);
                await WriteNewAsync(folder, $"{stem} - {(page + 1).ToString(digits)}", jpeg ? ".jpg" : ".png", encoded);
                done++;
            }
        }
        catch (OperationCanceledException)
        {
            // What was already written stays; the message below says how much.
        }
        finally
        {
            Program.Renderer.Close(document);
            if (!_disposed) Notice.ActionButton = null;
        }
        if (_disposed) return;
        Notice.Severity = done == pages.Length ? InfoBarSeverity.Success : InfoBarSeverity.Informational;
        Notice.Message = string.Format(Strings.Get(done == 1 ? "ImagesDoneOne" : "ImagesDone"), done);
        var open = new Button { Content = Strings.Get("ImagesOpenFolder") };
        open.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        Notice.ActionButton = done > 0 ? open : null;
        Notifications.Finished(started, "NotifyImagesReady");
    });

    private static async Task<byte[]> EncodeAsync(byte[] bgra, int width, int height, bool jpeg, int dpi)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(jpeg ? BitmapEncoder.JpegEncoderId : BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, dpi, dpi, bgra);
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    /// <summary>Writes a file under the first name that is free: nothing in the folder is replaced.</summary>
    private static async Task WriteNewAsync(string folder, string name, string extension, byte[] data)
    {
        for (int n = 1; ; n++)
        {
            var path = Path.Combine(folder, n == 1 ? name + extension : $"{name} ({n}){extension}");
            if (File.Exists(path)) continue;
            await using var file = new FileStream(path, FileMode.CreateNew);
            await file.WriteAsync(data);
            return;
        }
    }

    // ---- as text ----

    internal void ExportText() => Finishing(DocumentRights.Copy, async () =>
    {
        var target = await PickAsync(async window =>
        {
            var picker = new FileSavePicker(window) { SuggestedFileName = Path.GetFileNameWithoutExtension(_path) };
            picker.FileTypeChoices.Add(Strings.Get("TextFileType"), new List<string> { ".txt" });
            return (await picker.PickSaveFileAsync())?.Path;
        });
        if (target is null || _disposed) return;

        Tell(InfoBarSeverity.Informational, "FinishWorking");
        var copy = await WorkCopyAsync();
        var document = DocumentRef.For(copy.Path, copy.Password);
        var text = new StringBuilder();
        try
        {
            var info = await Program.Renderer.OpenAsync(document);
            if (info.Status != OpenStatus.Ok) throw new IOException("The copy could not be read.");
            for (int page = 0; page < info.Pages.Count; page++)
            {
                if (_disposed) return;
                var words = await Program.Renderer.TextAsync(document, page);
                if (page > 0) text.Append("\r\n\r\n");
                text.Append(words.Substring(0, words.Count - 1).ReplaceLineEndings("\r\n"));
            }
        }
        finally
        {
            Program.Renderer.Close(document);
        }
        var bytes = Encoding.UTF8.GetBytes(text.ToString());
        await Task.Run(() => SafeFile.Write(target, bytes));
        if (_disposed) return;
        if (string.IsNullOrWhiteSpace(text.ToString())) Tell(InfoBarSeverity.Informational, "TextNone");
        else Tell(InfoBarSeverity.Success, "TextDone");
    });
}
