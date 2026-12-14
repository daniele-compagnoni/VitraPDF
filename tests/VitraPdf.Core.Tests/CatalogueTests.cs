using VitraPdf.Core;
using Xunit;

namespace VitraPdf.Core.Tests;

public sealed class CatalogueTests
{
    [Fact]
    public void Typed_words_become_a_phrase_first_and_then_loose_words()
    {
        Assert.Equal(["\"annual tax return\"*", "\"annual\" AND \"tax\" AND \"return\"*"], SearchText.Queries(" annual  tax return "));
        Assert.Equal(["\"tax return\" AND \"2025\"*"], SearchText.Queries("\"tax return\" 2025"));
        Assert.Equal(["\"invoice\"*"], SearchText.Queries("invoice"));
        Assert.Empty(SearchText.Queries(" - \"\" "));
    }

    [Fact]
    public void Page_words_are_joined_across_lines_and_ligatures_spelled_out()
    {
        int[] codes = [.. "of\u0002\r\nfice  \uFB01les\r\nhere".Select(c => (int)c)];

        Assert.Equal("office files here", PageWords.Clean(codes));
    }

    [Fact]
    public void Texts_that_differ_a_little_look_alike_and_others_do_not()
    {
        var random = new Random(1);
        string Text() => string.Join(' ', Enumerable.Range(0, 600).Select(_ => "w" + random.Next(5000)));
        var one = Text();
        var other = Text();

        int Apart(string a, string b) => System.Numerics.BitOperations.PopCount((ulong)(PageWords.Likeness([a]) ^ PageWords.Likeness([b])));

        Assert.InRange(Apart(one, one + " extra"), 0, 3);
        Assert.InRange(Apart(one, other), 12, 64);
        Assert.Equal(0, PageWords.Likeness(["too short to tell"]));
    }

    [Fact]
    public void A_smart_collection_keeps_its_query()
    {
        var query = new LibraryQuery("tax", "money", ReadingStatus.ToRead, Favourite: true);

        Assert.Equal(query, LibraryQuery.FromJson(query.ToJson()));
        Assert.Equal(LibraryQuery.All, LibraryQuery.FromJson("not json"));
    }

    private static NameParts Parts(string path, string title = "", string author = "", int year = 0) =>
        new(path, title, author, "", year, 3);

    [Theory]
    [InlineData("{author} - {title} ({year})", "Ada", "Notes", 1843, @"C:\d\Ada - Notes (1843).pdf")]
    [InlineData("{author} - {title} ({year})", "", "Notes", 0, @"C:\d\Notes.pdf")]
    [InlineData("{author} - {title} ({year})", "", "", 0, @"C:\d\old.pdf")]
    [InlineData("{title}", "", "A/B: what? \"C\"", 0, @"C:\d\A-B - what- 'C'.pdf")]
    [InlineData("{year}/{title}", "", "Notes", 2025, @"C:\d\2025\Notes.pdf")]
    [InlineData("../{title}", "", "Notes", 0, @"C:\d\Notes.pdf")]
    [InlineData("{title}", "", "CON", 0, @"C:\d\_CON.pdf")]
    public void A_pattern_makes_a_safe_name_and_drops_what_is_missing(string pattern, string author, string title, int year, string expected)
    {
        Assert.Equal(expected, RenamePattern.Target(pattern, Parts(@"C:\d\old.pdf", title, author, year)));
    }

    [Fact]
    public void A_plan_never_gives_two_files_one_name()
    {
        var plan = RenamePattern.Plan("{title}", [Parts(@"C:\d\a.pdf", "Report"), Parts(@"C:\d\b.pdf", "Report"), Parts(@"C:\d\report.pdf", "Report")],
            path => path.EndsWith(@"\Report.pdf", StringComparison.OrdinalIgnoreCase));

        Assert.Equal([@"C:\d\Report (2).pdf", @"C:\d\Report (3).pdf", @"C:\d\Report.pdf"], plan.Select(r => r.To));
    }

    [Fact]
    public void Matching_prefers_the_start_of_words_and_ignores_accents()
    {
        Assert.True(Matching.Score("desk", "Desk") > Matching.Score("desk", "Add to Desk"));
        Assert.True(Matching.Score("add des", "Add to Desk") > 0);
        Assert.NotNull(Matching.Score("fsc", "Full screen"));
        Assert.Null(Matching.Score("xyz", "Full screen"));
        Assert.True(Matching.Contains("Résumé 2025", "resume"));
    }
}
