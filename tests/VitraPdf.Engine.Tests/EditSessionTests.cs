using VitraPdf.Core;
using VitraPdf.Pdfium;
using VitraPdf.Qpdf;
using Xunit;

namespace VitraPdf.Engine.Tests;

public sealed class EditSessionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-session").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string In(string name) => Path.Combine(_folder, name);

    /// <summary>The same journey a job takes to the worker process, without starting one.</summary>
    private static Task<EditStatus> Run(EditJob job, CancellationToken cancel)
    {
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(job);
        return Task.FromResult((EditStatus)EditHost.Run(new MemoryStream(json)));
    }

    private EditSession Open(string name, int pages = 3)
    {
        TestPdf.Write(In(name), [.. Enumerable.Range(1, pages).Select(i => (100 * i, 100))]);
        return new EditSession(In(name), null, pages, In("work"), Run);
    }

    private static int[] Widths(string path)
    {
        using var document = PdfDocument.Open(path);
        return [.. Enumerable.Range(0, document.PageCount).Select(i => (int)document.GetPageSize(i).Width)];
    }

    [Fact]
    public async Task Undo_after_saving_brings_the_deleted_page_back()
    {
        using var session = Open("a.pdf");
        session.History.Do(session.History.Current.Delete([0]));

        Assert.Equal(SaveResult.Ok, await session.SaveAsync(In("a.pdf"), backup: true, cancel: TestContext.Current.CancellationToken));
        Assert.Equal([200, 300], Widths(In("a.pdf")));
        Assert.Equal([100, 200, 300], Widths(In("a.pdf.bak")));
        Assert.False(session.History.IsModified);

        session.History.Undo();
        Assert.True(session.History.IsModified);
        Assert.Equal(SaveResult.Ok, await session.SaveAsync(In("a.pdf"), cancel: TestContext.Current.CancellationToken));
        Assert.Equal([100, 200, 300], Widths(In("a.pdf")));
        Assert.Empty(Directory.GetFiles(_folder, "*.vitrapdf-tmp"));
    }

    [Fact]
    public async Task A_file_changed_by_another_program_is_not_overwritten()
    {
        using var session = Open("a.pdf");
        session.History.Do(session.History.Current.Delete([0]));
        TestPdf.Write(In("a.pdf"), (700, 100), (700, 100));

        Assert.Equal(SaveResult.ChangedOutside, await session.SaveAsync(In("a.pdf"), cancel: TestContext.Current.CancellationToken));
        Assert.Equal([700, 700], Widths(In("a.pdf")));
    }

    [Fact]
    public async Task A_read_only_file_is_reported_and_left_alone()
    {
        using var session = Open("a.pdf");
        session.History.Do(session.History.Current.Delete([0]));
        File.SetAttributes(In("a.pdf"), FileAttributes.ReadOnly);
        try
        {
            Assert.Equal(SaveResult.CannotReplace, await session.SaveAsync(In("a.pdf"), cancel: TestContext.Current.CancellationToken));
            Assert.True(session.History.IsModified);
            Assert.Equal(SaveResult.Ok, await session.SaveAsync(In("b.pdf"), cancel: TestContext.Current.CancellationToken));
            Assert.Equal([200, 300], Widths(In("b.pdf")));
            Assert.Equal(In("b.pdf"), session.FilePath);
        }
        finally
        {
            File.SetAttributes(In("a.pdf"), FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task Inserted_blank_pages_and_pictures_are_saved_and_the_work_folder_is_cleared()
    {
        var session = Open("a.pdf", pages: 1);
        var blank = session.NewWorkFile();
        PagePdf.Blank(blank, 400, 400);
        var picture = session.NewWorkFile();
        PagePdf.Pixels(picture, 2, 1, [255, 0, 0, 0, 0, 255], dpi: 0.5);
        var first = session.AddSource(blank);
        var second = session.AddSource(picture);
        session.History.Do(session.History.Current.Insert(1, [new PageSlot(first, 0), new PageSlot(second, 0)]));

        Assert.Equal(SaveResult.Ok, await session.SaveAsync(In("a.pdf"), cancel: TestContext.Current.CancellationToken));
        Assert.Equal([100, 400, 1], Widths(In("a.pdf"))); // two pixels at 96 to the inch

        session.Dispose();
        Assert.Empty(Directory.GetFileSystemEntries(In("work")));
    }

    [Fact]
    public async Task Damage_that_only_shows_while_writing_stops_the_original_being_replaced()
    {
        // Nothing reads the font until the file is written out, so that is when its damage is found.
        TestPdf.WriteText(In("a.pdf"));
        var text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(In("a.pdf")));
        var damaged = text.Replace("/Type /Font", "/Type /Fo)>");
        Assert.NotEqual(text, damaged);
        var bytes = System.Text.Encoding.Latin1.GetBytes(damaged);
        File.WriteAllBytes(In("a.pdf"), bytes);

        using var session = new EditSession(In("a.pdf"), null, 2, In("work"), Run);
        Assert.Equal(SaveResult.Damaged, await session.SaveAsync(In("a.pdf"), cancel: TestContext.Current.CancellationToken));
        Assert.Equal(bytes, File.ReadAllBytes(In("a.pdf")));
        Assert.Empty(Directory.GetFiles(_folder, "*.vitrapdf-tmp"));
    }

    [Fact]
    public async Task A_file_with_more_pages_than_were_shown_is_not_saved_over()
    {
        TestPdf.Write(In("a.pdf"), (100, 100), (200, 100), (300, 100));
        using var session = new EditSession(In("a.pdf"), null, 2, In("work"), Run); // the viewer found two

        Assert.Equal(SaveResult.Damaged, await session.SaveAsync(In("a.pdf"), cancel: TestContext.Current.CancellationToken));
        Assert.Equal([100, 200, 300], Widths(In("a.pdf")));
    }

    [Fact]
    public async Task A_file_with_fewer_pages_than_were_shown_is_not_saved_over()
    {
        TestPdf.Write(In("a.pdf"), (100, 100), (200, 100));
        using var session = new EditSession(In("a.pdf"), null, 3, In("work"), Run);

        Assert.Equal(SaveResult.Damaged, await session.SaveAsync(In("a.pdf"), cancel: TestContext.Current.CancellationToken));
        Assert.Equal([100, 200], Widths(In("a.pdf")));
    }

    [Fact]
    public async Task A_locked_document_is_saved_still_locked()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "password.pdf"), In("locked.pdf"));
        string password;
        int pages;
        {
            password = "correct horse";
            using var document = PdfDocument.Open(In("locked.pdf"), password);
            pages = document.PageCount;
        }
        using var session = new EditSession(In("locked.pdf"), password, pages, In("work"), Run);
        session.History.Do(session.History.Current.Rotate([0], 1));

        Assert.Equal(SaveResult.Ok, await session.SaveAsync(In("locked.pdf"), cancel: TestContext.Current.CancellationToken));
        Assert.True(Assert.Throws<PdfOpenException>(() => PdfDocument.Open(In("locked.pdf"))).NeedsPassword);
    }
}
