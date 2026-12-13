using System.Diagnostics;
using Microsoft.UI.Xaml.Media;
using Serilog;

namespace VitraPdf.App.Reader;

/// <summary>
/// Measures the viewer against the speed targets. Runs only when VITRAPDF_BENCH=1:
/// scrolls fast for ten seconds, then jumps between pages.
/// </summary>
public sealed partial class ReaderView
{
    private static bool _benchmarked;

    private async void RunBenchmarkIfAsked()
    {
        if (_benchmarked || Environment.GetEnvironmentVariable("VITRAPDF_BENCH") != "1") return;
        _benchmarked = true;
        await Task.Delay(1500);

        LogMemory();
        foreach (var speed in new[] { 3000.0, 12000.0 })
        {
            await ScrollAsync(speed);
            LogMemory();
        }
        await JumpAsync();
        await Task.Delay(8000); // idle memory
        LogMemory();
        Log.Information("BENCH finished");
    }

    private async Task ScrollAsync(double speed)
    {
        Scroller.ChangeView(null, 0, null, true);
        await Task.Delay(1000);

        var frames = new List<double>();
        int blank = 0, soft = 0;
        var clock = Stopwatch.StartNew();
        double previous = 0, offset = 0;
        var finished = new TaskCompletionSource();

        void OnFrame(object? sender, object e)
        {
            double now = clock.Elapsed.TotalMilliseconds;
            if (previous > 0)
            {
                frames.Add(now - previous);
                offset += speed * (now - previous) / 1000;
                var visible = VisibleElements();
                if (visible.Any(v => !v.HasSomething)) blank++;
                if (visible.Any(v => !v.IsSharp)) soft++;
                Scroller.ChangeView(null, offset, null, true);
            }
            previous = now;
            if (now > 10_000 || offset > Scroller.ScrollableHeight) finished.TrySetResult();
        }

        CompositionTarget.Rendering += OnFrame;
        await finished.Task;
        CompositionTarget.Rendering -= OnFrame;

        frames.Sort();
        Log.Information("BENCH scroll {Speed} px/s: {Frames} frames, median {Median:F1} ms, 95th {P95:F1}, 99th {P99:F1}, worst {Worst:F1}; "
            + "frames with a blank page {Blank:P1}, with a page not yet sharp {Soft:P1}",
            speed, frames.Count, frames[frames.Count / 2], frames[(int)(frames.Count * 0.95)], frames[(int)(frames.Count * 0.99)], frames[^1],
            (double)blank / frames.Count, (double)soft / frames.Count);
    }

    private List<PageElement> VisibleElements()
    {
        double top = Scroller.VerticalOffset / Scroller.ZoomFactor;
        var (first, last) = _layout!.Visible(top, top + Scroller.ViewportHeight / Scroller.ZoomFactor);
        return _elements.Values.Where(v => v.Page >= first && v.Page <= last).ToList();
    }

    private async Task JumpAsync()
    {
        var random = new Random(1);
        var targets = Enumerable.Range(0, 20).Select(_ => random.Next(_pages.Count)).ToArray();
        foreach (var (name, pages) in new[] { ("new", targets), ("cached", new[] { targets[^2], targets[^1], targets[^2], targets[^1] }) })
        {
            var times = new List<double>();
            foreach (var page in pages)
            {
                var clock = Stopwatch.StartNew();
                Show(new VitraPdf.Core.Place(page, 0));
                while (clock.Elapsed.TotalSeconds < 5)
                {
                    await Task.Delay(1);
                    var shown = VisibleElements();
                    if (shown.Any(v => v.Page == page) && shown.All(v => v.IsSharp)) break;
                }
                times.Add(clock.Elapsed.TotalMilliseconds);
                await Task.Delay(100);
            }
            times.Sort();
            Log.Information("BENCH jump to {Kind} page: median {Median:F0} ms, worst {Worst:F0} ms", name, times[times.Count / 2], times[^1]);
        }
    }

    private static void LogMemory()
    {
        using var self = Process.GetCurrentProcess();
        long workers = 0;
        int count = 0;
        foreach (var process in Process.GetProcessesByName(self.ProcessName))
        {
            using (process)
                if (process.Id != self.Id && process.MainWindowHandle == 0)
                {
                    workers += process.PrivateMemorySize64;
                    count++;
                }
        }
        Log.Information("BENCH memory: app {App} MB private ({Set} MB working set), {Count} workers {Workers} MB private",
            self.PrivateMemorySize64 >> 20, self.WorkingSet64 >> 20, count, workers >> 20);
    }
}
