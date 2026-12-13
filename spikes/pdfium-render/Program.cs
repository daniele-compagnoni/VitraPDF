using System.Collections.Concurrent;
using System.Diagnostics;

if (args is ["worker", var mapName]) return Worker.Run(mapName);

if (args is not [var folder])
{
    Console.WriteLine("usage: pdfium-render <folder containing pdf32000.pdf>");
    return 1;
}

var spec = Path.Combine(folder, "pdf32000.pdf");
var scanned = Path.Combine(folder, "scanned.pdf");
var vector = Path.Combine(folder, "vector.pdf");
if (!File.Exists(scanned)) TestFiles.Scanned(scanned);
if (!File.Exists(vector)) TestFiles.Vector(vector);
var heavy = Path.Combine(folder, "scanned-heavy.pdf");
if (!File.Exists(heavy)) TestFiles.Scanned(heavy, noisy: true);

const int PageWidth = 1600;  // a page filling a large window at 150% scaling
const int ThumbWidth = 160;
string[] files = [spec, scanned, vector];

Console.WriteLine("## Start a worker, open, render first page (median of 10)");
foreach (var file in files)
{
    var spawn = new List<double>();
    var open = new List<double>();
    var first = new List<double>();
    for (int i = 0; i < 10; i++)
    {
        var clock = Stopwatch.StartNew();
        using var worker = new WorkerClient();
        double a = clock.Elapsed.TotalMilliseconds;
        worker.Open(file);
        double b = clock.Elapsed.TotalMilliseconds;
        worker.Render(0, PageWidth);
        double c = clock.Elapsed.TotalMilliseconds;
        spawn.Add(a); open.Add(b - a); first.Add(c - b);
    }
    Console.WriteLine($"{Name(file)}: {new FileInfo(file).Length / 1e6:F1} MB, spawn {Median(spawn):F0} ms, open {Median(open):F1} ms, first page {Median(first):F0} ms");
}

Console.WriteLine($"\n## Every page, one worker, {PageWidth} px wide (ms)");
foreach (var file in files)
{
    using var worker = new WorkerClient();
    int pages = worker.Open(file);
    var render = new List<double>();
    var overhead = new List<double>();
    var copy = new List<double>();
    var buffer = new byte[WorkerClient.Capacity];
    int failed = 0;
    for (int i = 0; i < pages; i++)
    {
        var clock = Stopwatch.StartNew();
        var (w, h, ms) = worker.Render(i, PageWidth);
        double roundTrip = clock.Elapsed.TotalMilliseconds;
        if (w == 0) { failed++; continue; }
        clock.Restart();
        worker.CopyPixels(buffer, w * h * 4); // stands in for handing pixels to the UI
        copy.Add(clock.Elapsed.TotalMilliseconds);
        render.Add(ms);
        overhead.Add(roundTrip - ms);
    }
    worker.Process.Refresh();
    Console.WriteLine($"{Name(file)}: {pages} pages, {failed} failed | render median {Median(render):F1}, p95 {Percentile(render, 95):F1}, max {render.Max():F0}"
        + $" | IPC median {Median(overhead):F2}, p95 {Percentile(overhead, 95):F2} | copy out median {Median(copy):F1}"
        + $" | worker memory {worker.Process.PrivateMemorySize64 / 1e6:F0} MB, peak {worker.Process.PeakWorkingSet64 / 1e6:F0} MB");

    var thumbs = Stopwatch.StartNew();
    for (int i = 0; i < pages; i++) worker.Render(i, ThumbWidth);
    Console.WriteLine($"  thumbnails ({ThumbWidth} px): all {pages} in {thumbs.Elapsed.TotalSeconds:F2} s, {thumbs.Elapsed.TotalMilliseconds / pages:F1} ms each");
}

Console.WriteLine("\n## Getting pixels back: shared memory vs pipe (median of 100, ms)");
using (var worker = new WorkerClient())
{
    foreach (var (label, bytes) in new[] { ("1600x2070", 1600 * 2070 * 4), ("2400x3100", 2400 * 3100 * 4) })
    {
        var buffer = new byte[bytes];
        var shared = new List<double>();
        var pipe = new List<double>();
        for (int i = 0; i < 100; i++)
        {
            var clock = Stopwatch.StartNew();
            worker.Ping(); // the pixels are already in place
            worker.CopyPixels(buffer, bytes);
            shared.Add(clock.Elapsed.TotalMilliseconds);
            clock.Restart();
            worker.ReceiveThroughPipe(buffer);
            pipe.Add(clock.Elapsed.TotalMilliseconds);
        }
        Console.WriteLine($"{label} ({bytes / 1e6:F0} MB): shared memory {Median(shared):F2}, pipe {Median(pipe):F2}");
    }
}

