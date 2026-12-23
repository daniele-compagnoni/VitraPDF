using System.Text;

namespace VitraPdf.Core;

/// <summary>A page of the practice document: a heading, and paragraphs under it.</summary>
public sealed record SamplePage(string Heading, IReadOnlyList<string> Paragraphs);

/// <summary>
/// Writes a small, plain PDF with an outline, for practice. It is made from text at run time, so what it
/// says can be translated, and there is no file to ship. Only characters of Latin-1 are drawn.
/// </summary>
public static class SamplePdf
{
    private const int Width = 612, Height = 792, Margin = 72;
    private const int CharsPerLine = 70;

    public static byte[] Make(IReadOnlyList<SamplePage> pages, string title)
    {
        var objects = new List<string>();
        // 1 catalogue, 2 page tree, 3 to 5 fonts, then per page a page and its content, then the outline.
        const int first = 6;
        int outlines = first + pages.Count * 2;
        objects.Add($"<< /Type /Catalog /Pages 2 0 R /Outlines {outlines} 0 R /PageMode /UseOutlines >>");
        objects.Add($"<< /Type /Pages /Count {pages.Count} /Kids [{string.Join(' ', Enumerable.Range(0, pages.Count).Select(i => $"{first + i * 2} 0 R"))}] >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding /WinAnsiEncoding >>");

        for (int i = 0; i < pages.Count; i++)
        {
            int content = first + i * 2 + 1;
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {Width} {Height}] /Contents {content} 0 R " +
                "/Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R >> >> >>");
            var stream = Draw(pages[i], i + 1, pages.Count);
            objects.Add($"<< /Length {Encoding.Latin1.GetByteCount(stream)} >>\nstream\n{stream}\nendstream");
        }

        // The outline: one entry for each page, in a flat list.
        int entry0 = outlines + 1;
        objects.Add($"<< /Type /Outlines /First {entry0} 0 R /Last {entry0 + pages.Count - 1} 0 R /Count {pages.Count} >>");
        for (int i = 0; i < pages.Count; i++)
        {
            var item = $"<< /Title ({Escape(pages[i].Heading)}) /Parent {outlines} 0 R /Dest [{first + i * 2} 0 R /XYZ 0 {Height} null]";
            if (i > 0) item += $" /Prev {entry0 + i - 1} 0 R";
            if (i < pages.Count - 1) item += $" /Next {entry0 + i + 1} 0 R";
            objects.Add(item + " >>");
        }
        objects.Add($"<< /Title ({Escape(title)}) /Producer (VitraPDF) >>");

        var text = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(Encoding.Latin1.GetByteCount(text.ToString()));
            text.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int xref = Encoding.Latin1.GetByteCount(text.ToString());
        text.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) text.Append($"{offset:D10} 00000 n \n");
        text.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R /Info {objects.Count} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(text.ToString());
    }

    private static string Draw(SamplePage page, int number, int count)
    {
        var s = new StringBuilder();
        s.Append("0.18 0.29 0.56 rg\n");
        s.Append($"BT /F3 30 Tf {Margin} {Height - Margin - 24} Td ({Escape(page.Heading)}) Tj ET\n");
        s.Append($"{Margin} {Height - Margin - 40} {Width - 2 * Margin} 1.5 re f\n");
        s.Append("0.1 0.1 0.1 rg\n");
        double y = Height - Margin - 76;
        foreach (var paragraph in page.Paragraphs)
        {
            foreach (var line in Wrap(paragraph))
            {
                s.Append($"BT /F1 12 Tf {Margin} {y:F0} Td ({Escape(line)}) Tj ET\n");
                y -= 18;
            }
            y -= 10;
        }
        s.Append("0.5 0.5 0.5 rg\n");
        s.Append($"BT /F1 9 Tf {Width / 2 - 10} 36 Td ({number} / {count}) Tj ET");
        return s.ToString();
    }

    /// <summary>Breaks a paragraph into lines at spaces.</summary>
    public static IEnumerable<string> Wrap(string paragraph)
    {
        var line = new StringBuilder();
        foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > CharsPerLine)
            {
                yield return line.ToString();
                line.Clear();
            }
            if (line.Length > 0) line.Append(' ');
            line.Append(word);
        }
        if (line.Length > 0) yield return line.ToString();
    }

    private static string Escape(string text)
    {
        var s = new StringBuilder();
        foreach (char c in text)
        {
            if (c is '(' or ')' or '\\') s.Append('\\').Append(c);
            else if (c < 32) s.Append(' ');
            else if (c > 255) s.Append('?'); // beyond what these fonts draw
            else s.Append(c);
        }
        return s.ToString();
    }
}
