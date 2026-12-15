using VitraPdf.Core;
using VitraPdf.Pdfium;
using VitraPdf.Qpdf;
using Xunit;

namespace VitraPdf.Engine.Tests;

public sealed class VisualSignatureTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-visual-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string At(string name) => Path.Combine(_folder, name);

    /// <summary>A black bar, 40 x 10, inside a transparent border.</summary>
    private static SignaturePicture Bar()
    {
        var pixels = new byte[60 * 30 * 4];
        for (int y = 10; y < 20; y++)
            for (int x = 10; x < 50; x++) pixels[(y * 60 + x) * 4 + 3] = 255;
        return SignaturePicture.FromBgra(60, 30, pixels)!;
    }

    private string Signed(NormRect area)
    {
        var source = At("blank.pdf");
        TestPdf.Write(source, (400, 400));
        var mark = Mark.Added(new PageRef(0, 0), MarkKind.Signature, area) with { Picture = Bar() };
        Write(source, At("signed.pdf"), mark);
        return At("signed.pdf");
    }

    private static void Write(string source, string output, Mark mark, bool flatten = false) =>
        Assert.Equal(EditStatus.Ok, PageEditor.Write(new EditJob(source, null, [], [new PageSlot(0, 0)], output, Marks: [mark], Flatten: flatten)));

    private static bool DarkAt(string path, float u, float v)
    {
        using var document = PdfDocument.Open(path);
        var pixels = TestRender.FirstPage(document, 400, 400);
        int at = ((int)(v * 400) * 400 + (int)(u * 400)) * 4;
        return pixels[at] + pixels[at + 1] + pixels[at + 2] < 200;
    }

    [Fact]
    public void The_empty_border_is_trimmed_and_the_picture_survives_storage()
    {
        var picture = Bar();
        Assert.Equal((40, 10), (picture.Width, picture.Height));
        var stored = SignaturePicture.FromBytes(picture.ToBytes())!;
        Assert.Equal(picture.ToBgra(), stored.ToBgra());
        Assert.Null(SignaturePicture.FromBgra(4, 4, new byte[64]));
        Assert.Null(SignaturePicture.FromBytes([1, 2, 3]));
    }

    [Fact]
    public void It_is_drawn_where_it_was_placed()
    {
        var path = Signed(new NormRect(0.5f, 0.5f, 0.9f, 0.6f));
        Assert.True(DarkAt(path, 0.7f, 0.55f));
        Assert.False(DarkAt(path, 0.2f, 0.2f));
    }

    [Fact]
    public void Transparent_parts_leave_the_page_showing()
    {
        // The test page has a black square in its top-left corner; a see-through signature must not cover it.
        var source = At("blank.pdf");
        TestPdf.Write(source, (400, 400));
        var pixels = new byte[10 * 10 * 4];
        pixels[3] = pixels[^1] = 255;
        var mark = Mark.Added(new PageRef(0, 0), MarkKind.Signature, new NormRect(0, 0, 0.1f, 0.1f)) with { Picture = SignaturePicture.FromBgra(10, 10, pixels) };
        Write(source, At("over.pdf"), mark);
        Assert.True(DarkAt(At("over.pdf"), 0.08f, 0.02f));
    }

    [Fact]
    public void Once_saved_it_is_read_back_and_can_be_moved()
    {
        var path = Signed(new NormRect(0.5f, 0.5f, 0.9f, 0.6f));
        var read = Assert.Single(EditHost.ReadMarks(path).Marks);
        Assert.Equal(MarkKind.Signature, read.Kind);
        Assert.True(read.CanMove && read.CanResize);

        Write(path, At("moved.pdf"), read.Fitted(new NormRect(0.1f, 0.8f, 0.5f, 0.9f)));
        Assert.True(DarkAt(At("moved.pdf"), 0.3f, 0.85f));
        Assert.False(DarkAt(At("moved.pdf"), 0.7f, 0.55f));
    }

    [Fact]
    public void Flattening_draws_it_into_the_page()
    {
        var source = At("blank.pdf");
        TestPdf.Write(source, (400, 400));
        var mark = Mark.Added(new PageRef(0, 0), MarkKind.Signature, new NormRect(0.5f, 0.5f, 0.9f, 0.6f)) with { Picture = Bar() };
        Write(source, At("flat.pdf"), mark, flatten: true);
        Assert.Empty(EditHost.ReadMarks(At("flat.pdf")).Marks);
        Assert.True(DarkAt(At("flat.pdf"), 0.7f, 0.55f));
    }
}

public sealed class SavedSignatureTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-saved-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Saved_signatures_are_kept_and_can_be_deleted()
    {
        using var store = new VitraPdf.Library.LibraryStore(_folder);
        store.AddSignature([1, 2, 3]);
        store.AddSignature([4]);
        var saved = store.Signatures();
        Assert.Equal([[1, 2, 3], [4]], saved.Select(s => s.Data));
        store.DeleteSignature(saved[0].Id);
        Assert.Equal([4], Assert.Single(store.Signatures()).Data);
    }
}
