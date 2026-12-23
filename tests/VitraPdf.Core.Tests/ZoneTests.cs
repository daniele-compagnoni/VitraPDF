using VitraPdf.Core;
using Xunit;

namespace VitraPdf.Core.Tests;

public sealed class ZoneTests
{
    [Fact]
    public void ADrawnRectangleMakesTheZoneThereAndTakesInTheCardsInsideIt()
    {
        var state = Cards(3); // cards at the start, on a row
        var card = state.Cards[0];
        var made = state.PlaceZone(ZoneKind.Split, card.X - 20, card.Y - 60, 500, 400);
        var zone = made.Zone(ZoneKind.Split)!;
        Assert.Equal((card.X - 20, card.Y - 60, 500d), (zone.X, zone.Y, zone.Width));
        Assert.Equal(ZoneKind.Split, made.ZoneOf(made.Cards.First(c => c.Id == card.Id)));
    }

    [Fact]
    public void ADrawnRectangleMovesAZoneThatIsAlreadyThere()
    {
        var state = Cards(1).AddZone(ZoneKind.Merge, 2000, 0).MoveInto(ZoneKind.Merge, [1]);
        var moved = state.PlaceZone(ZoneKind.Merge, 4000, 500, 800, 500);
        Assert.Single(moved.Zones);
        Assert.Equal((4000d, 500d, 800d), (moved.Zone(ZoneKind.Merge)!.X, moved.Zone(ZoneKind.Merge)!.Y, moved.Zone(ZoneKind.Merge)!.Width));
        Assert.Equal(ZoneKind.Merge, moved.ZoneOf(moved.Cards[0])); // its card went with it
    }

    private static DeskState Cards(int count) =>
        DeskState.Empty.Add(Enumerable.Range(1, count).Select(i => new DeskItem($"{i}.pdf")).ToArray(), 0, 0);

    [Fact]
    public void A_card_is_in_a_zone_when_its_centre_is()
    {
        var state = Cards(1).AddZone(ZoneKind.Merge, 1000, 0);
        var zone = state.Zone(ZoneKind.Merge)!;

        Assert.Empty(state.Members(ZoneKind.Merge));
        double edge = zone.X - DeskState.CardWidth / 2;
        var outside = state.Move([1], edge - 1, DeskZone.Header);
        var inside = state.Move([1], edge, DeskZone.Header);
        Assert.Null(outside.ZoneOf(outside.Cards[0]));
        Assert.Equal(ZoneKind.Merge, inside.ZoneOf(inside.Cards[0]));
        Assert.Null(inside.HideZone(ZoneKind.Merge).ZoneOf(inside.Cards[0]));
    }

    [Fact]
    public void Cards_moved_into_a_zone_keep_their_order_and_the_zone_grows()
    {
        var state = Cards(5).AddZone(ZoneKind.Merge, 2000, 0).MoveInto(ZoneKind.Merge, [2, 1]);
        state = state.MoveInto(ZoneKind.Merge, [5, 4, 3]);

        Assert.Equal([1, 2, 3, 4, 5], state.Members(ZoneKind.Merge).Select(c => c.Id));
        Assert.True(state.Zone(ZoneKind.Merge)!.Height > DeskZone.SmallestHeight); // two rows
        Assert.Equal([3, 1, 2, 5, 4], state.Lay(ZoneKind.Merge, [3, 1, 2, 5, 4]).Members(ZoneKind.Merge).Select(c => c.Id));
    }

    [Fact]
    public void Inputs_can_be_put_in_another_order()
    {
        var state = Cards(3).AddZone(ZoneKind.Merge, 2000, 0).Stack([2, 3], "s").MoveInto(ZoneKind.Merge, [1, 4]);
        var order = new (int, int)[] { (4, 1), (1, 0), (4, 0) };

        var next = state.Reorder(ZoneKind.Merge, order);

        Assert.Equal([4, 1], next.Members(ZoneKind.Merge).Select(c => c.Id));
        Assert.Equal(["3.pdf", "2.pdf"], next.Members(ZoneKind.Merge)[0].Items.Select(i => i.Path));
        Assert.Same(state, state.Reorder(ZoneKind.Merge, [(1, 0)])); // not the whole of it
    }

