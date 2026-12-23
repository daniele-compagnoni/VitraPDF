using VitraPdf.Core;
using Xunit;

namespace VitraPdf.Core.Tests;

public class BookmarkNameTests
{
    /// <summary>Lines of text as a page holds them: each character in a box, a line below the one before.</summary>
    private static PageText Page(params string[] lines)
    {
        var chars = new List<int>();
        var boxes = new List<NormRect>();
        for (int row = 0; row < lines.Length; row++)
        {
            float top = 0.1f + row * 0.1f;
            for (int i = 0; i < lines[row].Length; i++)
            {
                chars.Add(lines[row][i]);
                boxes.Add(lines[row][i] == ' ' ? default : new NormRect(0.1f + i * 0.01f, top, 0.1f + (i + 1) * 0.01f, top + 0.05f));
            }
            chars.Add('\n');
            boxes.Add(default);
        }
        return new PageText([.. chars], [.. boxes]);
    }

    private static readonly OutlineEntry[] Outline =
    [
        new("1 Introduction", 0, 0, 0f),
        new("2 Methods", 0, 4, 0.2f),
        new("2.1 Samples", 1, 6, 0.5f),
        new("3 Results", 0, 10, 0f),
    ];

    [Theory]
    [InlineData(0, 0.0, "1 Introduction")]
    [InlineData(5, 0.9, "2 Methods")]
    [InlineData(6, 0.6, "2.1 Samples")]
    [InlineData(6, 0.4, "2 Methods")]
    [InlineData(40, 0.0, "3 Results")]
    public void A_bookmark_takes_the_section_it_is_in(int page, double down, string expected) =>
        Assert.Equal(expected, BookmarkNames.Section(Outline, page, down));

    [Fact]
    public void A_bookmark_just_above_a_heading_belongs_to_it() =>
        Assert.Equal("2.1 Samples", BookmarkNames.Section(Outline, 6, 0.49));

    [Fact]
    public void Before_the_first_heading_there_is_no_section()
    {
        var late = new OutlineEntry[] { new("Chapter", 0, 3, 0f) };
        Assert.Null(BookmarkNames.Section(late, 1, 0.5));
    }

    [Fact]
    public void Without_an_outline_the_first_words_from_the_place_name_it()
    {
        var text = Page("Scenario 1 regular and atomic", "second line here");
        Assert.Equal("Scenario 1 regular and atomic", BookmarkNames.Words(text, 0));
        // Further down, the first line that reaches below it.
        Assert.StartsWith("second line", BookmarkNames.Words(text, 0.2)!);
    }

    [Fact]
    public void Long_lines_are_cut_at_a_word()
    {
        var text = Page("alpha beta gamma delta epsilon zeta eta theta iota kappa lambda");
        var name = BookmarkNames.Words(text, 0)!;
        Assert.EndsWith("…", name);
        Assert.True(name.Length <= BookmarkNames.Longest + 1);
        Assert.DoesNotContain("kapp", name.Replace("kappa", "")); // never a word cut in half
    }

    [Fact]
    public void A_page_of_nothing_much_falls_back_to_its_number()
    {
        Assert.Null(BookmarkNames.Words(Page("- 7 -"), 0));
        Assert.Equal("Page 9", BookmarkNames.Suggest(null, 8, 0, PageText.Empty, "Page 9"));
        Assert.Equal("Page 9", BookmarkNames.Suggest([], 8, 0, null, "Page 9"));
    }

    [Fact]
    public void The_section_wins_over_the_words()
    {
        var name = BookmarkNames.Suggest(Outline, 5, 0.5, Page("Some words"), "Page 6");
        Assert.Equal("2 Methods", name);
    }
}
