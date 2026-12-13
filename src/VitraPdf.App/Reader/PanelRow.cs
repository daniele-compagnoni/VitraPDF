using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace VitraPdf.App.Reader;

/// <summary>A row of the outline, bookmark or result lists. A class of its own, so clicks can be matched to it natively too.</summary>
public sealed partial class PanelRow : Grid
{
    public PanelRow(string title, string? detail = null, int indent = 0)
    {
        Padding = new Thickness(indent * 14, 6, 0, 6);
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        if (detail is not null)
            text.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 12,
                Opacity = 0.75,
                TextWrapping = TextWrapping.WrapWholeWords,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        SetColumn(text, 1);
        Children.Add(text);
        AutomationProperties.SetName(this, detail is null ? title : $"{title}, {detail}");
    }

    /// <summary>Puts a control, such as an expander or a colour dot, before the text.</summary>
    public void Lead(FrameworkElement element)
    {
        SetColumn(element, 0);
        Children.Add(element);
    }

    public object? Item { get; init; }

    /// <summary>
    /// Lets a list's item menus be opened from the keyboard: focus is on the container around
    /// an item, so it needs the item's menu too.
    /// </summary>
    public static void OfferMenus(ListViewBase list) => list.ContainerContentChanging +=
        (_, args) => args.ItemContainer.ContextFlyout = (args.Item as FrameworkElement)?.ContextFlyout;
}
