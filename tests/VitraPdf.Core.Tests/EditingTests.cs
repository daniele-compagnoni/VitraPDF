using Xunit;

namespace VitraPdf.Core.Tests;

public sealed class EditingTests
{
    private static string Order(EditState state) => string.Join(' ', state.Pages.Select(p => p.Page));

    [Fact]
    public void Moving_keeps_the_order_of_what_is_moved()
    {
        var state = EditState.Unchanged(5);

        Assert.Equal("1 3 0 2 4", Order(state.Move([1, 3], 0)));
        Assert.Equal("0 2 4 1 3", Order(state.Move([3, 1], 5)));
        Assert.Equal("0 2 1 3 4", Order(state.Move([1], 3)));
        Assert.Same(state, state.Move([1, 2], 3)); // already there
    }

    [Fact]
    public void Deleting_every_page_is_refused()
    {
        var state = EditState.Unchanged(3);

        Assert.Same(state, state.Delete([0, 1, 2]));
        Assert.Equal("0 2", Order(state.Delete([1])));
    }

    [Fact]
    public void Duplicate_turn_and_insert_apply_to_the_chosen_pages()
    {
        var state = EditState.Unchanged(3).Duplicate([1]).Rotate([0], -1).Insert(1, [new PageSlot(1, 0)]);

        Assert.Equal("0 0 1 1 2", Order(state));
        Assert.Equal(3, state.Pages[0].Turn);
        Assert.Equal(1, state.Pages[1].Source);
    }

    [Fact]
    public void Undo_and_redo_walk_the_states_and_know_when_nothing_is_left_to_save()
    {
        var history = new EditHistory(EditState.Unchanged(3));
        Assert.False(history.IsModified);
        Assert.False(history.Do(history.Current.Move([0], 0)));

        history.Do(history.Current.Delete([0]));
        history.Do(history.Current.Rotate([0], 1));
        Assert.True(history.IsModified);

        history.Undo();
        history.Undo();
        Assert.False(history.IsModified);
        Assert.False(history.CanUndo);

        history.Redo();
        history.MarkSaved();
        Assert.False(history.IsModified);
        history.Undo();
        Assert.True(history.IsModified); // the file now has the deletion in it
    }
}
