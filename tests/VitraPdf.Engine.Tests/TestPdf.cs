using System.Text;

namespace VitraPdf.Engine.Tests;

/// <summary>Writes small PDFs for tests, so no documents need to live in the repository.</summary>
internal static class TestPdf
{
    /// <summary>Pages of the given sizes, each with a black square in its top-left corner.</summary>
    public static void Write(string path, params (int Width, int Height)[] pages)
    {
        var objects = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>", "" };
        var kids = new StringBuilder();
        foreach (var (width, height) in pages)
        {
            var content = $"0 0 0 rg 0 {height - 50} 50 50 re f";
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Contents {objects.Count} 0 R /Resources << >> >>");
            kids.Append($"{objects.Count} 0 R ");
        }
        objects[1] = $"<< /Type /Pages /Kids [{kids}] /Count {pages.Length} >>";
        Save(path, objects);
    }

    /// <summary>A blank page with one filled form field whose appearance is a black block.</summary>
    public static void WriteForm(string path)
    {
        const string look = "0 0 0 rg 0 0 100 100 re f";
        Save(path,
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [4 0 R] /Resources << >> >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /V (filled) /Rect [50 50 150 150] /F 4 /P 3 0 R /AP << /N 5 0 R >> >>",
            $"<< /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << >> /Length {look.Length} >>\nstream\n{look}\nendstream",
        ]);
    }

    /// <summary>A blank page shown turned, and cropped to less than its full size.</summary>
    public static void WriteTurned(string path, int rotate) => Save(path,
    [
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 340 440] /CropBox [20 30 320 430] /Rotate {rotate} /Resources << >> >>",
    ]);

    /// <summary>
    /// A 200 x 200 page with a text box near the top, then a check box, two radio buttons of one
    /// field, and a list of colours. The check box and buttons have black blocks for "on".
    /// </summary>
    public static void WriteFields(string path)
    {
        const string on = "0 0 0 rg 0 0 20 20 re f";
        static string Look(string content) => $"<< /Type /XObject /Subtype /Form /BBox [0 0 20 20] /Resources << >> /Length {content.Length} >>\nstream\n{content}\nendstream";
        Save(path,
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R 5 0 R 6 0 R 9 0 R] /DA (0 g /Helv 0 Tf) >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Annots [4 0 R 5 0 R 7 0 R 8 0 R 9 0 R] /Resources << >> >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (who) /Rect [20 170 180 190] /F 4 /P 3 0 R >>",
            "<< /Type /Annot /Subtype /Widget /FT /Btn /T (agree) /V /Off /AS /Off /Rect [20 140 40 160] /F 4 /P 3 0 R /AP << /N << /Yes 10 0 R /Off 11 0 R >> >> >>",
            "<< /FT /Btn /Ff 32768 /T (pick) /V /Off /Kids [7 0 R 8 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Parent 6 0 R /AS /Off /Rect [20 110 40 130] /F 4 /P 3 0 R /AP << /N << /a 10 0 R /Off 11 0 R >> >> >>",
            "<< /Type /Annot /Subtype /Widget /Parent 6 0 R /AS /Off /Rect [60 110 80 130] /F 4 /P 3 0 R /AP << /N << /b 10 0 R /Off 11 0 R >> >> >>",
            "<< /Type /Annot /Subtype /Widget /FT /Ch /Ff 131072 /T (colour) /Opt [(Red) (Green)] /Rect [20 70 180 90] /F 4 /P 3 0 R >>",
            Look(on),
            Look(""),
        ]);
    }

    /// <summary>
    /// Two 200 x 200 pages. The first says "Alpha beta" and "gamma beta", links to page two and to a
    /// web address; the outline is "One" with "Two" nested under it.
    /// </summary>
    public static void WriteText(string path)
    {
        const string first = "BT /F1 12 Tf 20 160 Td (Alpha beta) Tj 0 -20 Td (gamma beta) Tj ET";
        const string second = "BT /F1 12 Tf 20 100 Td (Second page) Tj ET";
        Save(path,
        [
            "<< /Type /Catalog /Pages 2 0 R /Outlines 10 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 5 0 R /Resources << /Font << /F1 7 0 R >> >> /Annots [8 0 R 9 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 6 0 R /Resources << /Font << /F1 7 0 R >> >> >>",
            $"<< /Length {first.Length} >>\nstream\n{first}\nendstream",
            $"<< /Length {second.Length} >>\nstream\n{second}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Annot /Subtype /Link /Rect [20 40 120 60] /Dest [4 0 R /XYZ 0 150 0] >>",
            "<< /Type /Annot /Subtype /Link /Rect [20 10 120 30] /A << /S /URI /URI (https://example.org/) >> >>",
            "<< /Type /Outlines /First 11 0 R /Last 11 0 R /Count 2 >>",
            "<< /Title (One) /Parent 10 0 R /Dest [3 0 R /Fit] /First 12 0 R /Last 12 0 R /Count 1 >>",
            "<< /Title (Two) /Parent 11 0 R /Dest [4 0 R /Fit] >>",
        ]);
    }

    /// <summary>A contents page: <paramref name="pages"/> pages, the first linking to every other one.</summary>
    public static void WriteContents(string path, int pages)
    {
        var objects = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>", "" };
        var kids = string.Concat(Enumerable.Range(3, pages).Select(number => $"{number} 0 R "));
        objects[1] = $"<< /Type /Pages /Kids [{kids}] /Count {pages} >>";
        var links = string.Concat(Enumerable.Range(3 + pages, pages - 1).Select(number => $"{number} 0 R "));
        for (int page = 0; page < pages; page++)
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << >> {(page == 0 ? $"/Annots [{links}]" : "")} >>");
        for (int target = 1; target < pages; target++)
            objects.Add($"<< /Type /Annot /Subtype /Link /Rect [0 {target} 100 {target + 1}] /Dest [{3 + target} 0 R /XYZ 0 100 0] >>");
        Save(path, objects);
    }

    private static void Save(string path, IReadOnlyList<string> objects)
    {
        var file = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(file.Length);
            file.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int table = file.Length;
        file.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) file.Append($"{offset:D10} 00000 n \n");
        file.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        File.WriteAllText(path, file.ToString(), Encoding.ASCII);
    }
}
