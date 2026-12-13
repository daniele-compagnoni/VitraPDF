using System.Runtime.InteropServices;
using VitraPdf.Core;
using VitraPdf.Pdfium;

namespace VitraPdf.RenderHost;

public enum PrintStatus : byte
{
    Ok,
    CannotRead,
    NotAllowed,
    PrinterFailed,
}

/// <summary>One print job, on the worker's side. Disposing an unfinished job cancels it.</summary>
internal sealed unsafe class PrintSession : IDisposable
{
    private readonly DocumentRef _reference;
    private nint _context;
    private bool _started;

    /// <summary>The job's own copy of the document: printing changes it.</summary>
    private PdfDocument? _document;

    private PrintSession(DocumentRef reference) => _reference = reference;

    public static (PrintSession? Session, PrintStatus Status) Start(DocumentRef reference, string printer, byte[]? settings,
        string title, string? output)
    {
        var session = new PrintSession(reference);
        var status = session.Open(printer, settings, title, output);
        if (status == PrintStatus.Ok) return (session, status);
        session.Dispose();
        return (null, status);
    }

    private PrintStatus Open(string printer, byte[]? settings, string title, string? output)
    {
        try
        {
            _document = PdfDocument.Open(_reference.Path, _reference.Password);
        }
        catch (Exception error) when (error is PdfOpenException or IOException or UnauthorizedAccessException)
        {
            return PrintStatus.CannotRead;
        }
        if (!_document.MayPrint) return PrintStatus.NotAllowed;

        fixed (byte* mode = settings) _context = Printers.CreateDCW(null, printer, null, mode);
        if (_context == 0) return PrintStatus.PrinterFailed;

        var name = Marshal.StringToHGlobalUni(title);
        var file = output is null ? 0 : Marshal.StringToHGlobalUni(output);
        try
        {
            var info = new Printers.DocInfo { Size = sizeof(Printers.DocInfo), Name = name, Output = file };
            _started = Printers.StartDocW(_context, &info) > 0;
            return _started ? PrintStatus.Ok : PrintStatus.PrinterFailed;
        }
        finally
        {
            Marshal.FreeHGlobal(name);
            Marshal.FreeHGlobal(file);
        }
    }

    /// <returns>False when the page could not be read or the printer refused it.</returns>
    public bool Page(int index, PrintScale scale)
    {
        try
        {
            _document ??= PdfDocument.Open(_reference.Path, _reference.Password);
        }
        catch (Exception error) when (error is PdfOpenException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
        if (index < 0 || index >= _document.PageCount) return false;

        var placed = Printing.Place(_document.GetPageSize(index), Printers.SheetOf(_context), scale);
        if (Printers.StartPage(_context) <= 0) return false;
        bool drawn = _document.Print(index, _context, placed.X, placed.Y, placed.Width, placed.Height, placed.Turn);
        return Printers.EndPage(_context) > 0 && drawn;
    }

    /// <summary>Gives back what the document holds; it is opened again for the next page.</summary>
    public void Trim()
    {
        _document?.Dispose();
        _document = null;
    }

    public void ReleaseFile() => _document?.ReleaseFile();

    /// <summary>Sends the finished job to the printer.</summary>
    public bool Finish()
    {
        if (!_started) return false;
        _started = false;
        return Printers.EndDoc(_context) > 0;
    }

    public void Dispose()
    {
        if (_started) Printers.AbortDoc(_context);
        _started = false;
        if (_context != 0) Printers.DeleteDC(_context);
        _context = 0;
        Trim();
    }
}
