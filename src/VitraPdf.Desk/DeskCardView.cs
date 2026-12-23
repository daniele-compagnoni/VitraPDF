using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VitraPdf.Core;
using Windows.Foundation;

namespace VitraPdf.Desk;

/// <summary>A card on the canvas. What it shows is its content; the canvas decides where it is.</summary>
public sealed partial class DeskCardView : ContentControl
{
    private const float Resting = 8, Lifted = 32; // height above the desk, for the shadow
    private static ThemeShadow? _shadow;

    private bool _selected;

    public DeskCardView(int id)
    {
        Id = id;
        Width = DeskState.CardWidth;
        Height = DeskState.CardHeight;
        IsTabStop = false; // one card at a time takes the Tab key; the arrows move between them
        UseSystemFocusVisuals = true;
        Shadow = _shadow ??= new ThemeShadow();
        Translation = new Vector3(0, 0, Resting);
        CenterPoint = new Vector3((float)DeskState.CardWidth / 2, (float)DeskState.CardHeight / 2, 0);
        ScaleTransition = new Vector3Transition();
    }

    public int Id { get; }

    public double X { get; private set; }

    public double Y { get; private set; }

    public Rect Bounds => new(X, Y, DeskState.CardWidth, DeskState.CardHeight);

    /// <summary>The look to take on when selected and when not.</summary>
    public Style? PlainStyle { get; set; }

    public Style? SelectedStyle { get; set; }

    public bool Selected
    {
        get => _selected;
        internal set
        {
            _selected = value;
            var style = value ? SelectedStyle : PlainStyle;
            if (style is not null && !ReferenceEquals(Style, style)) Style = style;
        }
    }

    internal event Action<DeskCardView, bool>? SelectionAsked; // by a screen reader: true to add to what is selected
    internal event Action<DeskCardView>? OpenAsked;

    internal void MoveTo(double x, double y)
    {
        (X, Y) = (x, y);
        Translation = new Vector3((float)x, (float)y, Translation.Z);
    }

    internal void Lift(bool lifted) => Translation = new Vector3((float)X, (float)Y, lifted ? Lifted : Resting);

    /// <summary>Swells a little when something being dragged would be dropped onto it.</summary>
    internal void Offer(bool offered) => Scale = offered ? new Vector3(1.06f, 1.06f, 1) : Vector3.One;

    internal void AskSelect(bool add) => SelectionAsked?.Invoke(this, add);

    internal void AskOpen() => OpenAsked?.Invoke(this);

    protected override AutomationPeer OnCreateAutomationPeer() => new DeskCardPeer(this);
}

/// <summary>A screen reader sees a card as an item that can be selected and opened.</summary>
internal sealed partial class DeskCardPeer(DeskCardView card) : FrameworkElementAutomationPeer(card), ISelectionItemProvider, IInvokeProvider
{
    protected override string GetClassNameCore() => "DeskCard";

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;

    protected override object GetPatternCore(PatternInterface patternInterface) =>
        patternInterface is PatternInterface.SelectionItem or PatternInterface.Invoke ? this : base.GetPatternCore(patternInterface);

    protected override bool IsKeyboardFocusableCore() => true;

    public bool IsSelected => card.Selected;

    public IRawElementProviderSimple? SelectionContainer => null;

    public void Select() => card.AskSelect(false);

    public void AddToSelection()
    {
        if (!card.Selected) card.AskSelect(true);
    }

    public void RemoveFromSelection()
    {
        if (card.Selected) card.AskSelect(true);
    }

    public void Invoke() => card.AskOpen();
}
