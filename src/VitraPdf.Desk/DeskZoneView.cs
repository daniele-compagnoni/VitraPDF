using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VitraPdf.Core;
using Windows.Foundation;

namespace VitraPdf.Desk;

/// <summary>A zone on the canvas: a titled area that lies under the cards.</summary>
public sealed partial class DeskZoneView : ContentControl
{
    private readonly Border _body = new() { CornerRadius = new CornerRadius(8) };
    private readonly Grid _header = new() { Height = DeskZone.Header, VerticalAlignment = VerticalAlignment.Top };
    private readonly Grid _grip = new()
    {
        Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
    };
    private string _count = "";
    private bool _lit;

    public DeskZoneView(ZoneKind kind)
    {
        Kind = kind;
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        _header.ColumnSpacing = 4;
        _header.Padding = new Thickness(12, 0, 4, 0);
        _header.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); // or presses pass through it
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            _header.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        Title.VerticalAlignment = Count.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(Count, 1);
        Grid.SetColumn(Buttons, 2);
        _header.Children.Add(Title);
        _header.Children.Add(Count);
        _header.Children.Add(Buttons);

        _grip.Children.Add(new FontIcon { Glyph = "", FontSize = 12, Opacity = 0.6 });

        var content = new Grid();
        content.Children.Add(_body);
        content.Children.Add(_header);
        content.Children.Add(_grip);
        Content = content;
    }

    public ZoneKind Kind { get; }

    public TextBlock Title { get; } = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };

    public TextBlock Count { get; } = new() { Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };

    /// <summary>For the owner to put the zone's buttons in.</summary>
    public StackPanel Buttons { get; } = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

    public Style? PlainStyle { get; set; }

    public Style? LitStyle { get; set; }

    /// <summary>What the header says while cards are dragged over the zone.</summary>
    public string DropText { get; set; } = "";

    public double X { get; private set; }

    public double Y { get; private set; }

    public Rect Bounds => new(X, Y, Width, Height);

    public bool Collapsed { get; private set; }

    /// <summary>The cards that move with the zone.</summary>
    public IReadOnlyList<int> Members { get; set; } = [];

    /// <summary>The line under the title, such as how many documents are in it.</summary>
    public string Summary
    {
        set
        {
            _count = value;
            if (!_lit) Count.Text = value;
        }
    }

    public void Highlight(bool lit)
    {
        _lit = lit;
        Count.Text = lit ? DropText : _count;
        _body.Style = lit ? LitStyle : PlainStyle;
    }

    internal void Place(DeskZone zone)
    {
        (X, Y, Collapsed) = (zone.X, zone.Y, zone.Collapsed);
        Width = zone.Width;
        Height = zone.Collapsed ? DeskZone.Header : zone.Height;
        _grip.Visibility = zone.Collapsed ? Visibility.Collapsed : Visibility.Visible;
        Translation = new Vector3((float)X, (float)Y, 0);
        Highlight(false);
    }

    internal bool Contains(double x, double y) => x >= X && x < X + Width && y >= Y && y < Y + Height;

    internal bool OnHeader(DependencyObject? source) => Within(source, _header);

    internal bool OnGrip(DependencyObject? source) => Within(source, _grip);

    private static bool Within(DependencyObject? source, DependencyObject part)
    {
        for (; source is not null; source = VisualTreeHelper.GetParent(source))
            if (ReferenceEquals(source, part)) return true;
        return false;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new DeskZonePeer(this);
}

internal sealed partial class DeskZonePeer(DeskZoneView zone) : FrameworkElementAutomationPeer(zone)
{
    protected override string GetClassNameCore() => "DeskZone";

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;

    protected override bool IsKeyboardFocusableCore() => true;
}
