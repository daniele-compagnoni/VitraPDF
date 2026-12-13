using VitraPdf.Core;
using VitraPdf.Pdfium;
using VitraPdf.Qpdf;
using Xunit;

namespace VitraPdf.Engine.Tests;

public sealed class AssemblyTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-assemble").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string In(string name) => Path.Combine(_folder, name);

    private static string TextOf(PdfDocument document, int page) => string.Concat(document.GetText(page).Chars.Select(char.ConvertFromUtf32));

    private EditStatus Merge(string output, OutlineMode outline, IReadOnlyList<PageSlot> slots, params string[] inputs) =>
        PageEditor.Write(new EditJob("", null, inputs.Select(i => new SourceFile(In(i))).ToArray(), slots, In(output),
            Assemble: new AssembleOptions(outline, inputs.Select(Path.GetFileNameWithoutExtension).ToArray()!)));

    [Fact]
    public void A_merge_keeps_links_and_puts_each_files_bookmarks_under_its_name()
    {
        TestPdf.WriteText(In("a.pdf"));
        TestPdf.WriteText(In("b.pdf"));

        var status = Merge("out.pdf", OutlineMode.PerFile, Plan.Merge([([0, 1], 0), ([0, 1], 0)], false), "a.pdf", "b.pdf");

        Assert.Equal(EditStatus.Ok, status);
        using var document = PdfDocument.Open(In("out.pdf"));
        Assert.Equal(4, document.PageCount);
        Assert.Equal([("a", 0, 0), ("One", 0, 1), ("Two", 1, 2), ("b", 2, 0), ("One", 2, 1), ("Two", 3, 2)],
            document.GetOutline().Select(e => (e.Title, e.Page, e.Depth)));
        Assert.Equal(3, document.GetLinks(2).First(l => l.Uri is null).Page);
    }

    [Fact]
    public void A_bookmark_of_a_page_left_out_goes_unless_one_under_it_stays()
    {
        TestPdf.WriteText(In("a.pdf"));

        Assert.Equal(EditStatus.Ok, Merge("second.pdf", OutlineMode.Keep, [new PageSlot(1, 1)], "a.pdf"));
        Assert.Equal(EditStatus.Ok, Merge("first.pdf", OutlineMode.Keep, [new PageSlot(1, 0)], "a.pdf"));

        using var second = PdfDocument.Open(In("second.pdf"));
        Assert.Equal([("One", -1), ("Two", 0)], second.GetOutline().Select(e => (e.Title, e.Page)));
        using var first = PdfDocument.Open(In("first.pdf"));
        Assert.Equal(["One"], first.GetOutline().Select(e => e.Title));
        Assert.DoesNotContain("Second page", File.ReadAllText(In("first.pdf")));
    }

    [Fact]
    public void Pages_can_be_interleaved_and_turned()
    {
        TestPdf.Write(In("front.pdf"), (200, 300), (200, 300));
        TestPdf.Write(In("back.pdf"), (500, 100), (600, 100));

        var slots = Plan.Merge([([0, 1], 0), ([1, 0], 1)], true);
        Assert.Equal(EditStatus.Ok, Merge("out.pdf", OutlineMode.None, slots, "front.pdf", "back.pdf"));

        using var document = PdfDocument.Open(In("out.pdf"));
        var sizes = Enumerable.Range(0, document.PageCount).Select(document.GetPageSize).Select(s => ((int)s.Width, (int)s.Height));
        Assert.Equal([(200, 300), (100, 600), (200, 300), (100, 500)], sizes);
    }

    [Fact]
    public void Two_forms_with_a_field_of_the_same_name_stay_apart()
    {
        TestPdf.WriteForm(In("a.pdf"));
        TestPdf.WriteForm(In("b.pdf"));

        Assert.Equal(EditStatus.Ok, Merge("out.pdf", OutlineMode.None, [new PageSlot(1, 0), new PageSlot(2, 0)], "a.pdf", "b.pdf"));

        var written = File.ReadAllText(In("out.pdf"));
        Assert.Contains("(name_2)", written);
        Assert.Contains("/AcroForm", written);
    }

    [Fact]
    public void Restrictions_of_a_source_are_kept()
    {
        TestPdf.Write(In("plain.pdf"), (200, 200));
        var restrict = new SecurityChange(false, "", "owner", Copy: false);
        Assert.Equal(EditStatus.Ok, PageEditor.Write(new EditJob(In("plain.pdf"), null, [], [new PageSlot(0, 0)], In("locked.pdf"), Security: restrict)));

        Assert.Equal(EditStatus.Ok, Merge("out.pdf", OutlineMode.None, [new PageSlot(1, 0), new PageSlot(2, 0)], "plain.pdf", "locked.pdf"));

        using var document = PdfDocument.Open(In("out.pdf"));
        Assert.False(document.Rights.HasFlag(DocumentRights.Copy));
        Assert.True(document.MayPrint);
    }

    [Fact]
    public void A_damaged_input_is_reported_and_used_only_when_allowed()
    {
        TestPdf.Write(In("a.pdf"), (200, 200));
        var broken = File.ReadAllText(In("a.pdf"));
        File.WriteAllText(In("a.pdf"), broken[..(broken.IndexOf("startxref", StringComparison.Ordinal) + 10)] + "7\n%%EOF\n"); // the wrong place
        var job = new EditJob("", null, [new SourceFile(In("a.pdf"))], [new PageSlot(1, 0)], In("out.pdf"),
            Assemble: new AssembleOptions(OutlineMode.None, ["a"]));

        Assert.Equal(EditStatus.Damaged, PageEditor.Write(job));
        Assert.False(File.Exists(In("out.pdf")));
        Assert.Equal(EditStatus.Ok, PageEditor.Write(job with { AllowDamaged = true }));
    }

    [Fact]
    public void A_locked_input_asks_for_its_password()
    {
        TestPdf.Write(In("plain.pdf"), (200, 200));
        Assert.Equal(EditStatus.Ok, PageEditor.Write(new EditJob(In("plain.pdf"), null, [], [new PageSlot(0, 0)], In("locked.pdf"),
            Security: new SecurityChange(false, "secret", "secret"))));

        Assert.Equal(EditStatus.NeedsPassword, Merge("out.pdf", OutlineMode.None, [new PageSlot(1, 0)], "locked.pdf"));
    }

    [Fact]
    public void Twenty_files_of_a_thousand_pages_merge_well_within_the_target()
    {
        var pages = Enumerable.Repeat((200, 200), 50).ToArray();
        var names = Enumerable.Range(1, 20).Select(i => $"{i}.pdf").ToArray();
        foreach (var name in names) TestPdf.Write(In(name), pages);
        var slots = Plan.Merge(names.Select(_ => ((IReadOnlyList<int>)Enumerable.Range(0, 50).ToArray(), 0)).ToArray(), false);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(EditStatus.Ok, Merge("out.pdf", OutlineMode.PerFile, slots, names));

        TestContext.Current.TestOutputHelper?.WriteLine($"1000 pages in {clock.Elapsed.TotalSeconds:F2} s");
        Assert.True(clock.Elapsed.TotalSeconds < 3, $"took {clock.Elapsed.TotalSeconds:F2} s");
    }
}
