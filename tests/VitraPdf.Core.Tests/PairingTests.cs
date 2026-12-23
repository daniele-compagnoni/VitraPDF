using VitraPdf.Core;
using Xunit;

namespace VitraPdf.Core.Tests;

public class PairingTests
{
    // Cards 1, 2 and 3 side by side from the top left.
    private static DeskState Three() => DeskState.Empty.Add([new("a.pdf"), new("b.pdf"), new("c.pdf")], 0, 0, columns: 3);

    private static double Step => DeskState.CardWidth + DeskState.Gap;

    [Fact]
    public void A_group_is_over_the_card_under_its_middle()
    {
        var desk = Three();
        Assert.Equal(2, desk.CardUnder([1], Step, 0)?.Id);
        Assert.Equal(3, desk.CardUnder([1], 2 * Step + 30, 20)?.Id);
        Assert.Null(desk.CardUnder([1], 0, 600));
    }

    [Fact]
    public void A_card_is_never_over_itself_or_its_own_group()
    {
        var desk = Three();
        Assert.Null(desk.CardUnder([1], 0, 0));
        Assert.Null(desk.CardUnder([1, 2], Step, 0));
        Assert.Equal(3, desk.CardUnder([1, 2], 2 * Step, 0)?.Id);
    }

    [Fact]
    public void Combining_stacks_the_target_first_or_the_dropped_first()
    {
        var after = Three().Combine([1], 2, droppedFirst: false);
        Assert.Equal(2, after.Cards.Count);
        Assert.Equal(["b.pdf", "a.pdf"], after.Cards[^1].Items.Select(i => i.Path));
        Assert.Equal(Step, after.Cards[^1].X);

        var before = Three().Combine([1], 2, droppedFirst: true);
        Assert.Equal(["a.pdf", "b.pdf"], before.Cards[^1].Items.Select(i => i.Path));
    }

    [Fact]
    public void Dropping_on_a_stack_adds_to_it_and_keeps_its_name()
    {
        var stacked = Three().Combine([2], 1, droppedFirst: false, "Contract");
        var stack = stacked.Cards.Single(c => c.IsStack);
        var more = stacked.Combine([3], stack.Id, droppedFirst: false);
        Assert.Equal(["a.pdf", "b.pdf", "c.pdf"], more.Cards.Single().Items.Select(i => i.Path));
        Assert.Equal("Contract", more.Cards.Single().Name);
    }

    [Fact]
    public void Combining_with_nothing_changes_nothing()
    {
        var desk = Three();
        Assert.Same(desk, desk.Combine([1], 99, false));
        Assert.Same(desk, desk.Combine([1], 1, false));
    }

    [Fact]
    public void Placing_beside_takes_the_first_free_place_to_the_right()
    {
        var desk = Three().Beside([1], 2); // 3 is where it would go
        var moved = desk.Cards.Single(c => c.Id == 1);
        Assert.Equal(3 * Step, moved.X);
        Assert.Equal(0, moved.Y);
        Assert.Equal(3, desk.Cards.Count);
    }

    [Theory]
    [InlineData("Report 2.pdf", "Report 10.pdf", true)]
    [InlineData("Report 10.pdf", "Report 2.pdf", false)]
    [InlineData("part1.pdf", "part2.pdf", true)]
    [InlineData("alpha.pdf", "beta.pdf", false)] // no numbers: the names say nothing
    public void Numbers_in_names_say_which_comes_first(string dropped, string target, bool droppedFirst)
    {
        var desk = DeskState.Empty.Add([new(dropped), new(target)], 0, 0);
        Assert.Equal(droppedFirst, DeskState.DroppedBelongsFirst(desk.Cards[0], desk.Cards[1]));
    }
}
