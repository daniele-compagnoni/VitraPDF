using System.Diagnostics;
using System.Text;

if (args is not [var folder])
{
    Console.WriteLine("usage: qpdf-spike <folder containing pdf32000.pdf, scanned.pdf and vector.pdf>");
    return 1;
}

var spec = Path.Combine(folder, "pdf32000.pdf");
var work = Path.Combine(folder, "qpdf-out");
Directory.CreateDirectory(work);
string Out(string name) => Path.Combine(work, name);

Console.WriteLine($"qpdf {Qpdf.Version}");
var original = Check.Read(spec);
Console.WriteLine($"source: {original}");

Console.WriteLine("\n## Merge the specification with itself's first 20 pages");
{
    var inputs = new[] { new Input(spec), new Input(spec, Enumerable.Range(0, 20).ToArray()) };
    foreach (var (label, carry) in new[] { ("pages only", Carry.Nothing), ("links and outline rebuilt", Carry.All) })
    {
        var file = Out(carry == Carry.Nothing ? "merge-naive.pdf" : "merge.pdf");
        var clock = Stopwatch.StartNew();
        Pages.Combine(inputs, file, carry);
        double ms = clock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"{label}: {ms:F0} ms, {new FileInfo(file).Length / 1e6:F1} MB, {Check.Read(file)}");
    }
    int[] samples = [0, 40, 300, 755];
    Console.WriteLine($"pixels identical on sampled pages: {samples.All(p => Check.SamePixels(spec, p, Out("merge.pdf"), p))}, and second input: {Check.SamePixels(spec, 3, Out("merge.pdf"), 759)}");
}

Console.WriteLine("\n## Extract pages 101-150");
{
    var file = Out("extract.pdf");
    Pages.Combine([new Input(spec, Enumerable.Range(100, 50).ToArray())], file);
    Console.WriteLine($"{new FileInfo(file).Length / 1e6:F2} MB, {Check.Read(file)}, first page identical: {Check.SamePixels(spec, 100, file, 0)}");
}

Console.WriteLine("\n## Rotate");
{
    var file = Out("rotated.pdf");
    Pages.Combine([new Input(spec, [0, 1, 2], Rotate: 90)], file);
    Console.WriteLine($"rotation read back: {Check.Rotation(file, 0)}, {Check.Rotation(file, 1)}, {Check.Rotation(file, 2)}");
    var back = Out("rotated-back.pdf");
    Pages.Combine([new Input(file, Rotate: -90)], back);
    Console.WriteLine($"rotated back: {Check.Rotation(back, 0)}, pixels identical to source: {Check.SamePixels(spec, 0, back, 0)}");
}

