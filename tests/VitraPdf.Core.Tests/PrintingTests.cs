using VitraPdf.Core;
using Xunit;

namespace VitraPdf.Core.Tests;

public class PrintingTests
{
    [Theory]
    [InlineData("1", new[] { 0 })]
    [InlineData("2-4, 7", new[] { 1, 2, 3, 6 })]
    [InlineData("8-", new[] { 7, 8, 9 })]
    [InlineData("-2;9", new[] { 0, 1, 8 })]
    [InlineData("3,1", new[] { 2, 0 })]
    public void Page_ranges_are_read_in_the_order_written(string text, int[] expected) =>
        Assert.Equal(expected, Printing.Pages(text, 10));

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("11")]
    [InlineData("4-2")]
    [InlineData("-")]
    [InlineData("1-2-3")]
    [InlineData("two")]
    [InlineData("+3")]
    public void Ranges_that_make_no_sense_are_refused(string text) => Assert.Null(Printing.Pages(text, 10));

    // A4 at 600 dots per inch, with a 100-dot edge the printer cannot reach.
    private static readonly Sheet A4 = new(4961, 7016, 100, 100, 4761, 6816, 600, 600);

    [Fact]
    public void A_fitted_page_fills_the_printable_width_and_is_centred()
    {
        var placed = Printing.Place(new PageSize(595, 842), A4, PrintScale.Fit);

        Assert.Equal((0, 4761, 0), (placed.X, placed.Width, placed.Turn));
        Assert.Equal((6816 - placed.Height) / 2.0, placed.Y, 1.0);
    }

    [Fact]
    public void A_wide_page_is_turned_to_suit_upright_paper()
    {
        var placed = Printing.Place(new PageSize(842, 595), A4, PrintScale.Fit);

        Assert.Equal(1, placed.Turn);
        Assert.True(placed.Height > placed.Width);
    }

    [Fact]
    public void Actual_size_is_centred_on_the_sheet()
    {
        var placed = Printing.Place(new PageSize(72, 144), A4, PrintScale.ActualSize);

        Assert.Equal((600, 1200), (placed.Width, placed.Height));
        Assert.Equal((4961 - 600) / 2.0 - 100, placed.X, 1.0);
        Assert.Equal((7016 - 1200) / 2.0 - 100, placed.Y, 1.0);
    }
}
