using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using VitraPdf.RenderHost;

namespace VitraPdf.App.Reader;

/// <summary>Notices when another program changes the file, and loads it again.</summary>
public sealed partial class ReaderView
{
    private const int ReloadAttempts = 5;

    private FileSystemWatcher? _watcher;
    private DispatcherQueueTimer? _settle;
    private (long Length, DateTime Written) _stamp;
    private int _failedReloads;

    private void Watch()
    {
        _stamp = Stamp();
        var queue = DispatcherQueue;
        _settle = queue.CreateTimer();
        _settle.Interval = TimeSpan.FromMilliseconds(700); // programs often save in several steps
        _settle.IsRepeating = false;
        _settle.Tick += (_, _) => CheckFile();
        try
        {
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(_path)!, Path.GetFileName(_path))
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
            };
            void Changed(object? sender, FileSystemEventArgs e) => ((App)Microsoft.UI.Xaml.Application.Current).Post(queue, () =>
            {
                if (_disposed) return;
                _failedReloads = 0;
                _settle.Stop();
                _settle.Start();
            });
            _watcher.Changed += Changed;
            _watcher.Created += Changed;
            _watcher.Deleted += Changed;
            _watcher.Renamed += Changed;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Log.Warning("Changes to a file cannot be watched: {Error}", error.GetType().Name);
        }
    }

    private void StopWatching()
    {
        _watcher?.Dispose();
        _settle?.Stop();
    }

    private (long, DateTime) Stamp()
    {
        var file = new FileInfo(_path);
        return file.Exists ? (file.Length, file.LastWriteTimeUtc) : default;
    }

    private async void CheckFile()
    {
        if (_disposed || _locked) return;
        if (_saving)
        {
            _settle!.Start(); // look again when the save is over
            return;
        }
        var stamp = Stamp();
        if (stamp == default)
        {
            Tell(InfoBarSeverity.Warning, "FileGone");
            return;
        }
        if (stamp == _stamp) return;

        // Edits are never thrown away without being asked. Saving over the new file is refused.
        if (HasUnsavedChanges)
        {
            _stamp = stamp;
            Tell(InfoBarSeverity.Warning, "ChangedWhileEditing");
            var reload = new Button { Content = Strings.Get("DiscardAndReload") };
            reload.Click += (_, _) =>
            {
                Notice.IsOpen = false;
                _stamp = default;
                _session?.History.Revert();
                ShowEditState();
                CheckFile();
            };
            Notice.ActionButton = reload;
            return;
        }

        var next = DocumentRef.For(_path, _session is null ? _document.Password : _session.FilePassword);
        var info = await Program.Renderer.OpenAsync(next);
        if (_disposed) return;
        if (info.Status != OpenStatus.Ok || info.Pages.Count == 0)
        {
            // Probably still being written; keep showing the old pages and try again.
            Program.Renderer.Close(next);
            if (++_failedReloads < ReloadAttempts) _settle!.Start();
            else Tell(InfoBarSeverity.Warning, "ReloadFailed");
            return;
        }

        _stamp = stamp;
        var old = _document;
        _document = next;
        var here = Here();
        ClearElements();
        ForgetText();
        (_current, _startDown, _startZoom, _placed) = (here.Page, here.Down, Scroller.ZoomFactor, false);
        _mayPrint = info.MayPrint;
        StartSession(info);
        Ready();
        Forget(old);
        Notice.ActionButton = null;
        Tell(InfoBarSeverity.Informational, "Reloaded");
    }

    private void Tell(InfoBarSeverity severity, string text)
    {
        Notice.Severity = severity;
        Notice.Message = Strings.Get(text);
        Notice.IsOpen = true;
    }
}
