namespace VitraPdf.Core;

/// <summary>Where on a page a line of text goes, as the page is shown.</summary>
public enum Corner { TopLeft, TopCentre, TopRight, BottomLeft, BottomCentre, BottomRight }

/// <summary>A header, footer or page number. {page} and {pages} in the text are filled in on each page.</summary>
public sealed record PageLine(string Text, Corner At);

/// <summary>Words drawn large and faint across the middle of every page.</summary>
public sealed record Watermark(string Text, float Opacity = 0.2f, bool Diagonal = true);

/// <summary>What is cut off each side of a page, as a share of its width or height as it is shown.</summary>
/// <param name="Pages">The pages to crop, by position, or all of them when null.</param>
public sealed record Crop(float Left, float Top, float Right, float Bottom, IReadOnlyList<int>? Pages = null)
{
    public bool IsUsable => Left >= 0 && Top >= 0 && Right >= 0 && Bottom >= 0 && Left + Right < 0.99f && Top + Bottom < 0.99f;
}

public enum Compression
{
    /// <summary>Packs the file better. Nothing looks different.</summary>
    Lossless,
    /// <summary>Also saves pictures again at a resolution good for reading and ordinary printing.</summary>
    Balanced,
    /// <summary>Also saves pictures again at a resolution good for reading on a screen.</summary>
    Small,
}

/// <summary>What is done to a document's pages as a copy of it is written.</summary>
/// <param name="FirstNumber">What {page} says on the first page.</param>
/// <param name="SkipFirst">Leave the lines off the first page, as for a cover.</param>
public sealed record Finish(IReadOnlyList<PageLine>? Lines = null, int FirstNumber = 1, bool SkipFirst = false,
    Watermark? Watermark = null, Crop? Crop = null, Compression? Compress = null)
{
    public const float LineSize = 10;
    public const float LineMargin = 28;

    public static string Fill(string text, int page, int pages) =>
        text.Replace("{page}", page.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{pages}", pages.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
}

/// <summary>A picture out of a PDF, to be made smaller.</summary>
/// <param name="Data">A whole JPEG file, or bare pixels, top row first, <paramref name="Channels"/> bytes each.</param>
public sealed record PictureData(byte[] Data, bool IsJpeg, int Width, int Height, int Channels);

/// <summary>A JPEG made from a picture.</summary>
public sealed record ShrunkPicture(byte[] Jpeg, int Width, int Height, int Channels);

/// <summary>Saves pictures again as smaller JPEGs. The app does it with Windows' own codecs.</summary>
public interface IPictureShrinker
{
    /// <returns>Null when this picture cannot be handled; it is then left as it is.</returns>
    ShrunkPicture? Shrink(PictureData picture, int longestSide, int quality);
}
