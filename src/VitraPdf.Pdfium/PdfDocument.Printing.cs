namespace VitraPdf.Pdfium;

/// <summary>Drawing onto a printer.</summary>
public sealed partial class PdfDocument
{
    /// <summary>False when the document's author does not allow it to be printed.</summary>
    public bool MayPrint => (Native.FPDF_GetDocPermissions(_document) & 0x4) != 0;

    /// <summary>
    /// Draws a page into a Windows device context. Form fields and comments are first made part of
    /// the page, which changes the open copy, so use a document opened only for printing.
    /// </summary>
    /// <returns>False when the page cannot be read.</returns>
    public bool Print(int index, nint context, int x, int y, int width, int height, int turn)
    {
        var page = Native.FPDF_LoadPage(_document, index);
        if (page == 0) return false;
        try
        {
            if (Native.FPDFPage_Flatten(page, Native.FlattenForPrinting) == Native.Flattened)
            {
                // The flattened content is only seen by a page loaded afresh.
                Native.FPDF_ClosePage(page);
                page = Native.FPDF_LoadPage(_document, index);
                if (page == 0) return false;
            }
            Native.FPDF_RenderPage(context, page, x, y, width, height, turn, Native.RenderAnnotations | Native.RenderForPrinting);
            return true;
        }
        finally
        {
            if (page != 0) Native.FPDF_ClosePage(page);
        }
    }
}
