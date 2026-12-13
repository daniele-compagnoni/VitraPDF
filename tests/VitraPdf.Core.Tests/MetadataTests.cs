using Xunit;

namespace VitraPdf.Core.Tests;

public sealed class MetadataTests
{
    [Theory]
    [InlineData("D:20260314092653+01'00'", "D:20260314092653+01'00'")]
    [InlineData("D:20260314092653Z", "D:20260314092653Z")]
    [InlineData("D:2026", "D:20260101000000Z")]
    [InlineData("D:20260314092653-05'30", "D:20260314092653-05'30'")]
    public void Dates_are_read_however_much_of_them_there_is(string written, string tidy) =>
        Assert.Equal(tidy, PdfDate.Format(PdfDate.Parse(written)!.Value));

    [Theory]
    [InlineData("yesterday")]
    [InlineData("D:20261399")]
    public void What_is_not_a_date_is_not_read_as_one(string written) => Assert.Null(PdfDate.Parse(written));

    [Fact]
    public void Matching_makes_a_packet_that_reads_back_the_same()
    {
        var properties = DocumentProperties.Empty.With("Title", "A <report> & more").With("Author", "Someone")
            .With("Keywords", "one, two").With("CreationDate", "D:20260314092653+01'00'");

        var xml = Xmp.Match(null, properties);

        Assert.Null(Xmp.Problem(xml));
        Assert.Equal("A <report> & more", Xmp.Read(xml)["Title"]);
        Assert.Empty(Xmp.Disagreements(properties with { Xmp = xml }));
        Assert.Equal(["Title"], Xmp.Disagreements(properties.With("Title", "Other") with { Xmp = xml }));
    }

    [Fact]
    public void Matching_keeps_what_it_does_not_know_and_drops_what_was_cleared()
    {
        const string xml = """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:own="urn:own" own:shelf="7">
                <dc:title><rdf:Alt><rdf:li xml:lang="x-default">Old</rdf:li></rdf:Alt></dc:title>
                <own:note>kept</own:note>
              </rdf:Description>
            </rdf:RDF></x:xmpmeta>
            """;
        Assert.Equal("Old", Xmp.Read(xml)["Title"]);

        var changed = Xmp.Match(xml, DocumentProperties.Empty.With("Author", "New"));

        Assert.Contains("kept", changed);
        Assert.Contains("own:shelf=\"7\"", changed);
        Assert.False(Xmp.Read(changed).ContainsKey("Title"));
        Assert.Equal("New", Xmp.Read(changed)["Author"]);
    }

    [Theory]
    [InlineData("<a>")]
    [InlineData("<a/>")]
    [InlineData("<!DOCTYPE a [<!ENTITY b SYSTEM \"file:///c:/windows/win.ini\">]><a>&b;</a>")]
    public void A_bad_packet_is_refused(string xml) => Assert.NotNull(Xmp.Problem(xml));
}
