using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using VitraPdf.Core;

namespace VitraPdf.Pdfium;

public sealed class PdfOpenException(bool needsPassword, uint code)
    : Exception(needsPassword ? "The document needs a password." : $"PDFium could not open the document (error {code}).")
{
    public bool NeedsPassword { get; } = needsPassword;
}

/// <summary>
/// One open document. PDFium is not thread-safe, so all use in a process must come from one thread.
/// The file itself is only held open between a call and <see cref="ReleaseFile"/>,
/// so other programs can save over it at any other time.
/// </summary>
public sealed unsafe partial class PdfDocument : IDisposable
{
    private const int PagesKept = 3;
    private static bool _initialised;

    private readonly Source _source;
    private readonly List<(int Index, nint Page)> _pages = []; // most recently used last
    private GCHandle _handle;
    private Native.FileAccess* _access;
    private void* _formInfo;
    private nint _document, _form;

    private PdfDocument(string path) => _source = new Source(path);

    public int PageCount { get; private set; }

    public static PdfDocument Open(string path, string? password = null)
    {
        if (!_initialised)
        {
            Native.FPDF_InitLibrary();
            _initialised = true;
        }

        var document = new PdfDocument(path);
        try
        {
            document.Load(password);
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private void Load(string? password)
    {
        long length = _source.Stream.Length;
        if (length > uint.MaxValue) throw new PdfOpenException(false, 0);

        _handle = GCHandle.Alloc(_source);
        _access = (Native.FileAccess*)NativeMemory.Alloc((nuint)sizeof(Native.FileAccess));
        _access->Length = (uint)length;
        _access->GetBlock = &ReadBlock;
        _access->Parameter = GCHandle.ToIntPtr(_handle);

        _document = Native.FPDF_LoadCustomDocument(_access, password);
        if (_document == 0)
        {
            var code = Native.FPDF_GetLastError();
            throw new PdfOpenException(code == Native.PasswordError, code);
        }
        PageCount = Native.FPDF_GetPageCount(_document);

        // Version 1 of FPDF_FORMFILLINFO with no callbacks: enough to draw fields, not to edit them.
        _formInfo = NativeMemory.AllocZeroed(1024);
        *(int*)_formInfo = 1;
        _form = Native.FPDFDOC_InitFormFillEnvironment(_document, _formInfo);
    }

    public PageSize GetPageSize(int index)
    {
        Native.SizeF size;
        return Native.FPDF_GetPageSizeByIndexF(_document, index, &size) != 0 && size.Width > 0 && size.Height > 0
            ? new PageSize(size.Width, size.Height)
            : new PageSize(612, 792); // a broken page still needs a place in the layout
    }

    /// <summary>
    /// Draws part of a page, scaled so the whole page is <paramref name="pageWidth"/> by
    /// <paramref name="pageHeight"/> pixels, into a BGRA buffer of the tile's size.
    /// </summary>
    /// <param name="turn">Quarter turns clockwise; the width and height are those after turning.</param>
    /// <returns>False when the page cannot be read.</returns>
    public bool Render(int index, int pageWidth, int pageHeight, TileRect tile, byte* buffer,
        int turn = 0, PageColours colours = PageColours.Original)
    {
        var page = LoadPage(index);
        if (page == 0) return false;

        var bitmap = Native.FPDFBitmap_CreateEx(tile.Width, tile.Height, Native.Bgra, buffer, tile.Width * 4);
        if (bitmap == 0) return false;
        Native.FPDFBitmap_FillRect(bitmap, 0, 0, tile.Width, tile.Height, 0xFFFFFFFF);
        Native.FPDF_RenderPageBitmap(bitmap, page, -tile.X, -tile.Y, pageWidth, pageHeight, turn, Native.RenderAnnotations);
        if (_form != 0)
            Native.FPDF_FFLDraw(_form, bitmap, page, -tile.X, -tile.Y, pageWidth, pageHeight, turn, Native.RenderAnnotations);
        Native.FPDFBitmap_Destroy(bitmap);
        Recolour.Apply(new Span<byte>(buffer, tile.Width * tile.Height * 4), colours);
        return true;
    }

    public void ReleaseFile() => _source.Close();

    private nint LoadPage(int index)
    {
        for (int i = _pages.Count - 1; i >= 0; i--)
        {
            if (_pages[i].Index != index) continue;
            var found = _pages[i];
            _pages.RemoveAt(i);
            _pages.Add(found);
            return found.Page;
        }

        var page = Native.FPDF_LoadPage(_document, index);
        if (page == 0) return 0;
        if (_form != 0) Native.FORM_OnAfterLoadPage(page, _form);
        _pages.Add((index, page));
        if (_pages.Count > PagesKept)
        {
            ClosePage(_pages[0].Page);
            _pages.RemoveAt(0);
        }
        return page;
    }

    private void ClosePage(nint page)
    {
        if (_form != 0) Native.FORM_OnBeforeClosePage(page, _form);
        Native.FPDF_ClosePage(page);
    }

    public void Dispose()
    {
        foreach (var (_, page) in _pages) ClosePage(page);
        _pages.Clear();
        if (_form != 0) Native.FPDFDOC_ExitFormFillEnvironment(_form);
        if (_document != 0) Native.FPDF_CloseDocument(_document);
        _form = _document = 0;
        NativeMemory.Free(_formInfo);
        NativeMemory.Free(_access);
        _formInfo = null;
        _access = null;
        if (_handle.IsAllocated) _handle.Free();
        _source.Close();
    }

    [UnmanagedCallersOnly]
    private static int ReadBlock(nint parameter, uint position, byte* buffer, uint size)
    {
        try
        {
            var stream = ((Source)GCHandle.FromIntPtr(parameter).Target!).Stream;
            stream.Position = position;
            stream.ReadExactly(new Span<byte>(buffer, checked((int)size)));
            return 1;
        }
        catch
        {
            return 0; // nothing may be thrown back into native code
        }
    }

    private sealed class Source(string path)
    {
        private FileStream? _stream;

        public FileStream Stream => _stream ??= new FileStream(path, FileMode.Open, System.IO.FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 65536, FileOptions.RandomAccess);

        public void Close()
        {
            _stream?.Dispose();
            _stream = null;
        }
    }
}