Console.WriteLine($"\n## Parallel workers, {PageWidth} px (pages per second)");
foreach (var file in files)
{
    var line = new List<string>();
    foreach (int count in new[] { 1, 2, 4, 8, 12 })
    {
        var workers = Enumerable.Range(0, count).Select(_ => new WorkerClient()).ToArray();
        int pages = 0;
        foreach (var w in workers) pages = w.Open(file);
        int total = Math.Min(pages, 200);
        var queue = new ConcurrentQueue<int>(Enumerable.Range(0, total));
        var clock = Stopwatch.StartNew();
        var threads = workers.Select(w => new Thread(() => { while (queue.TryDequeue(out var p)) w.Render(p, PageWidth); })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        line.Add($"{count}: {total / clock.Elapsed.TotalSeconds:F0}");
        foreach (var w in workers) w.Dispose();
    }
    Console.WriteLine($"{Name(file)}: {string.Join(", ", line)}");
}

Console.WriteLine("\n## Time to notice a crash (ms, 3 tries each)");
foreach (bool reporting in new[] { true, false })
{
    Environment.SetEnvironmentVariable("SPIKE_KEEP_WER", reporting ? "1" : null);
    var times = new List<string>();
    for (int i = 0; i < 3; i++)
    {
        using var doomed = new WorkerClient();
        var timer = Stopwatch.StartNew();
        doomed.Crash();
        times.Add($"{timer.Elapsed.TotalMilliseconds:F0}");
    }
    Console.WriteLine($"Windows Error Reporting {(reporting ? "on" : "off")}: {string.Join(", ", times)}");
}

Console.WriteLine("\n## Worker private memory while paging through a scan (MB)");
foreach (var file in new[] { scanned, heavy })
{
    using var worker = new WorkerClient();
    worker.Open(file);
    var line = new List<string>();
    int Memory() { worker.Process.Refresh(); return (int)(worker.Process.PrivateMemorySize64 / 1_000_000); }
    line.Add($"opened {Memory()}");
    for (int i = 0; i < 100; i++)
    {
        worker.Render(i, PageWidth);
        if (i is 0 or 9 or 24 or 49 or 99) line.Add($"{i + 1} pages {Memory()}");
    }
    worker.Open(file);
    line.Add($"after close and reopen {Memory()}");
    Console.WriteLine($"{Name(file)} ({new FileInfo(file).Length / 1e6:F0} MB): {string.Join(", ", line)}");
}

Console.WriteLine("\n## Crashes and broken files");
{
    var victim = new WorkerClient();
    victim.Open(spec);
    var clock = Stopwatch.StartNew();
    victim.Crash();
    double noticed = clock.Elapsed.TotalMilliseconds;
    int code = victim.Process.ExitCode;
    victim.Dispose();
    clock.Restart();
    using var replacement = new WorkerClient();
    replacement.Open(spec);
    var (w, _, _) = replacement.Render(0, PageWidth);
    Console.WriteLine($"crash noticed after {noticed:F0} ms (exit 0x{code:X8}); replacement rendering again after {clock.Elapsed.TotalMilliseconds:F0} ms, ok={w > 0}; host still running");

    var bytes = File.ReadAllBytes(spec);
    var truncated = Path.Combine(folder, "truncated.pdf");
    var garbage = Path.Combine(folder, "garbage.pdf");
    File.WriteAllBytes(truncated, bytes[..(bytes.Length / 2)]);
    var noise = new byte[100_000];
    new Random(1).NextBytes(noise);
    File.WriteAllBytes(garbage, noise);
    foreach (var bad in new[] { truncated, garbage })
    {
        int result = replacement.Open(bad);
        Console.WriteLine($"{Name(bad)}: {(result >= 0 ? $"opened with {result} pages" : $"rejected, PDFium error {-result}")}");
        replacement.Ping(); // throws if the worker died
    }
}

// Pictures to check the pixels by eye.
foreach (var (file, page) in new[] { (spec, 40), (scanned, 0), (vector, 0) })
{
    using var worker = new WorkerClient();
    worker.Open(file);
    var (w, h, _) = worker.Render(page, 700);
    var pixels = new byte[w * h * 4];
    worker.CopyPixels(pixels, pixels.Length);
    Png.Save(Path.Combine(folder, Path.GetFileNameWithoutExtension(file) + ".png"), pixels, w, h);
}
return 0;

static string Name(string path) => Path.GetFileName(path);
static double Median(List<double> values) => Percentile(values, 50);
static double Percentile(List<double> values, int percentile)
{
    var sorted = values.Order().ToList();
    return sorted[(int)Math.Ceiling(percentile / 100.0 * sorted.Count) - 1];
}