Console.WriteLine("\n## Metadata");
{
    const string title = "Città – Überprüfung ✓ 日本語";
    var file = Out("metadata – città.pdf"); // non-ASCII file name on purpose
    var xmp = Encoding.UTF8.GetBytes($"<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">{title}</rdf:li></rdf:Alt></dc:title></rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>");
    using (var pdf = Qpdf.Open(spec))
    {
        if (!pdf.Has(pdf.Trailer, "/Info")) pdf.Set(pdf.Trailer, "/Info", pdf.Indirect(pdf.NewDictionary()));
        var info = pdf.Get(pdf.Trailer, "/Info");
        pdf.Set(info, "/Title", pdf.NewText(title));
        pdf.Set(info, "/VitraCustom", pdf.NewText("custom value"));
        pdf.Remove(info, "/Author");
        var stream = pdf.NewStream(xmp);
        var dictionary = pdf.StreamDictionary(stream);
        pdf.Set(dictionary, "/Type", pdf.NewName("/Metadata"));
        pdf.Set(dictionary, "/Subtype", pdf.NewName("/XML"));
        pdf.Set(pdf.Root, "/Metadata", stream);
        pdf.Save(file);
    }
    foreach (bool preserve in new[] { false, true })
    {
        var saveAs = Out("metadata-xmp.pdf");
        using (var pdf = Qpdf.Open(spec))
        {
            var stream = pdf.NewStream(xmp);
            var dictionary = pdf.StreamDictionary(stream);
            pdf.Set(dictionary, "/Type", pdf.NewName("/Metadata"));
            pdf.Set(dictionary, "/Subtype", pdf.NewName("/XML"));
            pdf.Set(pdf.Root, "/Metadata", stream);
            pdf.Save(saveAs, preserveStreams: preserve);
        }
        using var written = Qpdf.Open(saveAs);
        var compressed = written.Has(written.StreamDictionary(written.Get(written.Root, "/Metadata")), "/Filter");
        Console.WriteLine($"{(preserve ? "preserving streams" : "default save")}: XMP compressed {compressed}, {new FileInfo(saveAs).Length / 1e6:F1} MB, file still encrypted {written.IsEncrypted}");
    }
    using var reread = Qpdf.Open(file);
    var saved = reread.Get(reread.Trailer, "/Info");
    Console.WriteLine($"title via PDFium matches: {Check.Read(file).Title == title}");
    Console.WriteLine($"custom key: '{reread.Utf8(reread.Get(saved, "/VitraCustom"))}', author removed: {!reread.Has(saved, "/Author")}");
    Console.WriteLine($"XMP read back identical: {reread.StreamData(reread.Get(reread.Root, "/Metadata")).SequenceEqual(xmp)}");
}

Console.WriteLine("\n## Edit in place: delete page 2, move page 1 to the end");
{
    var file = Out("in-place.pdf");
    using (var pdf = Qpdf.Open(spec))
    {
        pdf.RemovePage(pdf.Page(1));
        var first = pdf.Page(0);
        pdf.RemovePage(first);
        pdf.AddPage(pdf, first);
        pdf.Save(file);
    }
    using var reread = Qpdf.Open(file);
    string[] keys = ["/StructTreeRoot", "/PageLabels", "/Names", "/OpenAction", "/Metadata", "/Outlines", "/MarkInfo"];
    Console.WriteLine($"kept: {string.Join(" ", keys.Where(k => reread.Has(reread.Root, k)))}");
    Console.WriteLine($"{new FileInfo(file).Length / 1e6:F1} MB, {Check.Read(file)}, moved page identical: {Check.SamePixels(spec, 0, file, 754)}");
}

Console.WriteLine("\n## Is a deleted page really gone? (page 2 of an extract that bookmarks point to)");
foreach (bool erase in new[] { false, true })
{
    var source = Out("secret-source.pdf");
    Pages.Combine([new Input(spec, [0, 1, 2])], source);
    using (var pdf = Qpdf.Open(source))
    {
        Pages.Write(pdf, [new Entry("to page 2", new Target(1, ["/Fit"]), [])]);
        pdf.Set(pdf.Page(1), "/VitraMarker", pdf.NewText("DELETED-PAGE-MARKER"));
        pdf.Save(Out("secret-marked.pdf"));
    }
    var after = Out("secret-after.pdf");
    using (var pdf = Qpdf.Open(Out("secret-marked.pdf")))
    {
        var page = pdf.Page(1);
        pdf.RemovePage(page);
        if (erase) pdf.Erase(page);
        pdf.Save(after);
    }
    bool left = File.ReadAllBytes(after).AsSpan().IndexOf("DELETED-PAGE-MARKER"u8) >= 0;
    Console.WriteLine($"{(erase ? "removed and erased" : "removed only")}: page still inside the file: {left}, {new FileInfo(after).Length / 1e3:F0} kB, {Check.Read(after)}");
}

Console.WriteLine("\n## Edit the outline");
{
    var file = Out("outline.pdf");
    int before;
    using (var pdf = Qpdf.Open(spec))
    {
        var entries = Pages.Read(pdf);
        before = entries.Count;
        entries.Insert(0, new Entry("Aggiunto – ✓", new Target(9, ["/Fit"]), [new Entry("Nested", new Target(10, ["/XYZ", "null", "null", "null"]), [])]));
        entries.RemoveAt(entries.Count - 1);
        entries[1] = entries[1] with { Title = "Renamed" };
        Pages.Write(pdf, entries);
        pdf.Save(file);
    }
    using var reread = Qpdf.Open(file);
    var after = Pages.Read(reread);
    Console.WriteLine($"top level {before} -> {after.Count}; first: '{after[0].Title}' page {after[0].Target?.Page + 1}, child '{after[0].Children[0].Title}'; second: '{after[1].Title}'");
    Console.WriteLine(Check.Read(file));
}

Console.WriteLine("\n## Password (AES-256)");
{
    var file = Out("locked.pdf");
    Pages.Combine([new Input(spec, [0, 1, 2])], file, password: "correct horse");
    string refused;
    try { Qpdf.Open(file).Dispose(); refused = "NO, opened without password"; }
    catch (InvalidOperationException e) { refused = e.Message.Contains("password") ? "yes" : e.Message; }
    using var unlocked = Qpdf.Open(file, "correct horse");
    Console.WriteLine($"refused without password: {refused}; opens with it in qpdf ({unlocked.PageCount} pages) and PDFium ({Check.Read(file, "correct horse").Pages} pages)");
}

Console.WriteLine("\n## Forms");
{
    var a = Out("form-a.pdf");
    var b = Out("form-b.pdf");
    MakeForm(a, "first");
    MakeForm(b, "second");
    Pages.Combine([new Input(a), new Input(b)], Out("forms-naive.pdf"), Carry.Nothing);
    Pages.Combine([new Input(a), new Input(b)], Out("forms.pdf"));
    Console.WriteLine($"source form type {Check.Read(a).FormType}; merged pages only {Check.Read(Out("forms-naive.pdf")).FormType}; merged with fields restored {Check.Read(Out("forms.pdf")).FormType} (0 = no form, 1 = AcroForm)");
}

Console.WriteLine("\n## Speed target: merge 20 files, 1,000 pages (median of 5)");
{
    var parts = new List<Input>();
    for (int i = 0; i < 20; i++)
    {
        var part = Out($"part-{i:D2}.pdf");
        Pages.Combine([new Input(spec, Enumerable.Range(i * 37 % 706, 50).ToArray())], part);
        parts.Add(new Input(part));
    }
    foreach (var (label, carry) in new[] { ("pages only", Carry.Nothing), ("with links, outline, forms", Carry.All) })
    {
        var times = new List<double>();
        var file = Out("thousand.pdf");
        for (int run = 0; run < 5; run++)
        {
            var clock = Stopwatch.StartNew();
            Pages.Combine(parts, file, carry);
            times.Add(clock.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        Console.WriteLine($"{label}: {times[2]:F0} ms, inputs {parts.Sum(p => new FileInfo(p.Path).Length) / 1e6:F1} MB, output {new FileInfo(file).Length / 1e6:F1} MB, {Check.Read(file)}");
    }

    var large = new[] { new Input(Path.Combine(folder, "scanned.pdf")), new Input(Path.Combine(folder, "vector.pdf")), new Input(spec) };
    var big = Out("large.pdf");
    var timer = Stopwatch.StartNew();
    Pages.Combine(large, big);
    Console.WriteLine($"large files: {timer.Elapsed.TotalSeconds:F1} s for {new FileInfo(big).Length / 1e6:F0} MB, {Check.Read(big).Pages} pages, peak memory of this process {Process.GetCurrentProcess().PeakWorkingSet64 / 1e6:F0} MB");
}

Console.WriteLine("\n## Broken files");
foreach (var name in new[] { "truncated.pdf", "garbage.pdf" })
{
    try
    {
        using var pdf = Qpdf.Open(Path.Combine(folder, name));
        int pages = pdf.PageCount;
        Console.WriteLine($"{name}: recovered {pages} pages with {pdf.Warnings()} warnings");
        var repaired = Out("repaired.pdf");
        pdf.Save(repaired);
        var sampled = Enumerable.Range(0, pages / 10).Select(i => i * 10).ToList();
        Console.WriteLine($"  sampled pages that are completely blank: {sampled.Count(p => Check.IsBlank(repaired, p))} of {sampled.Count}");
        Console.WriteLine($"  sampled pages that still look like the original: {sampled.Count(p => Check.SamePixels(spec, p, repaired, p))} of {sampled.Count}; warnings seen only while saving: {pdf.Warnings()}");
    }
    catch (InvalidOperationException e)
    {
        Console.WriteLine($"{name}: rejected cleanly ({e.Message.Replace(folder, "…")})");
    }
}
return 0;

// One page with one text field.
static void MakeForm(string path, string fieldName)
{
    using var pdf = Qpdf.Empty();
    using (var blank = Qpdf.Empty())
    {
        var page = blank.Indirect(blank.Parse("<< /Type /Page /MediaBox [0 0 595 842] /Resources << >> >>"));
        pdf.AddPage(blank, page);
        var field = pdf.Indirect(pdf.Parse("<< /Type /Annot /Subtype /Widget /FT /Tx /Rect [100 700 300 730] /F 4 /DA (/Helv 12 Tf 0 g) >>"));
        pdf.Set(field, "/T", pdf.NewText(fieldName));
        var annotations = pdf.NewArray();
        pdf.Append(annotations, field);
        pdf.Set(pdf.Page(0), "/Annots", annotations);
        var fields = pdf.NewArray();
        pdf.Append(fields, field);
        var form = pdf.NewDictionary();
        pdf.Set(form, "/Fields", fields);
        pdf.Set(pdf.Root, "/AcroForm", pdf.Indirect(form));
        pdf.Save(path);
    }
}
