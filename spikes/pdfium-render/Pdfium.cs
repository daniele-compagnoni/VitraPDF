using System.Runtime.InteropServices;

internal static unsafe partial class Pdfium
{
    private const string Dll = "pdfium";

    public const int Bgra = 4;
    public const int Annotations = 0x01;

    [LibraryImport(Dll)] public static partial void FPDF_InitLibrary();
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] public static partial nint FPDF_LoadDocument(string path, string? password);
    [LibraryImport(Dll)] public static partial uint FPDF_GetLastError();
    [LibraryImport(Dll)] public static partial void FPDF_CloseDocument(nint document);
    [LibraryImport(Dll)] public static partial int FPDF_GetPageCount(nint document);
    [LibraryImport(Dll)] public static partial nint FPDF_LoadPage(nint document, int index);
    [LibraryImport(Dll)] public static partial void FPDF_ClosePage(nint page);
    [LibraryImport(Dll)] public static partial float FPDF_GetPageWidthF(nint page);
    [LibraryImport(Dll)] public static partial float FPDF_GetPageHeightF(nint page);
    [LibraryImport(Dll)] public static partial nint FPDFBitmap_CreateEx(int width, int height, int format, void* firstScan, int stride);
    [LibraryImport(Dll)] public static partial int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);
    [LibraryImport(Dll)] public static partial void FPDF_RenderPageBitmap(nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
    [LibraryImport(Dll)] public static partial void FPDFBitmap_Destroy(nint bitmap);
}
