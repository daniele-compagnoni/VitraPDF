using Microsoft.UI.Dispatching;
using Serilog;
using VitraPdf.Core;
using VitraPdf.Library;

namespace VitraPdf.App.Reader;

/// <summary>Remembering the place in this document.</summary>
public sealed partial class ReaderView
{
    private DispatcherQueueTimer? _save;
    private long _record;

    /// <summary>Where the reader was when this document was last closed, as a page of the file.</summary>
    private Place? _resume;

    /// <summary>Finds what is known about the file and starts from there.</summary>
    private async Task RememberAsync(int pageCount)
    {
        if (_record != 0 || Program.Library is not { } library) return;
        bool keep = Program.Settings.KeepHistory;
        try
        {
            var (record, state) = await Task.Run(() =>
            {
                var id = library.OpenDocument(_path, LibraryStore.Fingerprint(_path), pageCount, keep);
                return (id, keep ? library.GetState(id) : null);
            });
            _record = record;
            if (state is null) return;
            // Only a place worth coming back to: not the very top of the first page.
            if (state.Page > 0 || state.Down > 0.05) _resume = new Place(state.Page, state.Down);
            _current = Math.Max(state.Page, 0);
            _startDown = state.Down;
            _startZoom = Math.Clamp(state.Zoom, Zoom.Minimum, Zoom.Maximum);
            _fit = (Fit)Math.Clamp(state.Fit, 0, 2);
            _mode = Enum.IsDefined(state.Layout) ? state.Layout : LayoutMode.Continuous;
            _turn = state.Turn & 3;
            ShowChoices();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Warning("The library could not be used: {Error}", error.GetType().Name);
        }
    }

    private void SaveSoon()
    {
        if (_save is null)
        {
            _save = DispatcherQueue.CreateTimer();
            _save.Interval = TimeSpan.FromSeconds(1);
            _save.IsRepeating = false;
            _save.Tick += (_, _) => SaveState();
        }
        _save.Stop();
        _save.Start();
    }

    /// <summary>Called on a timer, and when the tab is hidden or closed.</summary>
    internal void SaveState()
    {
        _save?.Stop();
        if (_disposed || _record == 0 || !_placed || !Program.Settings.KeepHistory || Program.Library is not { } library) return;

        // A hidden view reports no offsets, so work from the last ones seen.
        double top = _view.Vertical / _view.Zoom;
        int page = Single ? _current : _layout!.PageAt(top + 1);
        var box = BoxOf(page);
        // Kept as a page of the file on disk; a page not saved yet cannot be remembered.
        int stored = ToStored(page);
        if (stored < 0) return;
        var state = new ReadingState(stored, Math.Clamp((top - box.Y) / box.Height, 0, 1), _view.Zoom, (int)_fit, _mode, _turn);
        Guard(() => library.SaveState(_record, state));
    }

    /// <summary>After the history is cleared this document's record may be gone; make a new one.</summary>
    internal void RecordAgain()
    {
        if (_record == 0 || Program.Library is not { } library) return;
        _record = 0;
        // Not counted as an opening, so the clearing stays visible on Home.
        Guard(() => _record = library.OpenDocument(_path, LibraryStore.Fingerprint(_path), _savedSlots.Count, keepHistory: false));
    }

    private static void Guard(Action write)
    {
        try
        {
            write();
        }
        catch (Exception error) when (error is IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            Log.Warning("The library could not be written: {Error}", error.GetType().Name);
        }
    }
}