    [Fact]
    public void A_row_passes_a_whole_stack_and_moves_singly_within_its_own()
    {
        (int, int)[] rows = [(1, 0), (2, 0), (2, 1), (3, 0)];

        Assert.Equal([(1, 0), (3, 0), (2, 0), (2, 1)], DeskState.MoveRow(rows, 3, 2)); // up past the stack
        Assert.Equal([(2, 0), (2, 1), (1, 0), (3, 0)], DeskState.MoveRow(rows, 0, 1)); // down past it
        Assert.Equal([(1, 0), (2, 1), (2, 0), (3, 0)], DeskState.MoveRow(rows, 2, 1)); // within it
        Assert.Equal([(2, 0), (2, 1), (1, 0), (3, 0)], DeskState.MoveRow(rows, 1, 0)); // the stack leaves together
    }

    [Fact]
    public void A_zone_moves_with_what_is_in_it()
    {
        var state = Cards(2).AddZone(ZoneKind.Split, 2000, 0).MoveInto(ZoneKind.Split, [1]);
        var moved = state.MoveZone(ZoneKind.Split, 100, 50);

        Assert.Equal(2100, moved.Zone(ZoneKind.Split)!.X);
        Assert.Equal(state.Cards.Single(c => c.Id == 1).X + 100, moved.Cards.Single(c => c.Id == 1).X);
        Assert.Equal(state.Cards.Single(c => c.Id == 2).X, moved.Cards.Single(c => c.Id == 2).X);
    }

    [Fact]
    public void A_collapsed_zone_holds_its_cards_and_takes_no_others()
    {
        var state = Cards(2).AddZone(ZoneKind.Merge, 2000, 0).MoveInto(ZoneKind.Merge, [1]).CollapseZone(ZoneKind.Merge, true);

        Assert.True(state.IsTucked(1));
        Assert.Equal([1], state.Members(ZoneKind.Merge).Select(c => c.Id));
        var card = state.Cards.Single(c => c.Id == 1);
        var other = state.Move([2], card.X - state.Cards.Single(c => c.Id == 2).X, card.Y - state.Cards.Single(c => c.Id == 2).Y);
        Assert.Equal([1], other.Members(ZoneKind.Merge).Select(c => c.Id)); // dropped below the header
        Assert.False(state.CollapseZone(ZoneKind.Merge, false).IsTucked(1));
    }

    [Fact]
    public void A_new_place_beside_a_zone_is_free_and_outside_it()
    {
        var state = Cards(1).AddZone(ZoneKind.Merge, 2000, 0);
        var (x, y) = state.Beside(ZoneKind.Merge);
        var added = state.Add([new DeskItem("r.pdf")], x, y);
        var (nextX, nextY) = added.Beside(ZoneKind.Merge);

        Assert.Null(added.ZoneOf(added.Cards[^1]));
        Assert.True(nextX != x || nextY != y);
    }

    [Fact]
    public void Zones_are_kept_with_the_desk_and_old_desks_still_open()
    {
        var state = Cards(1).AddZone(ZoneKind.OutTray, 10, 20)
            .ChangeZone(ZoneKind.OutTray, z => z with { Folder = @"D:\out", Merge = new MergeOptions(true) });
        var back = DeskState.FromJson(state.ToJson());

        Assert.Equal(@"D:\out", back.Zone(ZoneKind.OutTray)!.Folder);
        Assert.True(back.Zone(ZoneKind.OutTray)!.Merge!.Interleave);
        Assert.Empty(DeskState.FromJson("""{"Cards":[{"Id":1,"X":0,"Y":0,"Items":[{"Path":"a.pdf","Page":-1}]}]}""").Zones);
    }

    [Fact]
    public void A_recipe_sets_up_whatever_is_in_the_zone()
    {
        var state = Cards(2).AddZone(ZoneKind.Merge, 2000, 0).MoveInto(ZoneKind.Merge, [1, 2]);
        var recipe = Recipe.FromJson(state.ChangeItem(1, 0, i => i with { Range = "odd", Turn = 1 })
            .ChangeZone(ZoneKind.Merge, z => z with { Merge = new MergeOptions(true) }).RecipeOf(ZoneKind.Merge).ToJson())!;

        var other = state.Apply(ZoneKind.Merge, recipe);

        Assert.True(other.Zone(ZoneKind.Merge)!.Merge!.Interleave);
        Assert.Equal([("odd", 1), ("", 0)], other.Members(ZoneKind.Merge).Select(c => (c.Items[0].Range, c.Items[0].Turn)));
    }

