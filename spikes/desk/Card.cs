using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;

namespace DeskSpike;

internal sealed class Card
{
    public const double Width = 132, Height = 208;

    private static readonly SolidColorBrush Paper = new(Color.FromArgb(255, 0xFB, 0xF9, 0xF4));
    private static readonly SolidColorBrush Ink = new(Color.FromArgb(255, 0x2F, 0x4B, 0x8F));
    private static readonly SolidColorBrush Primary = new(Color.FromArgb(255, 0x1F, 0x1D, 0x1A));
    private static readonly SolidColorBrush Secondary = new(Color.FromArgb(255, 0x6B, 0x65, 0x5C));
    private static readonly SolidColorBrush Clear = new(Colors.Transparent);

    private bool _selected;

    public int Index { get; }
    public double X { get; private set; }
    public double Y { get; private set; }
    public Border View { get; }
    public Rect Bounds => new(X, Y, Width, Height);

    public Card(int index, WriteableBitmap? thumbnail, ThemeShadow? shadow)
    {
        Index = index;
        var content = new StackPanel { Spacing = 2 };
        content.Children.Add(new Border
        {
            Width = 120, Height = 160, Background = new SolidColorBrush(Colors.White),
            Child = thumbnail is null ? null : new Image { Source = thumbnail, Stretch = Stretch.Uniform },
        });
        content.Children.Add(new TextBlock { Text = $"Document {index + 1}.pdf", FontSize = 12, Foreground = Primary, TextTrimming = TextTrimming.CharacterEllipsis });
        content.Children.Add(new TextBlock { Text = $"{index % 40 + 1} pages", FontSize = 11, Foreground = Secondary });
        View = new Border
        {
            Width = Width, Height = Height, Padding = new Thickness(4), CornerRadius = new CornerRadius(8),
            Background = Paper, BorderThickness = new Thickness(2), BorderBrush = Clear,
            Child = content, Tag = this, Shadow = shadow,
            Translation = new Vector3(0, 0, shadow is null ? 0 : 8),
        };
    }

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            View.BorderBrush = value ? Ink : Clear;
        }
    }

    /// <param name="useLayout">Canvas.Left/Top instead of a composition offset; kept to compare the two.</param>
    public void MoveTo(double x, double y, bool useLayout = false)
    {
        X = x;
        Y = y;
        if (useLayout)
        {
            Canvas.SetLeft(View, x);
            Canvas.SetTop(View, y);
        }
        else
        {
            View.Translation = new Vector3((float)x, (float)y, View.Translation.Z);
        }
    }

    public void Lift(bool lifted)
    {
        if (View.Shadow is not null) View.Translation = new Vector3(View.Translation.X, View.Translation.Y, lifted ? 32 : 8);
    }
}
