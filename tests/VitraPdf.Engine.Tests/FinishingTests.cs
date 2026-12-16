using Xunit;
using VitraPdf.Core;
using VitraPdf.Pdfium;
using VitraPdf.Qpdf;

namespace VitraPdf.Engine.Tests;

public sealed class FinishingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-finish").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string At(string name) => Path.Combine(_folder, name);

    private string Run(string source, int pages, Finish finish, IPictureShrinker? shrinker = null)
    {
        var output = At(Guid.NewGuid().ToString("N") + ".pdf");
        var job = new EditJob(source, null, [], Enumerable.Range(0, pages).Select(i => new PageSlot(0, i)).ToArray(), output, Finish: finish);
        Assert.Equal(EditStatus.Ok, PageEditor.Write(job, shrinker));
        return output;
    }

    private static string Words(string path, int page)
    {
        using var document = PdfDocument.Open(path);
        return document.GetWords(page);
    }

    private string Pages(params (int, int)[] sizes)
    {
        var path = At("source.pdf");
        TestPdf.Write(path, sizes);
        return path;
    }

    [Fact]
    public void PageNumbersCountThePages()
    {
        var made = Run(Pages((300, 400), (300, 400), (300, 400)), 3, new Finish([new PageLine("Page {page} of {pages}", Corner.BottomCentre)]));
        for (int i = 0; i < 3; i++) Assert.Contains($"Page {i + 1} of 3", Words(made, i));
    }

    [Fact]
    public void NumberingCanStartElsewhereAndSkipTheCover()
    {
        var made = Run(Pages((300, 400), (300, 400)), 2, new Finish([new PageLine("n{page}", Corner.TopRight)], FirstNumber: 10, SkipFirst: true));
        Assert.DoesNotContain("n10", Words(made, 0));
        Assert.Contains("n11", Words(made, 1));
    }

    [Fact]
    public void HeaderAndFooterBothAppear()
    {
        var made = Run(Pages((300, 400)), 1, new Finish([new PageLine("Quarterly report", Corner.TopLeft), new PageLine("Draft two", Corner.BottomRight)]));
        Assert.Contains("Quarterly report", Words(made, 0));
        Assert.Contains("Draft two", Words(made, 0));
    }

    [Theory]
    [InlineData(0), InlineData(90), InlineData(180), InlineData(270)]
    public void TextLandsAtTheTopOfThePageAsShown(int rotate)
    {
        var source = At("turned.pdf");
        TestPdf.WriteTurned(source, rotate);
        var made = Run(source, 1, new Finish([new PageLine("TOP", Corner.TopCentre)]));

        using var document = PdfDocument.Open(made);
        var hit = Assert.Single(document.Search(0, "TOP", false, false, 5));
        var area = hit.Areas[0];
        Assert.True(area.Top < 0.2f, $"top {area.Top}");
        Assert.InRange((area.Left + area.Right) / 2, 0.4f, 0.6f);
        Assert.True(area.Right - area.Left > area.Bottom - area.Top, "the words should read across the page");
    }

    [Fact]
    public void WatermarkIsFaintAndInTheMiddle()
    {
        var made = Run(Pages((400, 400)), 1, new Finish(Watermark: new Watermark("COPY", Opacity: 0.2f, Diagonal: false)));
        Assert.Contains("COPY", Words(made, 0));
        using var document = PdfDocument.Open(made);
        var pixels = TestRender.FirstPage(document, 400, 400);
        int faint = 0, dark = 0;
        for (int y = 150; y < 250; y++)
            for (int x = 40; x < 360; x++)
            {
                byte value = pixels[(y * 400 + x) * 4];
                if (value is > 200 and < 250) faint++;
                if (value < 150) dark++;
            }
        Assert.True(faint > 500, $"faint {faint}");
        Assert.Equal(0, dark);
    }

    [Fact]
    public void WordsTheFontCannotWriteFailTheJob()
    {
        var job = new EditJob(Pages((300, 400)), null, [], [new PageSlot(0, 0)], At("no.pdf"), Finish: new Finish(Watermark: new Watermark("機密")));
        Assert.Equal(EditStatus.Failed, PageEditor.Write(job));
    }

    [Fact]
    public void CroppingCutsTheChosenPages()
    {
        var made = Run(Pages((400, 600), (400, 600)), 2, new Finish(Crop: new Crop(0.1f, 0.2f, 0.15f, 0.05f, [1])));
        using var document = PdfDocument.Open(made);
        Assert.Equal(400, document.GetPageSize(0).Width, 0.5);
        Assert.Equal(300, document.GetPageSize(1).Width, 0.5);
        Assert.Equal(450, document.GetPageSize(1).Height, 0.5);
    }

    [Fact]
    public void CroppingFollowsThePageAsShown()
    {
        var source = At("turned.pdf");
        TestPdf.WriteTurned(source, 90); // shown 400 wide and 300 high
        var made = Run(source, 1, new Finish(Crop: new Crop(0.25f, 0, 0.25f, 0)));
        using var document = PdfDocument.Open(made);
        Assert.Equal(200, document.GetPageSize(0).Width, 0.5);
        Assert.Equal(300, document.GetPageSize(0).Height, 0.5);
    }

    [Fact]
    public void CroppingAwayEverythingIsRefused()
    {
        var job = new EditJob(Pages((300, 400)), null, [], [new PageSlot(0, 0)], At("no.pdf"), Finish: new Finish(Crop: new Crop(0.6f, 0, 0.6f, 0)));
        Assert.Equal(EditStatus.Failed, PageEditor.Write(job));
    }

    private sealed class Halver : IPictureShrinker
    {
        public List<(PictureData Picture, int Longest)> Seen { get; } = [];

        public ShrunkPicture? Shrink(PictureData picture, int longestSide, int quality)
        {
            Seen.Add((picture, longestSide));
            return new ShrunkPicture(new byte[2000], picture.Width / 2, picture.Height / 2, picture.Channels);
        }
    }

    private string Photo()
    {
        var path = At("photo.pdf");
        var rgb = new byte[400 * 300 * 3];
        new Random(7).NextBytes(rgb);
        PagePdf.Pixels(path, 400, 300, rgb, 72);
        return path;
    }

    [Fact]
    public void PicturesAreSavedAgainWhenAsked()
    {
        var source = Photo();
        var shrinker = new Halver();
        var made = Run(source, 1, new Finish(Compress: Compression.Small), shrinker);

        var (picture, longest) = Assert.Single(shrinker.Seen);
        Assert.False(picture.IsJpeg);
        Assert.Equal((400, 300, 3), (picture.Width, picture.Height, picture.Channels));
        Assert.Equal(400 * 300 * 3, picture.Data.Length);
        Assert.InRange(longest, 600, 620); // a 400 point page at 110 to the inch
        Assert.True(new FileInfo(made).Length < new FileInfo(source).Length / 10);

        var bytes = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(made));
        Assert.Contains("/DCTDecode", bytes);
    }

    [Fact]
    public void LosslessLeavesPicturesAlone()
    {
        var shrinker = new Halver();
        Run(Photo(), 1, new Finish(Compress: Compression.Lossless), shrinker);
        Assert.Empty(shrinker.Seen);
    }

    [Fact]
    public void APictureThatWouldNotShrinkIsKept()
    {
        var source = Photo();
        var made = Run(source, 1, new Finish(Compress: Compression.Small), new Refuser());
        Assert.True(new FileInfo(made).Length > new FileInfo(source).Length * 0.9);
    }

    private sealed class Refuser : IPictureShrinker
    {
        public ShrunkPicture? Shrink(PictureData picture, int longestSide, int quality) =>
            new(new byte[picture.Data.Length], picture.Width, picture.Height, picture.Channels);
    }

    [Fact]
    public void TheJobSurvivesTheTripToTheWorker()
    {
        var job = new EditJob(Pages((300, 400)), null, [], [new PageSlot(0, 0)], At("worker.pdf"),
            Finish: new Finish([new PageLine("over there", Corner.BottomLeft)], Watermark: new Watermark("W"), Crop: new Crop(0.1f, 0.1f, 0.1f, 0.1f)));
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(job);
        Assert.Equal((int)EditStatus.Ok, EditHost.Run(new MemoryStream(json)));
        Assert.Contains("over there", Words(At("worker.pdf"), 0));
    }
}
