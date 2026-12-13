using System.Runtime.InteropServices;

// PDFium is a second, independent engine: it reads back what qpdf wrote.
internal static unsafe partial class Check
{
    private const string Dll = "pdfium";

    static Check() => FPDF_InitLibrary();

    public sealed record Summary(int Pages, int Bookmarks, int BookmarksResolved, int Links, int LinksResolved, int FormType, string Title);

    public static Summary Read(string path, string? password = null)
    {
        var document = Load(path, password);
        int pages = FPDF_GetPageCount(document), bookmarks = 0, resolved = 0, links = 0, linksResolved = 0;

        Walk(0, 0);
        for (int i = 0; i < pages; i++)
        {
            var page = FPDF_LoadPage(document, i);
            int position = 0;
            nint link;
            while (FPDFLink_Enumerate(page, &position, &link) != 0)
            {
                var action = FPDFLink_GetAction(link);
                if (action != 0 && FPDFAction_GetType(action) != 1) continue; // count links within the document
                links++;
                var destination = FPDFLink_GetDest(document, link);
                if (destination == 0 && action != 0) destination = FPDFAction_GetDest(document, action);
                if (destination != 0 && FPDFDest_GetDestPageIndex(document, destination) >= 0) linksResolved++;
            }
            FPDF_ClosePage(page);
        }

        var title = new char[512];
        fixed (char* buffer = title) FPDF_GetMetaText(document, "Title", buffer, (uint)title.Length * 2);
        var summary = new Summary(pages, bookmarks, resolved, links, linksResolved, FPDF_GetFormType(document), new string(title).TrimEnd('\0'));
        FPDF_CloseDocument(document);
        return summary;

        void Walk(nint parent, int depth)
        {
            for (var item = FPDFBookmark_GetFirstChild(document, parent); item != 0 && depth < 32; item = FPDFBookmark_GetNextSibling(document, item))
            {
                bookmarks++;
                var destination = FPDFBookmark_GetDest(document, item);
                if (destination != 0 && FPDFDest_GetDestPageIndex(document, destination) >= 0) resolved++;
                Walk(item, depth + 1);
            }
        }
    }

    public static int SignatureCount(string path)
    {
        var document = Load(path, null);
        int count = FPDF_GetSignatureCount(document);
        FPDF_CloseDocument(document);
        return count;
    }

    [LibraryImport(Dll)] private static partial int FPDF_GetSignatureCount(nint document);

    /// <summary>True if both pages draw the same pixels.</summary>
    public static bool SamePixels(string a, int pageA, string b, int pageB) => Render(a, pageA).AsSpan().SequenceEqual(Render(b, pageB));

    public static bool IsBlank(string path, int page) => !Render(path, page).AsSpan().ContainsAnyExcept((byte)0xFF);

    public static int Rotation(string path, int index)
    {
        var document = Load(path, null);
        var page = FPDF_LoadPage(document, index);
        int quarters = FPDFPage_GetRotation(page);
        FPDF_ClosePage(page);
        FPDF_CloseDocument(document);
        return quarters * 90;
    }

    private static byte[] Render(string path, int index)
    {
        const int width = 600, height = 850;
        var document = Load(path, null);
        var page = FPDF_LoadPage(document, index);
        var pixels = new byte[width * height * 4];
        fixed (byte* buffer = pixels)
        {
            var bitmap = FPDFBitmap_CreateEx(width, height, 4, buffer, width * 4);
            FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
            FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, 0);
            FPDFBitmap_Destroy(bitmap);
        }
        FPDF_ClosePage(page);
        FPDF_CloseDocument(document);
        return pixels;
    }

    private static nint Load(string path, string? password)
    {
        var document = FPDF_LoadDocument(path, password);
        return document != 0 ? document : throw new InvalidOperationException($"PDFium cannot open {Path.GetFileName(path)}: error {FPDF_GetLastError()}");
    }

    [LibraryImport(Dll)] private static partial void FPDF_InitLibrary();
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial nint FPDF_LoadDocument(string path, string? password);
    [LibraryImport(Dll)] private static partial uint FPDF_GetLastError();
    [LibraryImport(Dll)] private static partial void FPDF_CloseDocument(nint document);
    [LibraryImport(Dll)] private static partial int FPDF_GetPageCount(nint document);
    [LibraryImport(Dll)] private static partial nint FPDF_LoadPage(nint document, int index);
    [LibraryImport(Dll)] private static partial void FPDF_ClosePage(nint page);
    [LibraryImport(Dll)] private static partial int FPDF_GetFormType(nint document);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial uint FPDF_GetMetaText(nint document, string tag, char* buffer, uint length);
    [LibraryImport(Dll)] private static partial int FPDFPage_GetRotation(nint page);
    [LibraryImport(Dll)] private static partial nint FPDFBookmark_GetFirstChild(nint document, nint bookmark);
    [LibraryImport(Dll)] private static partial nint FPDFBookmark_GetNextSibling(nint document, nint bookmark);
    [LibraryImport(Dll)] private static partial nint FPDFBookmark_GetDest(nint document, nint bookmark);
    [LibraryImport(Dll)] private static partial int FPDFDest_GetDestPageIndex(nint document, nint destination);
    [LibraryImport(Dll)] private static partial int FPDFLink_Enumerate(nint page, int* position, nint* link);
    [LibraryImport(Dll)] private static partial nint FPDFLink_GetDest(nint document, nint link);
    [LibraryImport(Dll)] private static partial nint FPDFLink_GetAction(nint link);
    [LibraryImport(Dll)] private static partial uint FPDFAction_GetType(nint action);
    [LibraryImport(Dll)] private static partial nint FPDFAction_GetDest(nint document, nint action);
    [LibraryImport(Dll)] private static partial nint FPDFBitmap_CreateEx(int width, int height, int format, void* firstScan, int stride);
    [LibraryImport(Dll)] private static partial int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);
    [LibraryImport(Dll)] private static partial void FPDF_RenderPageBitmap(nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
    [LibraryImport(Dll)] private static partial void FPDFBitmap_Destroy(nint bitmap);
}
