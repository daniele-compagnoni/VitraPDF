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
