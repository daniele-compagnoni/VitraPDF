using System.Runtime.InteropServices;

namespace VitraPdf.Pdfium;

/// <summary>The parts of PDFium's C API that are used. PDFium is not thread-safe: one thread per process.</summary>
internal static unsafe partial class Native
{
    private const string Dll = "pdfium";

    public const int Bgra = 4;
    public const int RenderAnnotations = 0x01;
    public const int RenderForPrinting = 0x800;
    public const int FlattenForPrinting = 1;
    public const int Flattened = 1;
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

    // Printing.
    [LibraryImport(Dll)] public static partial uint FPDF_GetDocPermissions(nint document);
    [LibraryImport(Dll)] public static partial int FPDF_GetSecurityHandlerRevision(nint document);
    [LibraryImport(Dll)] public static partial int FPDF_GetSignatureCount(nint document);
    [LibraryImport(Dll)] public static partial int FPDFPage_Flatten(nint page, int flag);
    [LibraryImport(Dll)] public static partial void FPDF_RenderPage(nint context, nint page, int x, int y, int width, int height, int rotate, int flags);

    [StructLayout(LayoutKind.Sequential)]
    public struct RectF
    {
        public float Left, Top, Right, Bottom;
    }

    public const uint ActionGoTo = 1;
    public const uint ActionUri = 3;

    // Text and search.
    [LibraryImport(Dll)] public static partial nint FPDFText_LoadPage(nint page);
    [LibraryImport(Dll)] public static partial void FPDFText_ClosePage(nint text);
    [LibraryImport(Dll)] public static partial int FPDFText_CountChars(nint text);
    [LibraryImport(Dll)] public static partial uint FPDFText_GetUnicode(nint text, int index);
    [LibraryImport(Dll)] public static partial int FPDFText_GetLooseCharBox(nint text, int index, RectF* rect);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf16)] public static partial nint FPDFText_FindStart(nint text, string what, uint flags, int start);
    [LibraryImport(Dll)] public static partial int FPDFText_FindNext(nint search);
    [LibraryImport(Dll)] public static partial int FPDFText_GetSchResultIndex(nint search);
    [LibraryImport(Dll)] public static partial int FPDFText_GetSchCount(nint search);
    [LibraryImport(Dll)] public static partial void FPDFText_FindClose(nint search);
    [LibraryImport(Dll)] public static partial int FPDFText_CountRects(nint text, int start, int count);
    [LibraryImport(Dll)] public static partial int FPDFText_GetRect(nint text, int index, double* left, double* top, double* right, double* bottom);
    [LibraryImport(Dll)] public static partial int FPDF_PageToDevice(nint page, int startX, int startY, int sizeX, int sizeY, int rotate, double pageX, double pageY, int* deviceX, int* deviceY);

    // Links and outline.
    [LibraryImport(Dll)] public static partial int FPDFLink_Enumerate(nint page, int* position, nint* link);
    [LibraryImport(Dll)] public static partial int FPDFLink_GetAnnotRect(nint link, RectF* rect);
    [LibraryImport(Dll)] public static partial nint FPDFLink_GetDest(nint document, nint link);
    [LibraryImport(Dll)] public static partial nint FPDFLink_GetAction(nint link);
    [LibraryImport(Dll)] public static partial uint FPDFAction_GetType(nint action);
    [LibraryImport(Dll)] public static partial nint FPDFAction_GetDest(nint document, nint action);
    [LibraryImport(Dll)] public static partial uint FPDFAction_GetURIPath(nint document, nint action, void* buffer, uint length);
    [LibraryImport(Dll)] public static partial int FPDFDest_GetDestPageIndex(nint document, nint dest);
    [LibraryImport(Dll)] public static partial int FPDFDest_GetLocationInPage(nint dest, int* hasX, int* hasY, int* hasZoom, float* x, float* y, float* zoom);
    [LibraryImport(Dll)] public static partial nint FPDFBookmark_GetFirstChild(nint document, nint bookmark);
    [LibraryImport(Dll)] public static partial nint FPDFBookmark_GetNextSibling(nint document, nint bookmark);
    [LibraryImport(Dll)] public static partial uint FPDFBookmark_GetTitle(nint bookmark, void* buffer, uint length);
    [LibraryImport(Dll)] public static partial nint FPDFBookmark_GetDest(nint document, nint bookmark);
    [LibraryImport(Dll)] public static partial nint FPDFBookmark_GetAction(nint bookmark);

    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] public static partial uint FPDF_GetMetaText(nint document, string tag, void* buffer, uint length);

    // Filled-in form fields are drawn by a separate pass that needs a form environment.
    [LibraryImport(Dll)] public static partial nint FPDFDOC_InitFormFillEnvironment(nint document, void* formInfo);
    [LibraryImport(Dll)] public static partial void FPDFDOC_ExitFormFillEnvironment(nint form);
    [LibraryImport(Dll)] public static partial void FORM_OnAfterLoadPage(nint page, nint form);
    [LibraryImport(Dll)] public static partial void FORM_OnBeforeClosePage(nint page, nint form);
    [LibraryImport(Dll)] public static partial void FPDF_FFLDraw(nint form, nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
}
