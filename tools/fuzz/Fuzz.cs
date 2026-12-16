using System.Collections.Concurrent;
using System.Diagnostics;
using VitraPdf.Core;
using VitraPdf.Qpdf;
using VitraPdf.RenderHost;
using VitraPdf.Signing;

static class Fuzz
{
    const int W = 240, H = 320;

    // corpus <workdir> <folder of pdfs>   |   mutate <workdir> <folder of pdfs> <count> <seed>
    public static async Task Run(string[] args, string exe, string dir)
    {
        Native.SetErrorMode(3);
        if (args[0] == "repro")
        {
            // repro <workdir> <folder> <seed> <index>...
            var pool = Directory.GetFiles(args[2], "*.pdf").Order().Where(f => new FileInfo(f).Length is > 100 and < 200_000).ToArray();
            int s = int.Parse(args[3]);
            foreach (var i in args[4..].Select(int.Parse))
            {
                var r = new Random(s * 100003 + i);
                var origin = pool[r.Next(pool.Length)];
                var bytes = Mutate(File.ReadAllBytes(origin), r);
                var path = Path.Combine(dir, $"m{s}-{i}.pdf");
                File.WriteAllBytes(path, bytes);
                int pages;
                using (var w = WorkerConnection.StartProcess(exe, "--render-worker")) pages = w.Info(DocumentRef.For(path)).Pages.Count;
                var saved = Path.Combine(dir, $"m{s}-{i}-saved.pdf");
                File.Delete(saved);
                File.Copy(path, saved);
                using var session = new EditSession(saved, null, pages, Path.Combine(dir, "work"), EditHost.InWorker(exe, "--edit-worker"));
                var result = await session.SaveAsync(saved);
                Console.WriteLine($"== m{s}-{i} from {Path.GetFileName(origin)}: {bytes.Length} bytes, {pages} pages, save {result}, now {new FileInfo(saved).Length} bytes");
            }
            return;
        }
        var seeds = Directory.GetFiles(args[2], "*.pdf").Order().ToArray();
        List<(string Name, Func<byte[]> Bytes)> cases;
        if (args[0] == "corpus") cases = seeds.Select(f => (Path.GetFileName(f), (Func<byte[]>)(() => File.ReadAllBytes(f)))).ToList();
        else
        {
            var small = seeds.Where(f => new FileInfo(f).Length is > 100 and < 200_000).ToArray();
            int seed = int.Parse(args[4]);
            cases = Enumerable.Range(0, int.Parse(args[3])).Select(i => ($"m{seed}-{i}", (Func<byte[]>)(() =>
            {
                var r = new Random(seed * 100003 + i);
                return Mutate(File.ReadAllBytes(small[r.Next(small.Length)]), r);
            }))).ToList();
        }
        var results = new ConcurrentBag<(string Name, string What)>();
        var counts = new ConcurrentDictionary<string, int>();
        var clock = Stopwatch.StartNew();
        int done = 0;
        await Parallel.ForEachAsync(cases, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (c, _) =>
        {
            var folder = Path.Combine(dir, "t" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                foreach (var what in await One(exe, folder, c.Bytes()))
                {
                    counts.AddOrUpdate(what, 1, (_, n) => n + 1);
                    if (what.StartsWith('!')) results.Add((c.Name, what));
                }
            }
            catch (Exception e) { results.Add((c.Name, "!harness " + e)); }
            finally { try { Directory.Delete(folder, true); } catch { } }
            int n = Interlocked.Increment(ref done);
            if (n % 200 == 0) Console.WriteLine($"  {n}/{cases.Count} after {clock.Elapsed.TotalSeconds:n0}s");
        });
        Console.WriteLine($"{cases.Count} files in {clock.Elapsed.TotalSeconds:n0}s");
        foreach (var (k, v) in counts.OrderBy(p => p.Key)) Console.WriteLine($"{v,6}  {k}");
        var lines = results.OrderBy(r => r.What).ThenBy(r => r.Name).Select(r => $"{r.What}\t{r.Name}").ToArray();
        File.WriteAllLines(Path.Combine(dir, $"findings-{args[0]}.txt"), lines);
        foreach (var l in lines.Take(60)) Console.WriteLine(l);
    }

    static byte[] Mutate(byte[] data, Random r)
    {
        var b = data.ToList();
        for (int k = r.Next(1, 8); k > 0 && b.Count > 20; k--)
        {
            int at = r.Next(b.Count), len = Math.Min(r.Next(1, 64), b.Count - at);
            switch (r.Next(7))
            {
                case 0: b[at] = (byte)r.Next(256); break;
                case 1: b.RemoveRange(at, len); break;
                case 2: b.InsertRange(at, b.GetRange(r.Next(b.Count - len), len)); break;
                case 3: b.RemoveRange(at, b.Count - at); break;
                case 4:
                    while (at < b.Count && b[at] is < (byte)'0' or > (byte)'9') at++;
                    string[] numbers = ["0", "-1", "2147483647", "99999999999", "1", "65535"];
                    if (at < b.Count) { b.RemoveAt(at); b.InsertRange(at, numbers[r.Next(6)].Select(ch => (byte)ch)); }
                    break;
                case 5: for (int j = 0; j < len; j++) b[at + j] = (byte)r.Next(256); break;
                case 6:
                    string[] words = ["/Kids", "/Parent", "/Count", "<<", ">>", "[", "]", "1 0 R", "stream", "endobj", "/Root", "/Encrypt", "null", "/Length", "/Rotate"];
                    b.InsertRange(at, (" " + words[r.Next(words.Length)] + " ").Select(ch => (byte)ch));
                    break;
            }
        }
        return b.ToArray();
    }

