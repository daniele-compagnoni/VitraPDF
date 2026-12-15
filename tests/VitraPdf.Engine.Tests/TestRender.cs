using VitraPdf.Core;
using VitraPdf.Pdfium;

namespace VitraPdf.Engine.Tests;

internal static class TestRender
{
    /// <summary>The first page with its annotations, as BGRA pixels.</summary>
    public static unsafe byte[] FirstPage(PdfDocument document, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        fixed (byte* buffer = pixels) document.Render(0, width, height, new TileRect(0, 0, width, height), buffer);
        return pixels;
    }
}
