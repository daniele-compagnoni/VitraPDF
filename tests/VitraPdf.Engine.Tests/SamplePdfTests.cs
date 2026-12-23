using VitraPdf.Core;
using VitraPdf.Pdfium;
using Xunit;

namespace VitraPdf.Engine.Tests;

public sealed class SamplePdfTests
{
    [Fact]
    public void ThePracticeDocumentOpensWithItsPagesAndOutline()
    {
        var pages = Enumerable.Range(1, 4).Select(i => new SamplePage($"Part {i}",
            [string.Join(' ', Enumerable.Repeat("word", 120)), "A second paragraph."])).ToList();
        var path = Path.Combine(Path.GetTempPath(), $"vitrapdf-sample-{Guid.NewGuid():N}.pdf");
        try
        {
            File.WriteAllBytes(path, SamplePdf.Make(pages, "Practice"));
            using var document = PdfDocument.Open(path);
            Assert.Equal(4, document.PageCount);
            Assert.Equal(4, document.GetOutline().Count);
            Assert.Contains("Part 3", string.Concat(document.GetText(2).Chars.Select(c => (char)c)));
        }
        finally { File.Delete(path); }
    }
}
