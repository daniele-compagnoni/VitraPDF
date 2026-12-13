using Xunit;

namespace VitraPdf.Core.Tests;

public sealed class StructureTests
{
    private static readonly IReadOnlyList<OutlineItem> Outline =
    [
        new("A", 0, 0, 0), new("A1", 1, 0, 1), new("B", 0, 0, 2), new("B1", 1, 0, 3),
    ];

    private static string Show(IReadOnlyList<OutlineItem> items) => string.Join(' ', items.Select(i => new string('-', i.Depth) + i.Title));

    [Fact]
    public void Entries_move_with_what_is_under_them()
    {
        Assert.Equal("B -B1 A -A1", Show(OutlineEdit.Move(Outline, 2, -1)));
        Assert.Equal("B -B1 A -A1", Show(OutlineEdit.Move(Outline, 0, 1)));
        Assert.Same(Outline, OutlineEdit.Move(Outline, 1, 1)); // no sibling below
        Assert.Equal("A -A1 -B --B1", Show(OutlineEdit.Nest(Outline, 2, 1)));
        Assert.Same(Outline, OutlineEdit.Nest(Outline, 1, 1)); // already the first child
        Assert.Equal("A A1 B -B1", Show(OutlineEdit.Nest(Outline, 1, -1)));
        Assert.Equal("B -B1", Show(OutlineEdit.Delete(Outline, 0)));
        Assert.Equal("A -A1 new B -B1", Show(OutlineEdit.Add(Outline, 0, new OutlineItem("new", 0, 0, 0))));
    }

    [Theory]
    [InlineData(0, "i")]
    [InlineData(3, "iv")]
    [InlineData(4, "1")]
    [InlineData(6, "3")]
    [InlineData(7, "App-Z")]
    [InlineData(8, "App-AA")]
    public void Page_labels_count_in_their_style(int position, string expected) => Assert.Equal(expected,
        LabelRange.Label([new(0, "r"), new(4, "D"), new(7, "A", "App-", 26)], position));
}
