using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Serilog;
using VitraPdf.Core;
using Windows.UI;

namespace VitraPdf.App;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        ApplyAccent(Program.Settings.UseWindowsAccent);

        _window = new MainWindow(Program.HasFiles);
        _window.Activate();

        Program.Deliver(files => Post(_window.DispatcherQueue, () => _window.OpenFromOutside(files)));

        // The window and the first page come first.
        _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ =>
        {
            Program.Indexer?.Start();
            RecentOnTaskbar.Refresh();
        }, TaskScheduler.Default);
    }

    /// <summary>Overrides the system accent with ink, or removes the override.</summary>
    internal void ApplyAccent(bool useWindowsAccent)
    {
        (string Key, uint Rgb)[] ink =
        [
            ("SystemAccentColor", 0x3A58A0),
            ("SystemAccentColorDark1", 0x2F4B8F), // buttons and links on light
            ("SystemAccentColorDark2", 0x263E78),
            ("SystemAccentColorDark3", 0x1C2F5C),
            ("SystemAccentColorLight1", 0x6F8AD0),
            ("SystemAccentColorLight2", 0x8FA8E8), // buttons and links on dark
            ("SystemAccentColorLight3", 0xB7C8F4),
        ];
        foreach (var (key, rgb) in ink)
        {
            if (useWindowsAccent) Resources.Remove(key);
            else Resources[key] = Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }
    }

    /// <summary>
    /// Queues work for the UI thread. Use this rather than TryEnqueue: an error thrown from a bare
    /// queued callback ends the process at once, with no log and no crash screen.
    /// </summary>
    internal void Post(DispatcherQueue queue, Action work, DispatcherQueuePriority priority = DispatcherQueuePriority.Normal) => queue.TryEnqueue(priority, () =>
    {
        try
        {
            work();
        }
        catch (Exception error)
        {
            if (!Report(error)) throw;
        }
    });

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e) => e.Handled = Report(e.Exception);

    /// <returns>True when the user has been told and the app can carry on.</returns>
    private bool Report(Exception error)
    {
        Log.Fatal(error, "Unhandled error on the UI thread");
        // Keep the window alive long enough to say what happened.
        if (_window is not null && _window.ShowError()) return true;
        CrashMarker.Leave();
        return false;
    }
}