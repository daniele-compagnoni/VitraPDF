using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VitraPdf.App;

/// <summary>
/// Closes a notice by itself once it has been read. Successes and short remarks go first, warnings
/// stay longer, and errors, progress and anything with a button on it wait to be dealt with.
/// </summary>
internal sealed class NoticeLife
{
    private static readonly TimeSpan Success = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Remark = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan Warning = TimeSpan.FromSeconds(10);

    /// <summary>Informational notices that say something happened, as opposed to what is happening or what to do.</summary>
    private static readonly string[] Remarks = ["Reloaded", "SaveCancelled", "Cancelled", "TextNone", "SaveBeforeBookmark"];

    private readonly InfoBar _bar;
    private readonly DispatcherQueueTimer _timer;

    private NoticeLife(InfoBar bar)
    {
        _bar = bar;
        _timer = bar.DispatcherQueue.CreateTimer();
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => Expire();
        // A bar that is already open is told something new by changing its message, so both count.
        bar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => Rearm());
        bar.RegisterPropertyChangedCallback(InfoBar.MessageProperty, (_, _) => Rearm());
        bar.RegisterPropertyChangedCallback(InfoBar.SeverityProperty, (_, _) => Rearm());
    }

    /// <summary>The bar, from now on, closes its own notices. Call once, when the view is made.</summary>
    public static void Attach(InfoBar bar) => _ = new NoticeLife(bar);

    private void Rearm()
    {
        _timer.Stop();
        if (!_bar.IsOpen) return;
        if (LifeOf(_bar.Severity, _bar.Message) is { } life)
        {
            _timer.Interval = life;
            _timer.Start();
        }
    }

    private void Expire()
    {
        // A button appears after the words in some places, so look again now.
        var waiting = _bar.ActionButton is UIElement { Visibility: Visibility.Visible };
        if (_bar.IsOpen && !waiting) _bar.IsOpen = false;
        else if (_bar.IsOpen) _timer.Stop();
    }

    private static TimeSpan? LifeOf(InfoBarSeverity severity, string message) => severity switch
    {
        InfoBarSeverity.Success => Success,
        InfoBarSeverity.Warning => Warning,
        InfoBarSeverity.Informational when Array.Exists(Remarks, key => message == Strings.Get(key)) => Remark,
        _ => null,
    };
}
