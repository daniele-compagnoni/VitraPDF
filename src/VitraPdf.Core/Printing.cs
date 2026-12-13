namespace VitraPdf.Core;

public enum PrintScale
{
    /// <summary>As large as fits the printable part of the paper.</summary>
    Fit,
    /// <summary>The page's own size, centred on the paper; anything beyond the edges is lost.</summary>
    ActualSize,
}

/// <summary>A sheet as the printer describes it, in its own dots.</summary>
/// <param name="Width">The whole sheet.</param>
/// <param name="Left">How far in from the edge the printer can start drawing.</param>
/// <param name="PrintableWidth">The part it can draw on.</param>
public readonly record struct Sheet(int Width, int Height, int Left, int Top, int PrintableWidth, int PrintableHeight, int DpiX, int DpiY);

/// <summary>Where a page goes, in printer dots from the corner of the printable part.</summary>
/// <param name="Turn">1 when the page is turned a quarter to match the paper.</param>
public readonly record struct Placement(int X, int Y, int Width, int Height, int Turn);

public static class Printing
{
    /// <summary>
    /// Reads "1-3, 5, 8-" into page numbers counted from zero, in the order written.
    /// </summary>
    /// <returns>Null when it cannot be read or names a page the document does not have.</returns>
    public static IReadOnlyList<int>? Pages(string text, int count)
    {
        var pages = new List<int>();
        foreach (var part in text.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var ends = part.Split(['-', '–'], StringSplitOptions.TrimEntries);
            if (ends.Length > 2) return null;

            // An end left out means the start or the end of the document.
            if (ends.Length == 2 && ends[0].Length == 0 && ends[1].Length == 0) return null;
            if (Read(ends[0], 1) is not { } first) return null;
            if (Read(ends[^1], count) is not { } last) return null;
            if (first < 1 || last > count || first > last || pages.Count + (last - first) >= 100_000) return null;
            for (int page = first; page <= last; page++) pages.Add(page - 1);
        }
        return pages.Count > 0 ? pages : null;

        static int? Read(string number, int empty) =>
            number.Length == 0 ? empty
            : int.TryParse(number, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value
            : null;
    }

    /// <summary>Puts a page, sized in points, in the middle of a sheet, turned if that suits the paper better.</summary>
    public static Placement Place(PageSize page, Sheet sheet, PrintScale scale)
    {
        int turn = page.Width > page.Height != sheet.Width > sheet.Height && page.Width != page.Height ? 1 : 0;
        var shown = page.Turned(turn);
        double width = shown.Width / 72 * sheet.DpiX, height = shown.Height / 72 * sheet.DpiY;

        if (scale == PrintScale.Fit)
        {
            double factor = Math.Min(sheet.PrintableWidth / width, sheet.PrintableHeight / height);
            width *= factor;
            height *= factor;
            return new Placement(Middle(sheet.PrintableWidth, width), Middle(sheet.PrintableHeight, height), Round(width), Round(height), turn);
        }

        // Centred on the sheet itself, not on the printable part, which need not be in its middle.
        return new Placement(Middle(sheet.Width, width) - sheet.Left, Middle(sheet.Height, height) - sheet.Top, Round(width), Round(height), turn);

        static int Middle(double room, double size) => Round((room - size) / 2);
        static int Round(double value) => (int)Math.Round(value);
    }
}
