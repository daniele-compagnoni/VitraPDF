using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using VitraPdf.RenderHost;

namespace VitraPdf.App.Reader;

/// <summary>Asking what to print, then sending it from a worker of its own.</summary>
public sealed partial class ReaderView
{
    private CancellationTokenSource? _printing;
    private bool _mayPrint = true;

    private void OnPrintButton(object sender, RoutedEventArgs e) => Print();

    private async void Print()
    {
        if (_pages.Count == 0 || XamlRoot is null || _printing is not null) return;
        if (!_mayPrint)
        {
            Tell(InfoBarSeverity.Warning, "PrintNotAllowed");
            return;
        }

        // What is printed is what is shown, so an edited document is first written out.
        var document = _document;
        bool asRead = _slots.Count == _sourcePages.Count && !_slots.Where((s, i) => s.Source != 0 || s.Page != i || s.Turn != 0).Any() && _session?.History.Current is not ({ Marks: not null } or { Removed: not null } or { Fields: not null });
        if (!asRead && _session is not null)
        {
            var made = _session.NewWorkFile();
            if (await _session.WriteCopyAsync(made, _slots, _session.History.Current) != Qpdf.EditStatus.Ok || _disposed)
            {
                if (!_disposed) Tell(InfoBarSeverity.Warning, "PrintCannotRead");
                return;
            }
            document = VitraPdf.RenderHost.DocumentRef.For(made, _session.Original.Password);
        }

        var window = Microsoft.UI.Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
        var panel = new PrintPanel(document, _pages, _current, window);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = Strings.Get("PrintTitle"),
            Content = panel,
            PrimaryButtonText = Strings.Get("PrintConfirm"),
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = panel.Ready,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 640.0;
        panel.ReadyChanged += ready => dialog.IsPrimaryButtonEnabled = ready;

        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _disposed) return;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return; // another dialog is already open
        }
        Send(document, panel.Choice());
    }

    private async void Send(DocumentRef document, PrintChoice choice)
    {
        var cancel = _printing = new CancellationTokenSource();
        var cancelButton = new Button { Content = Strings.Get("Cancel") };
        cancelButton.Click += (_, _) => cancel.Cancel();
        Notice.ActionButton = cancelButton;
        Tell(InfoBarSeverity.Informational, "PrintStarting");

        var title = Path.GetFileName(_path);
        var queue = DispatcherQueue;
        int total = choice.Pages.Count * choice.Copies;
        void Progress(int sheet) => ((App)Application.Current).Post(queue, () =>
        {
            if (_printing == cancel && !cancel.IsCancellationRequested) Notice.Message = string.Format(Strings.Get("PrintProgress"), sheet, total);
        }, DispatcherQueuePriority.Low);

        // A driver may ask where to save, from the worker process: let its window come to the front.
        AllowSetForegroundWindow(-1);
        string result;
        try
        {
            result = await PrintJobs.Run(() => SendPages(document, title, choice, Progress, cancel.Token));
        }
        catch (Exception error)
        {
            Log.Error("Printing failed: {Error}", error.GetType().Name);
            result = "PrintFailed";
        }

        _printing = null;
        Notice.ActionButton = null;
        Tell(result is "PrintSent" or "PrintCancelled" ? InfoBarSeverity.Success : InfoBarSeverity.Warning, result);
    }

    /// <returns>The message saying how it went.</returns>
    private static string SendPages(DocumentRef document, string title, PrintChoice choice, Action<int> progress, CancellationToken cancel)
    {
        using var worker = Program.Renderer.StartDedicated();
        // For testing: print into this file instead of to the printer's port.
        var output = Environment.GetEnvironmentVariable("VITRAPDF_PRINT_TO");
        switch (worker.PrintStart(document, choice.Printer, choice.Settings, title, output))
        {
            case PrintStatus.CannotRead: return "PrintCannotRead";
            case PrintStatus.NotAllowed: return "PrintNotAllowed";
            case PrintStatus.PrinterFailed: return "PrintRefused";
        }

        int sheet = 0;
        for (int copy = 0; copy < choice.Copies; copy++)
            foreach (var page in choice.Pages)
            {
                if (cancel.IsCancellationRequested)
                {
                    worker.PrintEnd(finish: false);
                    return "PrintCancelled";
                }
                progress(++sheet);
                if (worker.PrintPage(page, choice.Scale)) continue;
                worker.PrintEnd(finish: false);
                return "PrintFailed";
            }

        return worker.PrintEnd(finish: true) ? "PrintSent" : "PrintFailed";
    }

    [System.Runtime.InteropServices.LibraryImport("user32")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}

/// <summary>Jobs still being sent. The program waits for them before it ends, even with the window closed.</summary>
internal static class PrintJobs
{
    private static readonly List<Task> Running = [];

    public static Task<string> Run(Func<string> job)
    {
        var task = Task.Run(job);
        lock (Running)
        {
            Running.RemoveAll(t => t.IsCompleted);
            Running.Add(task);
        }
        return task;
    }

    public static void Wait()
    {
        Task[] jobs;
        lock (Running) jobs = [.. Running];
        try
        {
            Task.WaitAll(jobs);
        }
        catch (AggregateException error)
        {
            Log.Error("A print job failed at exit: {Error}", error.InnerException?.GetType().Name);
        }
    }
}
