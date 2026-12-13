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

    private static byte Blue(RenderedBitmap bitmap, int x, int y) => bitmap.Pixels[(y * bitmap.Width + x) * 4];
}
