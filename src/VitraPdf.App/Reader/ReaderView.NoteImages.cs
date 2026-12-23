using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Serilog;
using VitraPdf.Core;
using Windows.ApplicationModel.DataTransfer;

namespace VitraPdf.App.Reader;

/// <summary>Sticky notes that carry a picture along with their words.</summary>
public sealed partial class ReaderView
{
    /// <summary>The longest side of a picture kept in a note, in pixels. Notes are for showing, not for storing photographs.</summary>
    private const int NoteImageSide = 900;

    private sealed record NoteContent(string Text, SignaturePicture? Picture);

    private static Image ImageOf(SignaturePicture picture, double most)
    {
        var bitmap = new WriteableBitmap(picture.Width, picture.Height);
        picture.ToBgra().AsBuffer().CopyTo(bitmap.PixelBuffer);
        var image = new Image { Source = bitmap, MaxHeight = most, MaxWidth = 320, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(image, Strings.Get("NoteImage"));
        return image;
    }

    /// <returns>Null when cancelled. A note needs words or a picture, not necessarily both.</returns>
    private async Task<NoteContent?> AskNoteAsync(string title, string text, SignaturePicture? picture)
    {
        var box = new TextBox { Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 120, Width = 360 };
        AutomationProperties.SetName(box, Strings.Get(title));
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);

        var shown = new Border { HorizontalAlignment = HorizontalAlignment.Left };
        var add = new Button { Content = Strings.Get("NoteAddImage") };
        var paste = new Button { Content = Strings.Get("NotePasteImage") };
        var remove = new Button { Content = Strings.Get("NoteRemoveImage") };
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Foreground = BrushOf(0xC42B1C) };

        void Show()
        {
            shown.Child = picture is null ? null : ImageOf(picture, 160);
            shown.Visibility = remove.Visibility = picture is null ? Visibility.Collapsed : Visibility.Visible;
            add.Content = Strings.Get(picture is null ? "NoteAddImage" : "NoteChangeImage");
        }
        async Task Take(Func<Task<SignaturePicture?>> read)
        {
            problem.Visibility = Visibility.Collapsed;
            SignaturePicture? taken = null;
            try
            {
                taken = await read();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException)
            {
                Log.Warning("A picture for a note could not be read: {Error}", error.GetType().Name);
            }
            if (taken is null)
            {
                problem.Text = Strings.Get("NoteImageFailed");
                problem.Visibility = Visibility.Visible;
                return;
            }
            picture = taken;
            Show();
        }

        add.Click += async (_, _) =>
        {
            var path = await PickAsync(async window =>
            {
                var picker = new FileOpenPicker(window);
                foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp" }) picker.FileTypeFilter.Add(extension);
                return (await picker.PickSingleFileAsync())?.Path;
            });
            if (path is not null) await Take(() => SignatureMaker.FromFileAsync(path, clearWhite: false, NoteImageSide));
        };
        paste.IsEnabled = Clipboard.GetContent().Contains(StandardDataFormats.Bitmap);
        paste.Click += async (_, _) => await Take(async () =>
        {
            var data = Clipboard.GetContent();
            if (!data.Contains(StandardDataFormats.Bitmap)) return null;
            using var stream = await (await data.GetBitmapAsync()).OpenReadAsync();
            return await SignatureMaker.FromStreamAsync(stream, clearWhite: false, NoteImageSide);
        });
        remove.Click += (_, _) =>
        {
            picture = null;
            Show();
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, paste, remove } };
        var panel = new StackPanel { Spacing = 10, Children = { box, shown, buttons, problem } };
        Show();
        if (!await AskAsync(title, panel, "Apply")) return null;

        var words = box.Text.Trim().ReplaceLineEndings("\n");
        return words.Length == 0 && picture is null ? null : new NoteContent(words, picture);
    }
}
