using VitraPdf.Core;
using VitraPdf.Pdfium;
using VitraPdf.Qpdf;
using Xunit;

namespace VitraPdf.Engine.Tests;

public sealed class AnnotationTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-marks").FullName;
    private int _made;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string In(string name) => Path.Combine(_folder, name);

    private string Save(string source, EditState state, bool flatten = false, params SourceFile[] inserted)
    {
        var output = In($"out{_made++}.pdf");
        Assert.Equal(EditStatus.Ok, PageEditor.Write(new EditJob(source, null, inserted, state.Pages, output,
            Marks: state.Marks, Removed: state.Removed, Fields: state.Fields, Flatten: flatten)));
        return output;
    }

    /// <summary>The colour at a place on a page as it is shown, as 0xRRGGBB.</summary>
    private static unsafe int Pixel(string path, int page, float u, float v)
    {
        using var document = PdfDocument.Open(path);
        var size = document.GetPageSize(page);
        int width = (int)size.Width * 2, height = (int)size.Height * 2;
        var pixels = new byte[width * height * 4];
        fixed (byte* buffer = pixels) Assert.True(document.Render(page, width, height, new TileRect(0, 0, width, height), buffer));
        int at = ((int)(v * (height - 1)) * width + (int)(u * (width - 1))) * 4;
        return pixels[at + 2] << 16 | pixels[at + 1] << 8 | pixels[at];
    }

    private static bool Reddish(int colour) => (colour >> 16 & 255) > 150 && (colour >> 8 & 255) < 120 && (colour & 255) < 120;

    private static void Near(NormRect expected, NormRect actual)
    {
        Assert.Equal(expected.Left, actual.Left, 0.01f);
        Assert.Equal(expected.Top, actual.Top, 0.01f);
        Assert.Equal(expected.Right, actual.Right, 0.01f);
        Assert.Equal(expected.Bottom, actual.Bottom, 0.01f);
    }

    private const int Red = 0xE02020;

    private static Mark One(MarkKind kind, NormRect area) => Mark.Added(new PageRef(0, 0), kind, area) with
    {
        Colour = Red,
        Width = 6,
        Author = "A reader",
    };

    private static Mark[] Every()
    {
        var line = new NormRect(0.1f, 0.62f, 0.9f, 0.62f);
        return
        [
            One(MarkKind.Highlight, new NormRect(0.1f, 0.05f, 0.5f, 0.1f)) with { Quads = [new NormRect(0.1f, 0.05f, 0.5f, 0.1f)], Text = "Look here" },
            One(MarkKind.Underline, new NormRect(0.1f, 0.12f, 0.5f, 0.17f)) with { Quads = [new NormRect(0.1f, 0.12f, 0.5f, 0.17f)] },
            One(MarkKind.StrikeOut, new NormRect(0.1f, 0.19f, 0.5f, 0.24f)) with { Quads = [new NormRect(0.1f, 0.19f, 0.5f, 0.24f)] },
            One(MarkKind.Note, new NormRect(0.7f, 0.05f, 0.8f, 0.1f)) with { Text = "Über die Brücke — ✓ any language in a comment" },
            One(MarkKind.Ink, new NormRect(0.1f, 0.3f, 0.5f, 0.3f)) with { Strokes = [[new(0.1f, 0.3f, 0.9f), new(0.3f, 0.3f, 0.9f), new(0.5f, 0.3f, 0.2f)]] },
            One(MarkKind.Rectangle, new NormRect(0.1f, 0.35f, 0.4f, 0.55f)),
            One(MarkKind.Ellipse, new NormRect(0.5f, 0.35f, 0.9f, 0.55f)),
            One(MarkKind.Arrow, line) with { Strokes = [[new(line.Left, line.Top), new(line.Right, line.Bottom)]] },
            One(MarkKind.Text, new NormRect(0.1f, 0.68f, 0.9f, 0.8f)) with { Text = "Typed on the page (è, €)", FontSize = 14 },
            One(MarkKind.Stamp, new NormRect(0.2f, 0.82f, 0.8f, 0.95f)) with { Text = "APPROVED" },
        ];
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Every_kind_of_annotation_reads_back_where_it_was_put_and_is_drawn_there(int rotate)
    {
        TestPdf.WriteTurned(In("a.pdf"), rotate);
        var made = Every();
        var output = Save(In("a.pdf"), made.Aggregate(EditState.Unchanged(1), (state, mark) => state.Put(mark)));

        var read = EditHost.ReadMarks(output).Marks;
        Assert.Equal(made.Select(m => m.Kind), read.Select(m => m.Kind));
        foreach (var (before, after) in made.Zip(read))
        {
            Near(before.Area, after.Area);
            Assert.Equal(before.Text, after.Text);
            Assert.Equal("A reader", after.Author);
            Assert.Equal(Red, after.Colour);
        }
        Assert.Equal(made[4].Strokes[0].Select(p => p.Pressure), read[4].Strokes[0].Select(p => p.Pressure));

        Assert.True(Reddish(Pixel(output, 0, 0.11f, 0.12f - 0.0f + 0.046f)), "underline");
        Assert.True(Reddish(Pixel(output, 0, 0.3f, 0.3f)), "ink");
        Assert.True(Reddish(Pixel(output, 0, 0.25f, 0.355f)), "rectangle");
        Assert.True(Reddish(Pixel(output, 0, 0.4f, 0.62f)), "arrow");
        Assert.NotEqual(0xFFFFFF, Pixel(output, 0, 0.2f, 0.075f)); // highlight
        Assert.Equal(0xFFFFFF, Pixel(output, 0, 0.95f, 0.5f));
    }

    [Fact]
    public void Annotations_in_the_file_can_be_moved_commented_and_removed()
    {
        TestPdf.WriteTurned(In("a.pdf"), 90);
        var first = Save(In("a.pdf"), Every().Aggregate(EditState.Unchanged(1), (state, mark) => state.Put(mark)));
        var inFile = EditHost.ReadMarks(first).Marks;

        var square = inFile.Single(m => m.Kind == MarkKind.Rectangle);
        var state = EditState.Unchanged(1)
            .Put(square.Moved(0.5f, 0))
            .Put(inFile[0] with { Text = "Changed" })
            .Erase(inFile.Single(m => m.Kind == MarkKind.Arrow));
        var second = Save(first, state);

        var read = EditHost.ReadMarks(second).Marks;
        Assert.Equal(inFile.Count - 1, read.Count);
        Assert.DoesNotContain(read, m => m.Kind == MarkKind.Arrow);
        Assert.Equal("Changed", read[0].Text);
        Near(square.Moved(0.5f, 0).Area, read.Single(m => m.Kind == MarkKind.Rectangle).Area);
        Assert.Equal(0xFFFFFF, Pixel(second, 0, 0.4f, 0.62f));
        // What the edit state shows is what was saved.
        Assert.Equal(read.Select(m => m.Kind), state.MarksOn(state.Pages[0], inFile).Select(m => m.Kind));
    }

    [Fact]
    public void A_copied_page_has_annotations_of_its_own()
    {
        TestPdf.Write(In("a.pdf"), (200, 200));
        var mark = One(MarkKind.Rectangle, new NormRect(0.4f, 0.4f, 0.6f, 0.6f));
        var state = EditState.Unchanged(1).Put(mark).Duplicate([0]);
        var onCopy = state.MarksOn(state.Pages[1], []).Single();
        state = state.Put(onCopy.Moved(0.3f, 0));

        var read = EditHost.ReadMarks(Save(In("a.pdf"), state)).Marks;

        Assert.Equal(2, read.Count);
        Assert.Equal((0, 0.4f), (read[0].Page.Page, MathF.Round(read[0].Area.Left, 2)));
        Assert.Equal((1, 0.7f), (read[1].Page.Page, MathF.Round(read[1].Area.Left, 2)));
    }

    [Fact]
    public void Annotations_follow_a_page_from_another_file_and_a_reordered_one()
    {
        TestPdf.Write(In("a.pdf"), (200, 200));
        TestPdf.Write(In("b.pdf"), (200, 200));
        var state = EditState.Unchanged(1).Insert(0, [new PageSlot(1, 0)])
            .Put(Mark.Added(new PageRef(1, 0), MarkKind.Note, new NormRect(0.1f, 0.1f, 0.2f, 0.2f)) with { Text = "inserted" })
            .Put(One(MarkKind.Note, new NormRect(0.5f, 0.5f, 0.6f, 0.6f)) with { Text = "original" });

        var read = EditHost.ReadMarks(Save(In("a.pdf"), state, false, new SourceFile(In("b.pdf")))).Marks;

        Assert.Equal(["inserted", "original"], read.Select(m => m.Text));
    }

    [Fact]
    public void Words_the_standard_fonts_lack_are_refused_rather_than_lost()
    {
        TestPdf.Write(In("a.pdf"), (200, 200));
        var state = EditState.Unchanged(1).Put(One(MarkKind.Text, new NormRect(0, 0, 1, 1)) with { Text = "漢字" });

        var status = PageEditor.Write(new EditJob(In("a.pdf"), null, [], state.Pages, In("out.pdf"), Marks: state.Marks));

        Assert.Equal(EditStatus.Failed, status);
        Assert.False(WinAnsi.CanShow("漢字"));
    }

    [Fact]
    public void A_form_can_be_filled_and_the_values_are_drawn()
    {
        TestPdf.WriteFields(In("a.pdf"));
        var boxes = EditHost.ReadMarks(In("a.pdf")).Boxes;
        Assert.Equal([FieldKind.Text, FieldKind.Check, FieldKind.Radio, FieldKind.Radio, FieldKind.Combo], boxes.Select(b => b.Kind));
        Assert.Equal(["Red", "Green"], boxes[4].Options);
        Assert.Equal(["a", "b"], boxes.Skip(2).Take(2).Select(b => b.OnState));

        var state = EditState.Unchanged(1)
            .Fill(new FieldValue(0, "who", "Ada Lovelace"))
            .Fill(new FieldValue(0, "agree", "Yes"))
            .Fill(new FieldValue(0, "pick", "b"))
            .Fill(new FieldValue(0, "colour", "Green"));
        var output = Save(In("a.pdf"), state);

        var after = EditHost.ReadMarks(output).Boxes;
        Assert.Equal(["Ada Lovelace", "Yes", "b", "b", "Green"], after.Select(b => b.Value));
        Assert.Equal(0, Pixel(output, 0, 0.15f, 0.25f)); // the tick box's black look
        Assert.Equal(0, Pixel(output, 0, 0.35f, 0.4f)); // the second radio button
        Assert.Equal(0xFFFFFF, Pixel(output, 0, 0.15f, 0.4f)); // and not the first
        Assert.True(Dark(output, after[0].Area), "text in the text box");
        Assert.True(Dark(output, after[4].Area), "text in the list");
    }

    [Fact]
    public void Text_beyond_the_standard_fonts_is_left_for_the_reader_to_draw()
    {
        TestPdf.WriteFields(In("a.pdf"));

        var output = Save(In("a.pdf"), EditState.Unchanged(1).Fill(new FieldValue(0, "who", "Ωmega")));

        Assert.Equal("Ωmega", EditHost.ReadMarks(output).Boxes[0].Value);
        Assert.Contains("/NeedAppearances true", File.ReadAllText(output));
    }

    [Fact]
    public void Flattening_leaves_the_look_and_nothing_to_change()
    {
        TestPdf.WriteFields(In("a.pdf"));
        var state = EditState.Unchanged(1)
            .Put(One(MarkKind.Rectangle, new NormRect(0.5f, 0.6f, 0.8f, 0.9f)))
            .Put(One(MarkKind.Stamp, new NormRect(0.1f, 0.65f, 0.4f, 0.75f)) with { Text = "DRAFT" })
            .Fill(new FieldValue(0, "who", "Ada"))
            .Fill(new FieldValue(0, "agree", "Yes"));

        var output = Save(In("a.pdf"), state, flatten: true);

        var read = EditHost.ReadMarks(output);
        Assert.Empty(read.Marks);
        Assert.Empty(read.Boxes);
        Assert.DoesNotContain("/AcroForm", File.ReadAllText(output));
        Assert.True(Reddish(Pixel(output, 0, 0.51f, 0.75f)), "the rectangle");
        Assert.Equal(0, Pixel(output, 0, 0.15f, 0.25f));
        Assert.True(Dark(output, new NormRect(0.1f, 0.05f, 0.9f, 0.15f)), "the filled text");
    }

    [Fact]
    public async Task A_page_can_be_previewed_as_it_will_be_saved()
    {
        TestPdf.Write(In("a.pdf"), (200, 200), (300, 100));
        using var session = new EditSession(In("a.pdf"), null, 2, In("work"), (job, _) => Task.FromResult(PageEditor.Write(job)));
        var mark = Mark.Added(new PageRef(0, 1), MarkKind.Rectangle, new NormRect(0.4f, 0.2f, 0.6f, 0.8f)) with { Colour = Red, Width = 6 };
        session.History.Do(session.History.Current.Put(mark).Rotate([1], 1));

        var preview = await session.PreviewAsync(session.History.Current.Pages[1], session.History.Current, TestContext.Current.CancellationToken);

        Assert.NotNull(preview);
        using (var document = PdfDocument.Open(preview.Path))
        {
            Assert.Equal(1, document.PageCount);
            Assert.Equal(new PageSize(300, 100), document.GetPageSize(0)); // unturned: the view turns it
        }
        Assert.True(Reddish(Pixel(preview.Path, 0, 0.41f, 0.5f)));
    }

    [Fact]
    public async Task A_protected_documents_preview_is_protected_too()
    {
        TestPdf.Write(In("a.pdf"), (200, 200));
        var locked = In("locked.pdf");
        Assert.Equal(EditStatus.Ok, PageEditor.Write(new EditJob(In("a.pdf"), null, [], [new PageSlot(0, 0)], locked,
            Security: new SecurityChange(false, "open", "own"))));
        using var session = new EditSession(locked, "open", 1, In("work"), (job, _) => Task.FromResult(PageEditor.Write(job)));
        session.History.Do(session.History.Current.Put(One(MarkKind.Rectangle, new NormRect(0.4f, 0.4f, 0.6f, 0.6f))));

        var preview = await session.PreviewAsync(session.History.Current.Pages[0], session.History.Current, TestContext.Current.CancellationToken);

        Assert.NotNull(preview);
        Assert.NotNull(preview.Password);
        Assert.Throws<PdfOpenException>(() => PdfDocument.Open(preview.Path).Dispose());
        PdfDocument.Open(preview.Path, preview.Password).Dispose();
    }

    /// <summary>Whether anything dark is drawn in an area.</summary>
    private static bool Dark(string path, NormRect area)
    {
        for (float v = area.Top; v <= area.Bottom; v += (area.Bottom - area.Top) / 12)
            for (float u = area.Left; u <= area.Right; u += (area.Right - area.Left) / 60)
                if ((Pixel(path, 0, u, v) >> 8 & 255) < 128) return true;
        return false;
    }
}