    static async Task<List<string>> One(string exe, string folder, byte[] bytes)
    {
        var found = new List<string>();
        var path = Path.Combine(folder, "in.pdf");
        File.WriteAllBytes(path, bytes);

        DocumentInfo? info = null;
        byte[]? before = null;
        var worker = WorkerConnection.StartProcess(exe, "--render-worker");
        string step = "open";
        bool late = false;
        var timer = new Timer(_ => { late = true; worker.Kill(); }, null, 30_000, Timeout.Infinite);
        try
        {
            var doc = DocumentRef.For(path);
            info = worker.Info(doc);
            found.Add($"open {info.Status}");
            if (info.Status == OpenStatus.Ok)
            {
                if (info.Pages.Count > 0)
                {
                    step = "render";
                    var px = new byte[W * H * 4];
                    if (worker.Render(doc, 0, W, H, new TileRect(0, 0, W, H), px, 0, PageColours.Original)) before = px;
                    step = "text"; worker.Text(doc, 0);
                    step = "links"; worker.Links(doc, 0);
                    step = "search"; worker.Search(doc, "the", false, false, 0, 5, 200);
                    step = "words"; worker.Words(doc, 0, 5);
                }
                step = "outline"; worker.Outline(doc);
                step = "details"; worker.Details(doc);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            found.Add(late ? $"worker hung in {step} (stopped)" : $"worker died in {step} (contained)");
        }
        catch (Exception e) { found.Add($"!app-side {e.GetType().Name} in {step}"); }
        finally
        {
            timer.Dispose();
            try { worker.Dispose(); } catch { }
        }

        var file = new SourceFile(path, null);
        found.Add(await Timed("inspect", async t => await EditHost.InspectInWorker(exe, "--inspect-worker", file, t) is null ? "unreadable" : "ok"));
        found.Add(await Timed("marks", async t => await EditHost.MarksInWorker(exe, "--inspect-worker", file, t) is null ? "unreadable" : "ok"));
        found.Add(await Timed("signatures", async t =>
            await DocumentSigner.CheckAsync(new SignatureWorker(exe, "--sign-worker"), path, null, t) is { } r ? (r.Count == 0 ? "none" : "checked") : "unreadable"));

        if (info is { Status: OpenStatus.Ok } && info.Pages.Count is > 0 and < 400)
            found.Add(await Timed("save", async t =>
            {
                using var session = new EditSession(path, null, info.Pages.Count, Path.Combine(folder, "work"), EditHost.InWorker(exe, "--edit-worker"));
                var result = await session.SaveAsync(path, cancel: t);
                var now = File.ReadAllBytes(path);
                if (result != SaveResult.Ok)
                    return now.AsSpan().SequenceEqual(bytes) ? $"refused: {result}" : $"!save said {result} but the file changed";
                using var w = WorkerConnection.StartProcess(exe, "--render-worker");
                using var limit = new Timer(_ => w.Kill(), null, 30_000, Timeout.Infinite);
                try
                {
                    var doc = DocumentRef.For(path);
                    var after = w.Info(doc);
                    if (after.Status != OpenStatus.Ok) return "!saved file does not open";
                    if (after.Pages.Count != info.Pages.Count) return $"!saved file has {after.Pages.Count} pages, had {info.Pages.Count}";
                    if (before is null) return "ok";
                    var px = new byte[W * H * 4];
                    if (!w.Render(doc, 0, W, H, new TileRect(0, 0, W, H), px, 0, PageColours.Original)) return "!saved first page does not draw";
                    int differ = 0;
                    for (int i = 0; i < px.Length; i += 4)
                        if (Math.Abs(px[i] - before[i]) + Math.Abs(px[i + 1] - before[i + 1]) + Math.Abs(px[i + 2] - before[i + 2]) > 96) differ++;
                    return differ > W * H / 100 ? $"!saved first page looks different ({100 * differ / (W * H)}%)" : "ok";
                }
                catch (IOException) { return "!worker died on the saved file"; }
            }));
        return found;
    }

    static async Task<string> Timed(string what, Func<CancellationToken, Task<string>> work)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            var outcome = await work(limit.Token);
            return outcome.StartsWith('!') ? "!" + what + ": " + outcome[1..] : $"{what} {outcome}";
        }
        catch (OperationCanceledException) { return $"!{what}: no answer after 60s"; }
        catch (Exception e) { return $"!{what}: {e.GetType().Name} reached the caller"; }
    }
}
