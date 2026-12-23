using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VitraPdf.App.Reader;

namespace VitraPdf.App;

// The tour: coach-marks on the real controls, over a practice document.
public sealed partial class MainWindow
{
    private const int TourSteps = 9;

    private TeachingTip? _tip;
    private DispatcherQueueTimer? _tourSettle;
    private int _tourStep;

    private void StartTour()
    {
        _palette.Close(restoreFocus: false);
        EndTour();
        OpenSample();
        WhenReady(_ => ShowTourStep(1));
    }

    private void EndTour()
    {
        _tourStep = 0;
        RemoveTip();
    }

    private void RemoveTip()
    {
        if (_tip is null) return;
        _tip.IsOpen = false;
        Root.Children.Remove(_tip);
        _tip = null;
    }

    /// <returns>What a step points at, and on which side of it the note sits.</returns>
    private (FrameworkElement? Target, TeachingTipPlacementMode Side) TourTargetOf(int step)
    {
        FrameworkElement? OnRail(string tag) => Rail.MenuItems.Concat(Rail.FooterMenuItems)
            .OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
        var reader = Page.Content as ReaderView;
        return step switch
        {
            1 => (reader?.TourTarget("page"), TeachingTipPlacementMode.Center),
            2 => (reader?.TourTarget("panel"), TeachingTipPlacementMode.Bottom),
            3 => (reader?.TourTarget("tools"), TeachingTipPlacementMode.Bottom),
            4 => (reader?.TourTarget("note"), TeachingTipPlacementMode.Bottom),
            5 => (reader?.TourTarget("info"), TeachingTipPlacementMode.Bottom),
            6 => (reader?.TourTarget("sign"), TeachingTipPlacementMode.Bottom),
            7 => (OnRail("library"), TeachingTipPlacementMode.Right),
            8 => (OnRail("desk"), TeachingTipPlacementMode.Right),
            _ => (OnRail("guide"), TeachingTipPlacementMode.Right),
        };
    }

    private void ShowTourStep(int step)
    {
        _tourStep = step;
        RemoveTip();
        if (step == 7) ShowSpace("library");
        else if (step == 8) ShowSpace("desk");
        else if (step < 7 && Page.Content is not ReaderView)
        {
            EndTour(); // the reader went away: stop rather than point at nothing
            return;
        }
        // Wait for the layout to settle, so that the note is put where the control really is.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_tourStep != step) return;
            Root.UpdateLayout();
            var (target, side) = TourTargetOf(step);
            if (target is null) return;
            var tip = new TeachingTip
            {
                IsLightDismissEnabled = false,
                PreferredPlacement = side,
                Target = target,
                Title = Strings.Get($"TourStep{step}Title"),
                Subtitle = $"{Strings.Get($"TourStep{step}Body")}\n\n{string.Format(Strings.Get("TourStepOf"), step, TourSteps)}",
                ActionButtonContent = Strings.Get(step == TourSteps ? "TourFinish" : "TourNext"),
                CloseButtonContent = Strings.Get("TourSkip"),
            };
            var escape = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
            escape.Invoked += (_, args) =>
            {
                args.Handled = true;
                EndTour();
            };
            tip.KeyboardAccelerators.Add(escape);
            tip.ActionButtonClick += (_, _) => AdvanceTour();
            tip.CloseButtonClick += (_, _) => EndTour();
            _tip = tip;
            Root.Children.Add(tip);
            tip.IsOpen = true;
        });
    }

    /// <summary>The window changed size: put the note where its control has gone.</summary>
    private void OnTourWindowResized(object sender, SizeChangedEventArgs e)
    {
        if (_tourStep == 0) return;
        _tourSettle ??= CreateSettleTimer();
        _tourSettle.Stop();
        _tourSettle.Start();
    }

    private DispatcherQueueTimer CreateSettleTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(200);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (_tourStep != 0) ShowTourStep(_tourStep);
        };
        return timer;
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
