using VitraPdf.Core;
using VitraPdf.Qpdf;
using Xunit;

namespace VitraPdf.Engine.Tests;

public sealed class NoteImageTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-noteimage").FullName;
    private int _made;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string In(string name) => Path.Combine(_folder, name);

    /// <summary>Two by one pixel: opaque red, then half-clear green.</summary>
    private static SignaturePicture Picture() => SignaturePicture.FromSamples(2, 1, [255, 0, 0, 0, 255, 0], [255, 128])!;

    private string Save(string source, EditState state)
    {
        var output = In($"out{_made++}.pdf");
        Assert.Equal(EditStatus.Ok, PageEditor.Write(new EditJob(source, null, [], state.Pages, output, Marks: state.Marks, Removed: state.Removed)));
        return output;
    }

    private static Mark Note() =>
        Mark.Added(new PageRef(0, 0), MarkKind.Note, new NormRect(0.4f, 0.4f, 0.45f, 0.45f)) with { Text = "See the sketch", Colour = 0xFFD54F };

    [Fact]
    public void A_note_keeps_its_picture_in_the_file()
    {
        TestPdf.Write(In("a.pdf"), (200, 200));
        var saved = Save(In("a.pdf"), EditState.Unchanged(1).Put(Note() with { Picture = Picture() }));

        var read = Assert.Single(EditHost.ReadMarks(saved).Marks);
        Assert.Equal("See the sketch", read.Text);
        Assert.NotNull(read.Picture);
        Assert.Equal((2, 1), (read.Picture.Width, read.Picture.Height));
        Assert.Equal(Picture().ToBgra(), read.Picture.ToBgra());
    }

    [Fact]
    public void Changing_only_the_words_leaves_the_picture_alone()
    {
        TestPdf.Write(In("a.pdf"), (200, 200));
        var first = Save(In("a.pdf"), EditState.Unchanged(1).Put(Note() with { Picture = Picture() }));
        var inFile = EditHost.ReadMarks(first).Marks.Single();

        var second = Save(first, EditState.Unchanged(1).Put(inFile with { Text = "Reworded" }));

        var read = EditHost.ReadMarks(second).Marks.Single();
        Assert.Equal("Reworded", read.Text);
        Assert.Equal(Picture().ToBgra(), read.Picture!.ToBgra());
    }

    [Fact]
    public void A_picture_can_be_added_to_a_note_already_in_the_file_and_taken_off_again()
    {
        TestPdf.Write(In("a.pdf"), (200, 200));
        var plain = Save(In("a.pdf"), EditState.Unchanged(1).Put(Note()));
        var note = EditHost.ReadMarks(plain).Marks.Single();
        Assert.Null(note.Picture);

        var with = Save(plain, EditState.Unchanged(1).Put(note with { Picture = Picture(), Redraw = true }));
        var added = EditHost.ReadMarks(with).Marks.Single();
        Assert.NotNull(added.Picture);

        var without = Save(with, EditState.Unchanged(1).Put(added with { Picture = null, Redraw = true }));
        Assert.Null(EditHost.ReadMarks(without).Marks.Single().Picture);
    }

    [Fact]
    public void Samples_of_the_wrong_size_are_no_picture()
    {
        Assert.Null(SignaturePicture.FromSamples(2, 2, [1, 2, 3], null));
        Assert.Null(SignaturePicture.FromSamples(0, 1, [], null));
        Assert.Null(SignaturePicture.FromSamples(1, 1, [1, 2, 3], [1, 2]));
        Assert.NotNull(SignaturePicture.FromSamples(1, 1, [1, 2, 3], null));
    }
}
