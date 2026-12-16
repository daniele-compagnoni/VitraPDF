using System.Diagnostics;
using System.Text;
using VitraPdf.Core;
using VitraPdf.Qpdf;
using VitraPdf.RenderHost;

static class Speed
{
    static byte[] Make(int pages)
    {
        var objects = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>" };
        var kids = string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{4 + i * 2} 0 R"));
        objects.Add($"<< /Type /Pages /Count {pages} /Kids [{kids}] >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        var words = "paper ink glass window river table letter garden stone light".Split(' ');
        var r = new Random(7);
        for (int i = 0; i < pages; i++)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Contents {5 + i * 2} 0 R /Resources << /Font << /F1 3 0 R >> >> >>");
            var c = new StringBuilder("BT /F1 10 Tf 40 780 Td 14 TL\n");
            for (int line = 0; line < 45; line++)
                c.Append('(').AppendJoin(' ', Enumerable.Range(0, 9).Select(_ => words[r.Next(words.Length)])).Append(") Tj T*\n");
            if (i == pages - 1) c.Append("(zanzibar) Tj\n");
            c.Append("ET");
            objects.Add($"<< /Length {c.Length} >>\nstream\n{c}\nendstream");
        }
        return Seeds.Build(objects);
    }

    public static async Task Run(string exe, string dir)
    {
        var big = Path.Combine(dir, "thousand.pdf");
        File.WriteAllBytes(big, Make(1000));

        var starts = new List<double>();
        for (int i = 0; i < 15; i++)
        {
            var clock = Stopwatch.StartNew();
            using var w = WorkerConnection.StartProcess(exe, "--render-worker");
            var doc = DocumentRef.For(big);
            w.Info(doc);
            var px = new byte[600 * 800 * 4];
            w.Render(doc, 0, 600, 800, new TileRect(0, 0, 600, 800), px, 0, PageColours.Original);
            starts.Add(clock.Elapsed.TotalMilliseconds);
        }
        starts.Sort();
        Console.WriteLine($"new worker to first page drawn, 15 runs: median {starts[7]:n0} ms, worst {starts[^1]:n0} ms");

        using var pool = new RenderPool(() => WorkerConnection.StartProcess(exe, "--render-worker"));
        var reference = DocumentRef.For(big);
        await pool.OpenAsync(reference);
        foreach (var (query, label) in new[] { ("glass", "a common word, first results"), ("zanzibar", "a word only on page 1,000"), ("glass", "a common word, again"), ("zanzibar", "a word only on page 1,000, again") })
        {
            var clock = Stopwatch.StartNew();
            for (int first = 0; first < 1000; first += 16)
            {
                var hits = await pool.SearchAsync(reference, query, false, false, first, 16, 1000);
                if (hits.Count > 0) { Console.WriteLine($"search, {label}: {clock.Elapsed.TotalMilliseconds:n0} ms"); break; }
            }
        }

        var inputs = Enumerable.Range(0, 20).Select(i =>
        {
            var path = Path.Combine(dir, $"part{i:00}.pdf");
            File.WriteAllBytes(path, Make(50));
            return new SourceFile(path);
        }).ToArray();
        var slots = Enumerable.Range(0, 20).SelectMany(f => Enumerable.Range(0, 50).Select(p => new PageSlot(f + 1, p))).ToArray();
        var merges = new List<double>();
        for (int i = 0; i < 5; i++)
        {
            var clock = Stopwatch.StartNew();
            var job = new EditJob("", null, inputs, slots, Path.Combine(dir, "merged.pdf"),
                Assemble: new AssembleOptions(OutlineMode.PerFile, inputs.Select(n => Path.GetFileNameWithoutExtension(n.Path)).ToArray()));
            var status = await EditHost.InWorker(exe, "--edit-worker")(job, default);
            if (status != EditStatus.Ok) { Console.WriteLine($"merge: {status}"); return; }
            merges.Add(clock.Elapsed.TotalMilliseconds);
        }
        merges.Sort();
        Console.WriteLine($"merge 20 files, 1,000 pages, 5 runs: median {merges[2] / 1000:n2} s, worst {merges[^1] / 1000:n2} s");
    }
}
