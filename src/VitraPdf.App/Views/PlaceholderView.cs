using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VitraPdf.App.Views;

/// <summary>A space that a later phase fills.</summary>
internal sealed partial class PlaceholderView : UserControl
{
    public PlaceholderView(string textName) => Content = new TextBlock
    {
        Text = Strings.Get(textName),
        Margin = new Thickness(32),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
    };
}
