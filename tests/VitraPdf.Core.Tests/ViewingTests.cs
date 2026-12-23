using VitraPdf.Core;
using Xunit;

namespace VitraPdf.Core.Tests;

public class ViewingTests
{
    private static readonly DocumentLayout Three = new([new PageSize(600, 750), new PageSize(300, 300), new PageSize(600, 750)]);

    [Fact]
    public void Pages_are_stacked_and_centred()
    {
        Assert.Equal(800 + 2 * DocumentLayout.Margin, Three.Width);
        Assert.Equal(DocumentLayout.Margin, Three[0].X);
        Assert.Equal(DocumentLayout.Margin + 200, Three[1].X);
        Assert.Equal(Three[0].Bottom + DocumentLayout.Gap, Three[1].Y);
        Assert.Equal(Three[2].Bottom + DocumentLayout.Margin, Three.Height);
    }

    [Fact]
    public void The_visible_range_covers_only_overlapping_pages()
    {
        Assert.Equal((0, 0), Three.Visible(0, 100));
        Assert.Equal((0, 1), Three.Visible(900, Three[1].Y + 1));
        Assert.Equal((1, 1), Three.Visible(Three[1].Y, Three[1].Bottom));
        Assert.Equal((2, 2), Three.Visible(Three.Height - 10, Three.Height + 500));
    }

    [Fact]
    public void Small_pages_render_whole_and_huge_ones_in_tiles_that_cover_them()
    {
        Assert.Single(Tiles.For(2400, 3100));

        var tiles = Tiles.For(5000, 7000);
        Assert.Equal(35, tiles.Count);
        Assert.Equal(5000L * 7000, tiles.Sum(t => (long)t.Width * t.Height));
    }

    [Fact]
    public void Zoom_steps_move_one_level_and_stop_at_the_ends()
    {
        Assert.Equal(1.25, Zoom.In(1));
        Assert.Equal(0.75, Zoom.Out(1));
        Assert.Equal(1.5, Zoom.In(1.3));
        Assert.Equal(Zoom.Maximum, Zoom.In(Zoom.Maximum));
        Assert.Equal(Zoom.Minimum, Zoom.Out(Zoom.Minimum));
    }

    [Fact]
    public void A_book_has_its_cover_alone_on_the_right_and_pages_in_pairs()
    {
        var page = new PageSize(600, 750);
        var book = new DocumentLayout([page, page, page, page], LayoutMode.Book);

        Assert.True(book[0].X > book.Width / 2);
        Assert.Equal(book[1].Y, book[2].Y);
        Assert.True(book[1].X + book[1].Width < book.Width / 2);
        Assert.Equal((1, 2), book.Visible(book[1].Y, book[1].Bottom));
        Assert.True(book[3].X < book.Width / 2);
        Assert.Equal(book.Spread(1), book.Spread(2));
    }

    [Fact]
    public void Turning_a_point_and_back_gives_the_same_point()
    {
        for (int quarters = 0; quarters < 4; quarters++)
        {
            var (x, y) = Turn.ToView(0.25f, 0.5f, quarters);
            Assert.Equal((0.25f, 0.5f), Turn.ToPage(x, y, quarters));
        }
        Assert.Equal((0.5f, 0.25f), Turn.ToView(0.25f, 0.5f, 1));
    }

    [Fact]
    public void Back_and_forward_retrace_jumps()
    {
        var history = new History();
        history.Leaving(new Place(0, 0));
        history.Leaving(new Place(5, 0.5));

        Assert.Equal(new Place(5, 0.5), history.Back(new Place(9, 0)));
        Assert.Equal(new Place(0, 0), history.Back(new Place(5, 0.5)));
        Assert.Null(history.Back(new Place(0, 0)));
        Assert.Equal(new Place(5, 0.5), history.Forward(new Place(0, 0)));
    }

    [Fact]
    public void The_cache_drops_what_was_used_longest_ago()
    {
        var cache = new LruCache<string, int>(10, size => size);
        cache.Add("a", 4);
        cache.Add("b", 4);
        Assert.True(cache.TryGet("a", out _));

        cache.Add("c", 4);

        Assert.False(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("a", out _));
        Assert.Equal(8, cache.Bytes);
    }
}

public class PageStepTests
{
    private static readonly PageSize Page = new(600, 750);

    [Fact]
    public void Single_column_steps_one_page_and_stops_at_the_ends()
    {
        var layout = new DocumentLayout([Page, Page, Page]);
        Assert.Equal(1, layout.Step(0, 1));
        Assert.Equal(1, layout.Step(2, -1));
        Assert.Equal(0, layout.Step(0, -1));
        Assert.Equal(2, layout.Step(2, 1));
    }

    [Fact]
    public void Pairs_step_a_whole_row_at_a_time()
    {
        var layout = new DocumentLayout([Page, Page, Page, Page, Page], LayoutMode.TwoPages);
        Assert.Equal(2, layout.Step(1, 1));
        Assert.Equal(0, layout.Step(3, -1));
        Assert.Equal(4, layout.Step(3, 1));
        Assert.Equal(4, layout.Step(4, 1));
    }

    [Fact]
    public void A_book_starts_with_its_cover_alone()
    {
        var layout = new DocumentLayout([Page, Page, Page, Page], LayoutMode.Book);
        Assert.Equal(1, layout.Step(0, 1));
        Assert.Equal(3, layout.Step(2, 1));
        Assert.Equal(0, layout.Step(1, -1));
    }
}
