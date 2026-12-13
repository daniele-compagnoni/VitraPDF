using System.Text.Json;
using VitraPdf.Core;
using VitraPdf.Pdfium;
using VitraPdf.Qpdf;
using Xunit;

namespace VitraPdf.Engine.Tests;

public sealed class StructureTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-structure").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string In(string name) => Path.Combine(_folder, name);

    private static int Ask(InspectRequest request, Stream output) =>
        EditHost.Inspect(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(request)), output);

    private static DocumentDetails Inspect(string path)
    {
        var output = new MemoryStream();
        Assert.Equal((int)EditStatus.Ok, Ask(new InspectRequest(path), output));
        return JsonSerializer.Deserialize<DocumentDetails>(output.ToArray())!;
    }

    [Fact]
    public void An_edited_outline_is_written_and_follows_moved_pages()
    {
        TestPdf.WriteText(In("a.pdf"));
        var outline = Inspect(In("a.pdf")).Outline;
        Assert.Equal([("One", 0, 0), ("Two", 1, 1)], outline.Select(o => (o.Title, o.Depth, o.Page)));

        outline = OutlineEdit.Add(OutlineEdit.Rename(outline, 1, "Second"), 0, new OutlineItem("Added", 0, 0, 1));
        var state = EditState.Unchanged(2).Move([1], 0);
        Assert.Equal(EditStatus.Ok, PageEditor.Write(new EditJob(In("a.pdf"), null, [], state.Pages, In("b.pdf"), Outline: outline)));

        using var document = PdfDocument.Open(In("b.pdf"));
        Assert.Equal([("One", 0, 1), ("Second", 1, 0), ("Added", 0, 0)],
            document.GetOutline().Select(e => (e.Title, e.Depth, e.Page)));

        Assert.Equal(EditStatus.Ok, PageEditor.Write(new EditJob(In("b.pdf"), null, [], EditState.Unchanged(2).Pages, In("c.pdf"), Outline: [])));
        using var bare = PdfDocument.Open(In("c.pdf"));
        Assert.Empty(bare.GetOutline());
    }

    [Fact]
    public void Attachments_can_be_added_read_back_and_removed()
    {
        TestPdf.WriteText(In("a.pdf"));
        File.WriteAllText(In("note.txt"), "attached words");
        var pages = EditState.Unchanged(2).Pages;

        Assert.Equal(EditStatus.Ok, PageEditor.Write(new EditJob(In("a.pdf"), null, [], pages, In("b.pdf"),
            Attachments: [new Attachment("note.txt", "A note", 0, In("note.txt"))])));
        Assert.Equal([new Attachment("note.txt", "A note", 14)], Inspect(In("b.pdf")).Attachments);

        Assert.Equal(0, Ask(new InspectRequest(In("b.pdf"), Attachment: "note.txt", Output: In("out.txt")), new MemoryStream()));
        Assert.Equal("attached words", File.ReadAllText(In("out.txt")));

        Assert.Equal(EditStatus.Ok, PageEditor.Write(new EditJob(In("b.pdf"), null, [], pages, In("c.pdf"), Attachments: [])));
        Assert.Empty(Inspect(In("c.pdf")).Attachments);
        Assert.DoesNotContain("attached words", File.ReadAllText(In("c.pdf")));
    }

    [Fact]
    public void Page_labels_are_written_and_read_back()
    {
        TestPdf.WriteText(In("a.pdf"));
        LabelRange[] labels = [new(0, "r"), new(1, "D", "A-", 5)];

        Assert.Equal(EditStatus.Ok, PageEditor.Write(new EditJob(In("a.pdf"), null, [], EditState.Unchanged(2).Pages, In("b.pdf"), Labels: labels)));

        Assert.Equal(labels, Inspect(In("b.pdf")).Labels);
    }
}
