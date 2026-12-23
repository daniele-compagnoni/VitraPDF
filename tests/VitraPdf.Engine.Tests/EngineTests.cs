using VitraPdf.Core;
using VitraPdf.RenderHost;
using Xunit;

namespace VitraPdf.Engine.Tests;

/// <summary>
/// One worker on a thread of the test process. PDFium allows one thread at a time,
/// so these tests stay in one class, which xunit runs one after another.
/// </summary>
public sealed class EngineTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-engine-").FullName;
    private readonly RenderPool _pool = new(WorkerConnection.StartThread, maximumWorkers: 1);

    public void Dispose()
    {
        _pool.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private DocumentRef Pdf(string name, params (int, int)[] pages)
    {
        var path = Path.Combine(_folder, name);
        TestPdf.Write(path, pages);
        return DocumentRef.For(path);
    }

    [Fact]
    public async Task Page_sizes_are_read_from_a_file_with_an_accented_name()
    {
        var info = await _pool.OpenAsync(Pdf("città ✓.pdf", (612, 792), (200, 100)), Cancel);

        Assert.Equal(OpenStatus.Ok, info.Status);
        Assert.Equal([new PageSize(612, 792), new PageSize(200, 100)], info.Pages);
    }

    [Fact]
    public async Task A_page_renders_whole_or_as_a_tile()
    {
        var document = Pdf("square.pdf", (200, 200));

        using var page = await _pool.RenderAsync(document, 0, 200, 200, new TileRect(0, 0, 200, 200), RenderPriority.Visible, Cancel);
        Assert.NotNull(page);
        Assert.Equal(0, Blue(page, 10, 10));
        Assert.Equal(255, Blue(page, 100, 100));

        // At twice the size the square covers 100 pixels; a tile starting at 90 sees its last 10.
        using var tile = await _pool.RenderAsync(document, 0, 400, 400, new TileRect(90, 90, 20, 20), RenderPriority.Visible, Cancel);
        Assert.Equal(0, Blue(tile!, 5, 5));
        Assert.Equal(255, Blue(tile!, 15, 15));
    }

    [Fact]
    public async Task Filled_form_fields_are_drawn()
    {
        var path = Path.Combine(_folder, "form.pdf");
        TestPdf.WriteForm(path);

        using var page = await _pool.RenderAsync(DocumentRef.For(path), 0, 200, 200, new TileRect(0, 0, 200, 200), RenderPriority.Visible, Cancel);

        Assert.Equal(0, Blue(page!, 100, 100));
        Assert.Equal(255, Blue(page!, 10, 10));
    }

    [Fact]
    public async Task A_locked_file_asks_for_its_password()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "password.pdf");

        Assert.Equal(OpenStatus.NeedsPassword, (await _pool.OpenAsync(DocumentRef.For(path), Cancel)).Status);
        Assert.Equal(OpenStatus.NeedsPassword, (await _pool.OpenAsync(DocumentRef.For(path, "wrong"), Cancel)).Status);
        var info = await _pool.OpenAsync(DocumentRef.For(path, "correct horse"), Cancel);
        Assert.Equal(OpenStatus.Ok, info.Status);
        Assert.Single(info.Pages);
    }

    [Fact]
    public async Task Broken_and_missing_files_fail_and_the_worker_carries_on()
    {
        var broken = Path.Combine(_folder, "broken.pdf");
        File.WriteAllText(broken, "this is not a PDF");

        Assert.Equal(OpenStatus.Failed, (await _pool.OpenAsync(DocumentRef.For(broken), Cancel)).Status);
        Assert.Equal(OpenStatus.Failed, (await _pool.OpenAsync(DocumentRef.For(Path.Combine(_folder, "none.pdf")), Cancel)).Status);
        Assert.Equal(OpenStatus.Ok, (await _pool.OpenAsync(Pdf("good.pdf", (100, 100)), Cancel)).Status);
    }

    [Fact]
    public async Task An_open_document_does_not_stop_other_programs_replacing_the_file()
    {
        var document = Pdf("saved.pdf", (100, 100));
        await _pool.OpenAsync(document, Cancel);
        var other = Path.Combine(_folder, "other.pdf");
        TestPdf.Write(other, (300, 300), (300, 300));

        File.Move(other, document.Path, overwrite: true); // how most programs save

        Assert.Equal(2, (await _pool.OpenAsync(DocumentRef.For(document.Path), Cancel)).Pages.Count);
    }

    [Fact]
    public async Task A_cancelled_request_is_not_rendered()
    {
        var document = Pdf("cancel.pdf", (100, 100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _pool.RenderAsync(
            document, 0, 100, 100, new TileRect(0, 0, 100, 100), RenderPriority.Visible, new CancellationToken(true)));
    }

    /// <summary>Finding where a link goes loads that page, which must not unload the page being read.</summary>
    [Fact]
    public async Task A_page_full_of_links_to_other_pages_reads_them_all()
    {
        var path = Path.Combine(_folder, "contents.pdf");
        TestPdf.WriteContents(path, 40);

        var links = await _pool.LinksAsync(DocumentRef.For(path), 0, Cancel);

        Assert.Equal(Enumerable.Range(1, 39), links.Select(link => link.Page));
        Assert.All(links, link => Assert.Equal(0.5f, link.Top, 0.01f));
    }

    /// <summary>Prints into a file, so nothing ever reaches a real printer.</summary>
    [Fact]
    public async Task Chosen_pages_are_printed_and_a_cancelled_job_leaves_nothing()
    {
        const string printer = "Microsoft Print to PDF";
        Assert.SkipUnless(Printers.All().Contains(printer), "This PC has no " + printer);
        var path = Path.Combine(_folder, "text.pdf");
        TestPdf.WriteText(path);
        var printed = Path.Combine(_folder, "printed.pdf");

        using (var worker = _pool.StartDedicated())
        {
            Assert.Equal(PrintStatus.Ok, worker.PrintStart(DocumentRef.For(path), printer, null, "test", printed));
            Assert.True(worker.PrintPage(1, PrintScale.Fit));
            Assert.True(worker.PrintPage(0, PrintScale.ActualSize));
            Assert.False(worker.PrintPage(5, PrintScale.Fit));
            Assert.True(worker.PrintEnd(finish: true));

            Assert.Equal(PrintStatus.Ok, worker.PrintStart(DocumentRef.For(path), printer, null, "cancelled", Path.Combine(_folder, "cancelled.pdf")));
            worker.PrintPage(0, PrintScale.Fit);
            worker.PrintEnd(finish: false);
        }

        // The spooler writes the file after the job is handed over.
        for (int i = 0; i < 100 && !Ready(printed); i++) await Task.Delay(100, Cancel);
        var copy = DocumentRef.For(printed);
        Assert.Equal(2, (await _pool.OpenAsync(copy, Cancel)).Pages.Count);
        // The driver turns letters into shapes, so look at where the ink is. The second source page was
        // asked for first: its one line is halfway down. The first page's two lines are near its top.
        Assert.Equal(0.5, await InkHeight(copy, 0), 0.05);
        Assert.InRange(await InkHeight(copy, 1), 0.38, 0.48);
        Assert.False(Written(Path.Combine(_folder, "cancelled.pdf")));

        // The spooler may remove the empty file of a cancelled job while it is looked at, so a missing file counts as nothing written.
        static bool Written(string file)
        {
            try
            {
                return File.Exists(file) && new FileInfo(file).Length > 0;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
        }

        static bool Ready(string file) => File.Exists(file) && new FileInfo(file).Length > 0 && File.ReadAllText(file).TrimEnd().EndsWith("%%EOF");
    }

    /// <summary>How far down the page the middle of everything drawn on it is, from 0 to 1.</summary>
    private async Task<double> InkHeight(DocumentRef document, int page)
    {
        const int width = 200, height = 280;
        using var bitmap = await _pool.RenderAsync(document, page, width, height, new TileRect(0, 0, width, height), RenderPriority.Visible, Cancel);
        int first = -1, last = -1;
        for (int row = 0; row < height; row++)
            for (int column = 0; column < width; column++)
                if (bitmap!.Pixels[(row * width + column) * 4] < 200)
                {
                    if (first < 0) first = row;
                    last = row;
                }
        Assert.True(first >= 0, "The page is blank.");
        return (first + last) / 2.0 / height;
    }

    private DocumentRef TextPdf()
    {
        var path = Path.Combine(_folder, "text.pdf");
        TestPdf.WriteText(path);
        return DocumentRef.For(path);
    }

    [Fact]
    public async Task Characters_come_with_their_places()
    {
        var text = await _pool.TextAsync(TextPdf(), 0, Cancel);

        Assert.StartsWith("Alpha beta", text.Substring(0, text.Count - 1));
        Assert.Contains("gamma beta", text.Substring(0, text.Count - 1));
        // "Alpha" is written 40 points from the top of a 200 point page, 20 from the left.
        var index = text.CharAt(0.11f, 0.19f);
        Assert.Equal((0, 4), text.WordAt(index));
        Assert.Equal("Alpha", text.Substring(0, 4));
        Assert.Equal(2, text.Lines(0, text.Count - 1).Count);
    }

    [Fact]
    public async Task Search_finds_every_match_with_its_area()
    {
        var document = TextPdf();

        var hits = await _pool.SearchAsync(document, "BETA", matchCase: false, wholeWord: false, 0, 2, 100, Cancel);

        Assert.Equal(2, hits.Count);
        Assert.All(hits, h => Assert.Equal(0, h.Page));
        Assert.True(hits[0].Areas[0].Top < hits[1].Areas[0].Top);
        Assert.Contains("Alpha beta", hits[0].Snippet);
        Assert.Empty(await _pool.SearchAsync(document, "BETA", matchCase: true, wholeWord: false, 0, 2, 100, Cancel));
        Assert.Single(await _pool.SearchAsync(document, "beta", matchCase: false, wholeWord: false, 0, 2, 1, Cancel));
    }

    [Fact]
    public async Task Links_and_outline_point_at_pages()
    {
        var document = TextPdf();

        var links = await _pool.LinksAsync(document, 0, Cancel);
        var outline = await _pool.OutlineAsync(document, Cancel);

        Assert.Equal(2, links.Count);
        Assert.Equal((1, 0.25f), (links[0].Page, links[0].Top));
        Assert.Equal(0.7f, links[0].Area.Top, 3);
        Assert.Equal("https://example.org/", links[1].Uri);
        Assert.Equal([new OutlineEntry("One", 0, 0, 0), new OutlineEntry("Two", 1, 1, 0)], outline);
    }

    [Fact]
    public async Task A_page_can_be_turned_and_recoloured()
    {
        var document = Pdf("turn.pdf", (200, 100)); // the black square is top left
        var tile = new TileRect(0, 0, 100, 200);

        using var turned = await _pool.RenderAsync(document, 0, 100, 200, tile, RenderPriority.Visible, Cancel, turn: 1);
        Assert.Equal(0, Blue(turned!, 75, 25));    // now top right
        Assert.Equal(255, Blue(turned!, 25, 25));

        using var night = await _pool.RenderAsync(document, 0, 100, 200, tile, RenderPriority.Visible, Cancel, turn: 1, colours: PageColours.Night);
        Assert.Equal(220, Blue(night!, 75, 25));   // black ink becomes light
        Assert.Equal(30, Blue(night!, 25, 25));    // white paper becomes dark
    }

    private static byte Blue(RenderedBitmap bitmap, int x, int y) => bitmap.Pixels[(y * bitmap.Width + x) * 4];
}
