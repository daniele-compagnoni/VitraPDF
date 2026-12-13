using System.Runtime.InteropServices;

namespace VitraPdf.Pdfium;

/// <summary>The parts of PDFium's C API that are used. PDFium is not thread-safe: one thread per process.</summary>
internal static unsafe partial class Native
{
    private const string Dll = "pdfium";

    public const int Bgra = 4;
    public const int RenderAnnotations = 0x01;
    public const uint PasswordError = 4;

    [StructLayout(LayoutKind.Sequential)]
    public struct FileAccess
    {
        public uint Length;
        public delegate* unmanaged<nint, uint, byte*, uint, int> GetBlock;
        public nint Parameter;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SizeF
    {
        public float Width;
        public float Height;
    }

    [LibraryImport(Dll)] public static partial void FPDF_InitLibrary();
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] public static partial nint FPDF_LoadCustomDocument(FileAccess* access, string? password);
    [LibraryImport(Dll)] public static partial uint FPDF_GetLastError();
    [LibraryImport(Dll)] public static partial void FPDF_CloseDocument(nint document);
    [LibraryImport(Dll)] public static partial int FPDF_GetPageCount(nint document);
    [LibraryImport(Dll)] public static partial int FPDF_GetPageSizeByIndexF(nint document, int index, SizeF* size);
    [LibraryImport(Dll)] public static partial nint FPDF_LoadPage(nint document, int index);
    [LibraryImport(Dll)] public static partial void FPDF_ClosePage(nint page);
    [LibraryImport(Dll)] public static partial nint FPDFBitmap_CreateEx(int width, int height, int format, void* firstScan, int stride);
    [LibraryImport(Dll)] public static partial int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);
    [LibraryImport(Dll)] public static partial void FPDF_RenderPageBitmap(nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
    [LibraryImport(Dll)] public static partial void FPDFBitmap_Destroy(nint bitmap);

    // Filled-in form fields are drawn by a separate pass that needs a form environment.
    [LibraryImport(Dll)] public static partial nint FPDFDOC_InitFormFillEnvironment(nint document, void* formInfo);
    [LibraryImport(Dll)] public static partial void FPDFDOC_ExitFormFillEnvironment(nint form);
    [LibraryImport(Dll)] public static partial void FORM_OnAfterLoadPage(nint page, nint form);
    [LibraryImport(Dll)] public static partial void FORM_OnBeforeClosePage(nint page, nint form);
    [LibraryImport(Dll)] public static partial void FPDF_FFLDraw(nint form, nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
}
