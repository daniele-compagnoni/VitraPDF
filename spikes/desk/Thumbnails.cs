using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;

namespace DeskSpike;

// Real page pictures, so the cards cost what real cards will cost.
internal static unsafe partial class Thumbnails
{
    private const string Dll = "pdfium";

    public static List<WriteableBitmap?> Render(string? path, int count, int width, int height)
    {
        var list = new List<WriteableBitmap?>(count);
        nint document = 0;
        int pages = 0;
        if (path is not null)
        {
            FPDF_InitLibrary();
            document = FPDF_LoadDocument(path, null);
            if (document != 0) pages = FPDF_GetPageCount(document);
        }

        var pixels = new byte[width * height * 4];
        for (int i = 0; i < count; i++)
        {
            if (pages == 0) { list.Add(null); continue; }
            var page = FPDF_LoadPage(document, i % pages);
            fixed (byte* buffer = pixels)
            {
                var bitmap = FPDFBitmap_CreateEx(width, height, 4, buffer, width * 4);
                FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
                FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, 0);
                FPDFBitmap_Destroy(bitmap);
            }
            FPDF_ClosePage(page);

            var image = new WriteableBitmap(width, height);
            pixels.AsBuffer().CopyTo(image.PixelBuffer);
            list.Add(image);
        }
        if (document != 0) FPDF_CloseDocument(document);
        return list;
    }

    [LibraryImport(Dll)] private static partial void FPDF_InitLibrary();
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial nint FPDF_LoadDocument(string path, string? password);
    [LibraryImport(Dll)] private static partial void FPDF_CloseDocument(nint document);
    [LibraryImport(Dll)] private static partial int FPDF_GetPageCount(nint document);
    [LibraryImport(Dll)] private static partial nint FPDF_LoadPage(nint document, int index);
    [LibraryImport(Dll)] private static partial void FPDF_ClosePage(nint page);
    [LibraryImport(Dll)] private static partial nint FPDFBitmap_CreateEx(int width, int height, int format, void* firstScan, int stride);
    [LibraryImport(Dll)] private static partial int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);
    [LibraryImport(Dll)] private static partial void FPDF_RenderPageBitmap(nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
    [LibraryImport(Dll)] private static partial void FPDFBitmap_Destroy(nint bitmap);
}
