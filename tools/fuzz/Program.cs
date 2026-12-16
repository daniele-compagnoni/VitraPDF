// Checks the native build against files it should survive. From the repository folder, after .\build.ps1 -Publish:
//   dotnet run --project tools/fuzz -c Release -p:Platform=x64 -- sandbox <work folder>
//       a render worker still works, and is restricted
//   dotnet run --project tools/fuzz -c Release -p:Platform=x64 -- corpus <work folder> <folder of PDFs>
//       every file: open, draw, read, and save a copy in place, which must look the same afterwards
//   dotnet run --project tools/fuzz -c Release -p:Platform=x64 -- mutate <work folder> <folder of PDFs> <count> <seed>
//       the same, on randomly damaged versions of the files; repro <work folder> <folder> <seed> <n>... brings one back
//   dotnet run --project tools/fuzz -c Release -p:Platform=x64 -- speed <work folder>
//       search, merge and worker start times
// A good source of files: test/pdfs in https://github.com/mozilla/pdf.js. Lines starting with ! are findings.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using VitraPdf.Core;
using VitraPdf.RenderHost;
using VitraPdf.Qpdf;

var exe = Path.GetFullPath(Environment.GetEnvironmentVariable("VITRAPDF_EXE") ?? @"artifacts\publish\VitraPDF.exe");
if (!File.Exists(exe)) { Console.Error.WriteLine("Run .\\build.ps1 -Publish first, then run this from the repository folder."); return 1; }
var dir = Path.GetFullPath(args[1]);
Directory.CreateDirectory(dir);

if (args[0] == "sandbox")
{
    var file = Path.Combine(dir, "plain.pdf");
    File.WriteAllBytes(file, Seeds.Text(3));
    var before = Process.GetProcessesByName("VitraPDF").Select(p => p.Id).ToHashSet();
    using var w = WorkerConnection.StartProcess(exe, "--render-worker");
    var doc = DocumentRef.For(file);
    var info = w.Info(doc);
    Console.WriteLine($"open: {info.Status}, {info.Pages.Count} pages");
    var px = new byte[300 * 400 * 4];
    Console.WriteLine($"render: {w.Render(doc, 0, 300, 400, new TileRect(0, 0, 300, 400), px, 0, PageColours.Original)}, ink: {px.Count(b => b < 100) > 0}");
    Console.WriteLine($"text: {w.Text(doc, 0).Count} characters; hits: {w.Search(doc, "sheet", false, false, 0, 3, 50).Count}");
    foreach (var p in Process.GetProcessesByName("VitraPDF").Where(p => !before.Contains(p.Id)))
    {
        Native.OpenProcessToken(p.Handle, 8, out var token);
        var buf = new byte[256];
        Native.GetTokenInformation(token, 25, buf, 256, out _);
        int sidAt = 16; int rid = BitConverter.ToInt32(buf, sidAt + 8);
        Console.WriteLine($"integrity: 0x{rid:x} ({(rid == 0x1000 ? "low" : rid == 0x2000 ? "medium" : "other")})");
        Native.GetTokenInformation(token, 3, buf, 256, out _);
        Console.WriteLine($"privileges left: {BitConverter.ToInt32(buf, 0)}");
        foreach (var (id, name) in new[] { (13, "child processes"), (6, "extension points"), (10, "image load"), (2, "dynamic code") })
        {
            uint flags = 0;
            bool ok = Native.GetProcessMitigationPolicy(p.Handle, id, ref flags, 4);
            Console.WriteLine($"{name}: {(ok ? $"0x{flags:x}" : "query failed " + Marshal.GetLastPInvokeError())}");
        }
    }
    var outFile = Path.Combine(dir, "printed.pdf");
    File.Delete(outFile);
    using var printer = WorkerConnection.StartProcess(exe, "--render-worker");
    var status = printer.PrintStart(doc, "Microsoft Print to PDF", null, "sandbox check", outFile);
    bool page = status == PrintStatus.Ok && printer.PrintPage(0, default);
    bool done = status == PrintStatus.Ok && printer.PrintEnd(true);
    for (int i = 0; i < 20 && (!File.Exists(outFile) || new FileInfo(outFile).Length == 0); i++) Thread.Sleep(500);
    Console.WriteLine($"print: {status}, page {page}, finished {done}, file {(File.Exists(outFile) ? new FileInfo(outFile).Length : -1)} bytes");
    var details = await VitraPdf.Qpdf.EditHost.InspectInWorker(exe, "--inspect-worker", new SourceFile(file, null));
    Console.WriteLine($"inspect (restricted): {(details is null ? "FAILED" : "ok")}");
}
else if (args[0] == "speed") await Speed.Run(exe, dir);
else await Fuzz.Run(args, exe, dir);
return 0;

static partial class Native
{
    [DllImport("advapi32")] public static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32")] public static extern bool GetTokenInformation(nint token, int kind, byte[] info, int length, out int needed);
    [DllImport("kernel32", SetLastError = true)] public static extern bool GetProcessMitigationPolicy(nint process, int policy, ref uint flags, nint length);
    [DllImport("kernel32")] public static extern uint SetErrorMode(uint mode);
}

static class Seeds
{
    public static byte[] Text(int pages)
    {
        var objects = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>" };
        var kids = string.Join(' ', Enumerable.Range(0, pages).Select(i => $"{4 + i * 2} 0 R"));
        objects.Add($"<< /Type /Pages /Count {pages} /Kids [{kids}] >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (int i = 0; i < pages; i++)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Contents {5 + i * 2} 0 R /Resources << /Font << /F1 3 0 R >> >> >>");
            var content = $"BT /F1 32 Tf 60 700 Td (This is sheet number {i + 1}) Tj ET";
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }
        return Build(objects);
    }

    public static byte[] Build(IReadOnlyList<string> objects, string trailer = "")
    {
        var s = new StringBuilder("%PDF-1.7\n");
        var at = new List<int>();
        for (int i = 0; i < objects.Count; i++)
        {
            at.Add(s.Length);
            s.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int xref = s.Length;
        s.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in at) s.Append($"{offset:0000000000} 00000 n \n");
        s.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R {trailer}>>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(s.ToString());
    }
}
