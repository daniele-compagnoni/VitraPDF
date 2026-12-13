using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace VitraPdf.App.Reader;

/// <summary>
/// A row in the thumbnail panel. A class of its own rather than XAML in the item template:
/// the native build hands template elements back as their base types, so code cannot reach them.
/// </summary>
public sealed partial class PageThumbnail : StackPanel
{
    private const double PaperWidth = 128;

    private readonly Image _image = new() { Stretch = Stretch.Fill, Width = PaperWidth };
    private readonly TextBlock _label = new() { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 };
    private readonly Grid _paper = new() { Width = PaperWidth, Background = new SolidColorBrush(Colors.White) };

    public PageThumbnail()
    {
        Padding = new Thickness(0, 6, 0, 6);
        Spacing = 4;
        HorizontalAlignment = HorizontalAlignment.Center;
        _paper.Children.Add(_image);
        Children.Add(_paper);
        Children.Add(_label);
    }

    public Image Image => _image;

    /// <param name="ratio">Height over width of the page.</param>
    public void Show(int number, double ratio)
    {
        _paper.Height = _image.Height = Math.Min(PaperWidth * ratio, 400);
        _label.Text = $"{number}";
    }
}
