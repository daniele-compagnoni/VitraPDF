using VitraPdf.Core;
using VitraPdf.Pdfium;
using VitraPdf.Qpdf;
using Xunit;

namespace VitraPdf.Engine.Tests;

public sealed class PageEditorTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-edit").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string In(string name) => Path.Combine(_folder, name);

    private string Edit(string source, EditState state, params SourceFile[] inserted)
    {
        var output = In("out.pdf");
        Assert.Equal(EditStatus.Ok, PageEditor.Write(new EditJob(source, null, inserted, state.Pages, output)));
        return output;
    }

    private static string TextOf(PdfDocument document, int page) => string.Concat(document.GetText(page).Chars.Select(char.ConvertFromUtf32));

    [Fact]
    public void Pages_can_be_reordered_and_links_and_outline_follow()
    {
        TestPdf.WriteText(In("a.pdf"));

        var output = Edit(In("a.pdf"), EditState.Unchanged(2).Move([1], 0));

        using var document = PdfDocument.Open(output);
        Assert.StartsWith("Second page", TextOf(document, 0));
        Assert.Equal(0, document.GetLinks(1).First(l => l.Uri is null).Page); // the link now leads to the first page
        Assert.Equal([("One", 1), ("Two", 0)], document.GetOutline().Select(e => (e.Title, e.Page)));
    }

    [Fact]
    public void A_deleted_page_takes_its_links_bookmarks_and_content_with_it()
    {
        TestPdf.WriteText(In("a.pdf"));

        var output = Edit(In("a.pdf"), EditState.Unchanged(2).Delete([1]));

        using var document = PdfDocument.Open(output);
        Assert.Equal(1, document.PageCount);
        Assert.Equal(["One"], document.GetOutline().Select(e => e.Title));
        Assert.DoesNotContain(document.GetLinks(0), l => l.Uri is null);
        Assert.DoesNotContain("Second page", File.ReadAllText(output));
    }

    [Fact]
    public void An_entry_whose_page_goes_keeps_the_entries_under_it()
    {
        TestPdf.WriteText(In("a.pdf"));

        var output = Edit(In("a.pdf"), EditState.Unchanged(2).Delete([0]));

        using var document = PdfDocument.Open(output);
        Assert.Equal([("One", -1, 0), ("Two", 0, 1)], document.GetOutline().Select(e => (e.Title, e.Page, e.Depth)));
    }

    [Fact]
    public void Pages_can_be_turned_copied_and_taken_from_another_file()
    {
        TestPdf.Write(In("a.pdf"), (200, 300), (200, 300));
        TestPdf.Write(In("b.pdf"), (500, 100));

        var state = EditState.Unchanged(2).Rotate([1], 1).Duplicate([0]).Insert(1, [new PageSlot(1, 0)]);
        var output = Edit(In("a.pdf"), state, new SourceFile(In("b.pdf")));

        using var document = PdfDocument.Open(output);
        var sizes = Enumerable.Range(0, document.PageCount).Select(document.GetPageSize).Select(s => ((int)s.Width, (int)s.Height));
        Assert.Equal([(200, 300), (500, 100), (200, 300), (300, 200)], sizes);
    }

    [Fact]
    public void Form_fields_go_with_their_page()
    {
        TestPdf.WriteForm(In("form.pdf"));
        TestPdf.Write(In("a.pdf"), (200, 200));

        var added = Edit(In("a.pdf"), EditState.Unchanged(1).Insert(1, [new PageSlot(1, 0)]), new SourceFile(In("form.pdf")));
        Assert.Contains("/AcroForm", File.ReadAllText(added));

        File.Copy(added, In("both.pdf"));
        var removed = Edit(In("both.pdf"), EditState.Unchanged(2).Delete([1]));
        Assert.DoesNotContain("(filled)", File.ReadAllText(removed));
    }

    [Fact]
    public void A_missing_or_broken_file_fails_without_writing()
    {
        File.WriteAllText(In("bad.pdf"), "not a pdf at all");

        var status = PageEditor.Write(new EditJob(In("bad.pdf"), null, [], [new PageSlot(0, 0)], In("out.pdf")));

        Assert.NotEqual(EditStatus.Ok, status);
        Assert.False(File.Exists(In("out.pdf")));
    }
}