    [Theory]
    [InlineData("", "1,2,3,4,5,6,7,8")]
    [InlineData("1-3, 7", "1,2,3,7")]
    [InlineData("6-end", "6,7,8")]
    [InlineData("odd", "1,3,5,7")]
    [InlineData("even, reverse", "8,6,4,2")]
    [InlineData("reverse", "8,7,6,5,4,3,2,1")]
    [InlineData("3-1, 1", "3,2,1,1")]
    public void Page_ranges_are_read(string text, string expected)
    {
        Assert.True(PageRange.TryParse(text, 8, out var pages, out _));
        Assert.Equal(expected, string.Join(',', pages.Select(p => p + 1)));
    }

    [Theory]
    [InlineData("9", "9")]
    [InlineData("0", "0")]
    [InlineData("1-", "1-")]
    [InlineData("2, pages", "pages")]
    public void A_wrong_range_says_which_part_is_wrong(string text, string part)
    {
        Assert.False(PageRange.TryParse(text, 8, out _, out var wrong));
        Assert.Equal(part, wrong);
    }

    [Fact]
    public void Merging_takes_inputs_in_turn_when_interleaving()
    {
        IReadOnlyList<int> fronts = [0, 1, 2], backs = [1, 0];
        var slots = Plan.Merge([(fronts, 0), (backs, 2)], interleave: true);

        Assert.Equal([(1, 0, 0), (2, 1, 2), (1, 1, 0), (2, 0, 2), (1, 2, 0)], slots.Select(s => (s.Source, s.Page, s.Turn)));
    }

    [Fact]
    public void Splits_are_planned()
    {
        Assert.Equal([2, 2, 1], Plan.Every(5, 2).Select(p => p.Count));
        Assert.Equal([3, 2], Plan.OddAndEven(5).Select(p => p.Count));
        Assert.True(Plan.TryRanges("1-2, 3-end", 5, out var parts, out _));
        Assert.Equal([2, 3], parts.Select(p => p.Count));
        Assert.True(Plan.TryRanges("1, 3; 2, 4-5", 5, out parts, out _));
        Assert.Equal([2, 3], parts.Select(p => p.Count));
        Assert.False(Plan.TryRanges("1, 6", 5, out _, out var wrong));
        Assert.Equal("6", wrong);

        var cut = Plan.AtBookmarks([new("One", 0, 0, 1), new("Inner", 1, 0, 2), new("Two", 0, 0, 3)], 5);
        Assert.Equal([("", 1), ("One", 2), ("Two", 2)], cut.Select(p => (p.Title, p.Pages.Count)));
    }

    [Theory]
    [InlineData(3, "3,3,3,1")]
    [InlineData(100, "10")]
    [InlineData(1, "1,1,1,1,1,1,1,1,1,1")]
    [InlineData(0, "1,1,1,1,1,1,1,1,1,1")]
    public async Task A_split_by_size_makes_the_largest_parts_that_fit(int pagesThatFit, string expected)
    {
        var parts = await Plan.BySizeAsync(10, pagesThatFit * 100, (_, length) => Task.FromResult(length * 100L));

        Assert.Equal(expected, string.Join(',', parts.Select(p => p.Count)));
        Assert.Equal(Enumerable.Range(0, 10), parts.SelectMany(p => p));
    }

    [Theory]
    [InlineData("{first} merged", "Tax merged")]
    [InlineData("{date} - {count}", "2026-03-04 - 2")]
    [InlineData("a/b:c.pdf", "a-b-c")]
    [InlineData("CON", "_CON")]
    [InlineData("  ...  ", "Tax")]
    public void Names_come_from_a_pattern_and_are_safe(string pattern, string expected) =>
        Assert.Equal(expected, OutputName.Make(pattern, "Tax", new DateOnly(2026, 3, 4), 2));

    [Fact]
    public void A_taken_name_gets_a_number()
    {
        var taken = new HashSet<string> { Path.Combine("f", "a.pdf"), Path.Combine("f", "a (2).pdf") };

        Assert.Equal(Path.Combine("f", "a (3).pdf"), OutputName.Free("f", "a", taken.Contains));
    }
}
