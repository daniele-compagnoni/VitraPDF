using VitraPdf.Core;
using Xunit;

namespace VitraPdf.Core.Tests;

public class DeskTests
{
    private static DeskState Three() =>
        DeskState.Empty.Add([new("a.pdf"), new("b.pdf"), new("c.pdf")], 0, 0);

    [Fact]
    public void New_cards_go_in_rows_with_their_own_numbers()
    {
        var desk = DeskState.Empty.Add([new("a.pdf"), new("b.pdf"), new("c.pdf")], 10, 20, columns: 2);

        Assert.Equal([1, 2, 3], desk.Cards.Select(c => c.Id));
        Assert.Equal((10, 20), (desk.Cards[0].X, desk.Cards[0].Y));
        Assert.Equal(10 + DeskState.CardWidth + DeskState.Gap, desk.Cards[1].X);
        Assert.Equal((10, 20 + DeskState.CardHeight + DeskState.Gap), (desk.Cards[2].X, desk.Cards[2].Y));
    }

    [Fact]
    public void Moved_cards_end_up_on_top()
    {
        var desk = Three().Move([1], 5, 7);

        Assert.Equal([2, 3, 1], desk.Cards.Select(c => c.Id));
        Assert.Equal((5, 7), (desk.Cards[^1].X, desk.Cards[^1].Y));
    }

    [Fact]
    public void A_stack_holds_its_members_in_reading_order_and_gives_them_back()
    {
        var desk = Three().Move([1], 1000, 0); // a is now the rightmost
        var stacked = desk.Stack([1, 2, 3], "Taxes");

        var stack = Assert.Single(stacked.Cards);
        Assert.True(stack.IsStack);
        Assert.Equal("Taxes", stack.Name);
        Assert.Equal(["b.pdf", "c.pdf", "a.pdf"], stack.Items.Select(i => i.Path));

        var apart = stacked.Unstack([stack.Id]);
        Assert.Equal(3, apart.Cards.Count);
        Assert.All(apart.Cards, c => Assert.False(c.IsStack));
    }

    [Fact]
    public void Align_and_arrange_move_only_what_was_chosen()
    {
        var desk = Three().Move([2], 0, 40);

        Assert.All(desk.Align([1, 2], DeskEdge.Top).Cards.Where(c => c.Id < 3), c => Assert.Equal(0, c.Y));

        var tidy = desk.Arrange([], columns: 1);
        Assert.Equal([0, 0, 0], tidy.Cards.OrderBy(c => c.Id).Select(c => c.X));
        Assert.Equal(3, tidy.Cards.Select(c => c.Y).Distinct().Count());
    }

    [Fact]
    public void Spreading_a_document_adds_a_card_for_each_page()
    {
        var desk = DeskState.Empty.Add([new("a.pdf")], 0, 0).Spread(1, 3);

        Assert.Equal([-1, 0, 1, 2], desk.Cards.Select(c => c.Items[0].Page));
        Assert.Same(desk, desk.Spread(2, 3)); // a page cannot be spread
        Assert.Same(desk, desk.Spread(1, DeskState.MostSpread + 1));
    }

    [Fact]
    public void A_change_that_does_nothing_is_not_remembered()
    {
        var history = new DeskHistory(Three());

        Assert.False(history.Do(history.Current.Move([1], 0, 0)));
        Assert.False(history.Do(history.Current.Remove([99])));
        Assert.False(history.Do(history.Current.Align([1], DeskEdge.Left)));
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void Undo_and_redo_walk_through_the_changes()
    {
        var history = new DeskHistory(DeskState.Empty);
        history.Do(Three());
        history.Do(history.Current.Remove([2]));

        Assert.True(history.Undo());
        Assert.Equal(3, history.Current.Cards.Count);
        Assert.True(history.Redo());
        Assert.Equal(2, history.Current.Cards.Count);
        Assert.False(history.Redo());
    }

    [Fact]
    public void A_desk_survives_being_written_and_read()
    {
        var desk = Three().Stack([1, 2], "Pair").Add([new("d.pdf", 4)], 500, 0);

        var read = DeskState.FromJson(desk.ToJson());

        Assert.Equal(desk.ToJson(), read.ToJson());
        Assert.Equal(4, read.Cards[^1].Items[0].Page);
        Assert.Empty(DeskState.FromJson("not json").Cards);
    }
}
