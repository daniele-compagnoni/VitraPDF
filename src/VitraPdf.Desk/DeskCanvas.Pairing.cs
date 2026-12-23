using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using VitraPdf.Core;
using Windows.Foundation;

namespace VitraPdf.Desk;

// Dragging cards over another card offers something to do with the two.
public sealed partial class DeskCanvas
{
    private const double Halo = 8; // how far the ring stands off the card, in desk units

    private readonly Rectangle _ring = new() { Visibility = Visibility.Collapsed, RadiusX = 12, RadiusY = 12, StrokeThickness = 3 };
    private readonly Border _chip = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 4, 10, 4) };
    private readonly TextBlock _chipText = new() { FontSize = 12 };
    private DeskCardView? _offered;

    /// <summary>
    /// Asked while cards are dragged, with the cards and how far they have moved: the card they
    /// are over that would take them, if any. A card over a zone is for the zone, so is not asked about.
    /// </summary>
    public Func<IReadOnlyCollection<int>, double, double, int?>? TargetFor { get; set; }

    /// <summary>What the chip over the card that would take the dragged cards says.</summary>
    public string PairHint { get; set; } = "";

    /// <summary>Cards were let go over another: the card, the cards let go, and a point just under it.</summary>
    public event Action<int, IReadOnlyList<int>, Point>? PairDropped;

    /// <summary>The ring, chip and chip text take their colours from styles, so that they follow the theme chosen in the app, which is not always the one Windows has.</summary>
    public (Style Ring, Style Chip, Style Text) PairStyles
    {
        set => (_ring.Style, _chip.Style, _chipText.Style) = value;
    }

    private void SetUpPairing()
    {
        _ring.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(34, 0, 120, 212));
        _chip.Child = _chipText;
        _overlay.Children.Add(_ring);
        _overlay.Children.Add(_chip);
    }

    /// <summary>Lights the card the dragged ones are over, or none.</summary>
    private void OfferTo(double dx, double dy, Point centre)
    {
        DeskCardView? target = null;
        if (ZoneAt(centre) is null && TargetFor?.Invoke([.. _selected], dx, dy) is { } id && _cards.TryGetValue(id, out var card)) target = card;
        if (ReferenceEquals(target, _offered)) return;
        _offered?.Offer(false);
        _offered = target;
        if (target is null)
        {
            _ring.Visibility = _chip.Visibility = Visibility.Collapsed;
            return;
        }
        target.Offer(true);
        double halo = Halo * _zoom;
        Canvas.SetLeft(_ring, target.X * _zoom + _panX - halo);
        Canvas.SetTop(_ring, target.Y * _zoom + _panY - halo);
        _ring.Width = DeskState.CardWidth * _zoom + 2 * halo;
        _ring.Height = DeskState.CardHeight * _zoom + 2 * halo;
        _chipText.Text = PairHint;
        _chip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(_chip, target.X * _zoom + _panX + (DeskState.CardWidth * _zoom - _chip.DesiredSize.Width) / 2);
        Canvas.SetTop(_chip, target.Y * _zoom + _panY + DeskState.CardHeight * _zoom + halo + 4);
        _ring.Visibility = _chip.Visibility = Visibility.Visible;
    }

    /// <summary>Takes the offer away, and says which card it was on.</summary>
    private DeskCardView? Withdraw()
    {
        var offered = _offered;
        _offered = null;
        offered?.Offer(false);
        _ring.Visibility = _chip.Visibility = Visibility.Collapsed;
        return offered;
    }
}
