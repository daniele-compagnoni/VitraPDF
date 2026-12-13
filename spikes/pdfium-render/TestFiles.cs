using System.Globalization;
using System.IO.Compression;
using System.Text;

// Generates the worst-case inputs, so nothing personal is ever needed.
internal static class TestFiles
{
    // 100 A4 pages, each one full-page greyscale image at 300 dpi, like a scan.
    public static void Scanned(string path, bool noisy = false) => Write(path, 100, (pdf, page) =>
    {
        const int w = 2480, h = 3508;
        var random = new Random(page);
        var pixels = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                bool ink = y % 60 < 28 && x > 250 && x < w - 250 && (x / 17 + y / 60 * 7) % 9 != 0 && random.Next(3) == 0;
                int grain = noisy || random.Next(40) == 0 ? random.Next(8) : 0;
                pixels[y * w + x] = (byte)(ink ? 30 + grain * 5 : 236 + grain);
            }
        int image = pdf.Stream($"/Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceGray /BitsPerComponent 8", pixels);
        int content = pdf.Stream("", Encoding.ASCII.GetBytes("q 595 0 0 842 0 0 cm /Im Do Q"));
        return (content, $"<< /XObject << /Im {image} 0 R >> >>");
    });

    // 50 pages, each 20,000 stroked curves, like a dense technical drawing.
    public static void Vector(string path) => Write(path, 50, (pdf, page) =>
    {
        var random = new Random(page);
        var ops = new StringBuilder("0.3 w\n");
        for (int i = 0; i < 20_000; i++)
        {
            double x = random.NextDouble() * 560 + 15, y = random.NextDouble() * 800 + 20;
            ops.Append(CultureInfo.InvariantCulture,
                $"{random.NextDouble():F2} {random.NextDouble():F2} {random.NextDouble():F2} RG {x:F1} {y:F1} m {x + 20:F1} {y + 5:F1} {x - 8:F1} {y + 18:F1} {x + 12:F1} {y + 24:F1} c S\n");
        }
        return (pdf.Stream("", Encoding.ASCII.GetBytes(ops.ToString())), "<< >>");
    });

    private static void Write(string path, int pages, Func<PdfWriter, int, (int Content, string Resources)> build)
    {
        using var pdf = new PdfWriter(path);
        int catalog = pdf.Reserve(), tree = pdf.Reserve();
        var kids = new List<int>();
        for (int i = 0; i < pages; i++)
        {
            var (content, resources) = build(pdf, i);
            kids.Add(pdf.Object($"<< /Type /Page /Parent {tree} 0 R /MediaBox [0 0 595 842] /Resources {resources} /Contents {content} 0 R >>"));
        }
        pdf.Fill(tree, $"<< /Type /Pages /Count {pages} /Kids [{string.Join(' ', kids.Select(k => $"{k} 0 R"))}] >>");
        pdf.Fill(catalog, $"<< /Type /Catalog /Pages {tree} 0 R >>");
        pdf.Finish(catalog);
    }

    private sealed class PdfWriter : IDisposable
    {
        private readonly FileStream _file;
        private readonly List<long> _offsets = [];

        public PdfWriter(string path)
        {
            _file = File.Create(path);
            Text("%PDF-1.7\n");
        }

        public int Reserve()
        {
            _offsets.Add(0);
            return _offsets.Count;
        }

        public void Fill(int id, string body)
        {
            _offsets[id - 1] = _file.Position;
            Text($"{id} 0 obj\n{body}\nendobj\n");
        }

        public int Object(string body)
        {
            int id = Reserve();
            Fill(id, body);
            return id;
        }

        public int Stream(string dictionary, byte[] data)
        {
            var packed = new MemoryStream();
            using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(data);
            int id = Reserve();
            _offsets[id - 1] = _file.Position;
            Text($"{id} 0 obj\n<< {dictionary} /Filter /FlateDecode /Length {packed.Length} >>\nstream\n");
            _file.Write(packed.GetBuffer(), 0, (int)packed.Length);
            Text("\nendstream\nendobj\n");
            return id;
        }

        public void Finish(int root)
        {
            long xref = _file.Position;
            Text($"xref\n0 {_offsets.Count + 1}\n0000000000 65535 f \n");
            foreach (var offset in _offsets) Text($"{offset:D10} 00000 n \n");
            Text($"trailer\n<< /Size {_offsets.Count + 1} /Root {root} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        }

        private void Text(string text) => _file.Write(Encoding.ASCII.GetBytes(text));

        public void Dispose() => _file.Dispose();
    }
}
