using System.Text.Json;
using VitraPdf.Core;
using VitraPdf.Pdfium;
using VitraPdf.Qpdf;
using Xunit;

namespace VitraPdf.Engine.Tests;

public sealed class PropertiesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vitrapdf-properties").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string In(string name) => Path.Combine(_folder, name);

    private static DocumentDetails Inspect(string path, string? password = null)
    {
        var output = new MemoryStream();
        var input = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new InspectRequest(path, password)));
        Assert.Equal((int)EditStatus.Ok, EditHost.Inspect(input, output));
        return JsonSerializer.Deserialize<DocumentDetails>(output.ToArray())!;
    }

    private void Write(string source, string output, DocumentProperties? properties = null, SecurityChange? security = null,
        string? password = null) =>
        Assert.Equal(EditStatus.Ok, PageEditor.Write(new EditJob(source, password, [], [new PageSlot(0, 0), new PageSlot(0, 1)],
            output, Properties: properties, Security: security)));

    [Fact]
    public void Properties_survive_a_round_trip()
    {
        TestPdf.WriteText(In("a.pdf"));
        var wanted = DocumentProperties.Empty.With("Title", "Accents: è, ü, 漢字").With("Author", "A. Writer").With("Shelf mark", "7/b");
        wanted = wanted with { Language = "it-IT", PageLayout = "TwoPageLeft", PageMode = "UseOutlines" };
        wanted = wanted with { Xmp = Xmp.Match(null, wanted) };

        Write(In("a.pdf"), In("b.pdf"), wanted);

        var read = Inspect(In("b.pdf")).Properties;
        Assert.Equal(wanted.Info.OrderBy(e => e.Key), read.Info.OrderBy(e => e.Key));
        Assert.Equal((wanted.Language, wanted.PageLayout, wanted.PageMode), (read.Language, read.PageLayout, read.PageMode));
        Assert.Equal("Accents: è, ü, 漢字", Xmp.Read(read.Xmp!)["Title"]);
        Assert.Contains(Inspect(In("b.pdf")).Fonts, f => f is { Name: "Helvetica", Embedded: false });
    }

    [Fact]
    public void Removed_metadata_is_gone_from_the_file()
    {
        TestPdf.WriteText(In("a.pdf"));
        Write(In("a.pdf"), In("b.pdf"), DocumentProperties.Empty.With("Author", "Secretname") with { Xmp = Xmp.Match(null, DocumentProperties.Empty.With("Author", "Secretname")) });

        Write(In("b.pdf"), In("c.pdf"), DocumentProperties.Empty with { RemoveHidden = true });

        Assert.DoesNotContain("Secretname", File.ReadAllText(In("c.pdf")));
        var read = Inspect(In("c.pdf")).Properties;
        Assert.Empty(read.Info);
        Assert.Null(read.Xmp);
    }

    [Fact]
    public void Protection_can_be_added_and_taken_off()
    {
        TestPdf.WriteText(In("a.pdf"));
        Write(In("a.pdf"), In("locked.pdf"), security: new SecurityChange(false, "open", "owner", Print: false, Modify: false, Assemble: false));

        Assert.True(Assert.Throws<PdfOpenException>(() => PdfDocument.Open(In("locked.pdf"))).NeedsPassword);
        using (var asUser = PdfDocument.Open(In("locked.pdf"), "open"))
        {
            Assert.False(asUser.MayPrint);
            Assert.False(asUser.Rights.HasFlag(DocumentRights.Modify));
            Assert.True(asUser.Rights.HasFlag(DocumentRights.Copy));
        }
        var details = Inspect(In("locked.pdf"), "owner");
        Assert.True(details.Encrypted);

        Write(In("locked.pdf"), In("open.pdf"), security: SecurityChange.None, password: "owner");
        using var open = PdfDocument.Open(In("open.pdf"));
        Assert.True(open.MayPrint);
        Assert.False(Inspect(In("open.pdf")).Encrypted);
    }
}
