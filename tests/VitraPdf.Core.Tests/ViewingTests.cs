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
