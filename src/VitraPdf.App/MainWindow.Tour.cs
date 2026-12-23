using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VitraPdf.App.Reader;

namespace VitraPdf.App;

// The tour: coach-marks on the real controls, over a practice document.
public sealed partial class MainWindow
{
    private const int TourSteps = 8;

    private TeachingTip? _tip;
    private int _tourStep;

    private void StartTour()
    {
        _palette.Close(restoreFocus: false);
        EndTour();
        OpenSample();
        _tourStep = 0;
        WhenReady(_ => ShowTourStep(1));
    }

    private void EndTour()
    {
        if (_tip is null) return;
        _tip.IsOpen = false;
        _tourStep = 0;
    }

    private FrameworkElement? TourTargetOf(int step)
    {
        FrameworkElement? Rail(string tag) => this.Rail.MenuItems.Concat(this.Rail.FooterMenuItems)
            .OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
        var reader = Page.Content as ReaderView;
        return step switch
        {
            1 => reader?.TourTarget("page"),
            2 => reader?.TourTarget("panel"),
            3 => reader?.TourTarget("annotate"),
            4 => reader?.TourTarget("tools"),
            5 => reader?.TourTarget("info"),
            6 => reader?.TourTarget("sign"),
            7 => Rail("desk"),
            _ => Rail("guide"),
        };
    }

    private void ShowTourStep(int step)
    {
        if (Page.Content is not ReaderView && step < 7)
        {
            EndTour(); // the reader went away: stop rather than point at nothing
            return;
        }
        if (_tip is null)
        {
            _tip = new TeachingTip { IsLightDismissEnabled = false, PreferredPlacement = TeachingTipPlacementMode.Auto };
            _tip.ActionButtonClick += (_, _) => AdvanceTour();
            _tip.CloseButtonClick += (_, _) => EndTour();
            Root.Children.Add(_tip);
        }
        _tourStep = step;
        _tip.IsOpen = false;
        _tip.Target = TourTargetOf(step);
        _tip.Title = Strings.Get($"TourStep{step}Title");
        _tip.Subtitle = $"{Strings.Get($"TourStep{step}Body")}\n\n{string.Format(Strings.Get("TourStepOf"), step, TourSteps)}";
        _tip.ActionButtonContent = Strings.Get(step == TourSteps ? "TourFinish" : "TourNext");
        _tip.CloseButtonContent = Strings.Get("TourSkip");
        _tip.IsOpen = true;
    }

    private void AdvanceTour()
    {
        int next = _tourStep + 1;
        if (next > TourSteps)
        {
            EndTour();
            Visit("guide");
        }
        else ShowTourStep(next);
    }
}
