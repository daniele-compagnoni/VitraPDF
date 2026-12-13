using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace VitraPdf.Core;

/// <summary>Writes one-page documents, so that blank pages and pictures can be inserted like any other page.</summary>
public static class PagePdf
{
    /// <param name="width">In points, a 72nd of an inch.</param>
    public static void Blank(string path, float width, float height) => Save(path, width, height, null);

    /// <param name="rgb">Three bytes a pixel, top row first.</param>
    public static void Pixels(string path, int width, int height, byte[] rgb, double dpi)
    {
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zip.Write(rgb);
        Picture(path, width, height, "/DeviceRGB", "/FlateDecode", packed.ToArray(), dpi);
    }

    /// <summary>Puts a JPEG in as it is, losing nothing.</summary>
    /// <returns>False for a kind of JPEG that has to be decoded first.</returns>
    public static bool Jpeg(string path, byte[] jpeg, double dpi)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) return false;
        for (int at = 2; at + 9 < jpeg.Length && jpeg[at] == 0xFF;)
        {
            byte marker = jpeg[at + 1];
            int length = jpeg[at + 2] << 8 | jpeg[at + 3];
            if (marker is 0xC0 or 0xC1 or 0xC2) // baseline, extended and progressive
            {
                int height = jpeg[at + 5] << 8 | jpeg[at + 6], width = jpeg[at + 7] << 8 | jpeg[at + 8], channels = jpeg[at + 9];
                if (jpeg[at + 4] != 8 || width == 0 || height == 0 || channels is not (1 or 3)) return false;
                Picture(path, width, height, channels == 1 ? "/DeviceGray" : "/DeviceRGB", "/DCTDecode", jpeg, dpi);
                return true;
            }
            at += 2 + length;
        }
        return false;
    }

    private static void Picture(string path, int width, int height, string space, string filter, byte[] data, double dpi)
    {
        // A picture with no sensible resolution is taken at screen size; none is let past the PDF page limit.
        if (dpi is not (>= 10 and <= 10000)) dpi = 96;
        double points = Math.Min(72 / dpi, 14400.0 / Math.Max(width, height));
        var header = $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace {space} /BitsPerComponent 8 /Filter {filter} /Length {data.Length} >>";
        Save(path, (float)(width * points), (float)(height * points), (header, data));
    }

    private static void Save(string path, float width, float height, (string Header, byte[] Data)? picture)
    {
        static string N(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        var content = picture is null ? "" : $"q {N(width)} 0 0 {N(height)} 0 0 cm /I Do Q";
        var resources = picture is null ? "<< >>" : "<< /XObject << /I 5 0 R >> >>";

        using var file = File.Create(path);
        var offsets = new List<long>();
        void Text(string text) => file.Write(Encoding.ASCII.GetBytes(text));
        void Start()
        {
            offsets.Add(file.Position);
            Text($"{offsets.Count} 0 obj\n");
        }
        void Object(string body)
        {
            Start();
            Text(body + "\nendobj\n");
        }

        Text("%PDF-1.7\n");
        Object("<< /Type /Catalog /Pages 2 0 R >>");
        Object("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Object($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(width)} {N(height)}] /Contents 4 0 R /Resources {resources} >>");
        Object($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        if (picture is var (header, data))
        {
            Start();
            Text(header + "\nstream\n");
            file.Write(data);
            Text("\nendstream\nendobj\n");
        }

        long table = file.Position;
        Text($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) Text($"{offset:D10} 00000 n \n");
        Text($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
    }
}
