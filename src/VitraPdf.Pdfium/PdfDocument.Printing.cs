using VitraPdf.Core;
namespace VitraPdf.Pdfium;

/// <summary>Drawing onto a printer.</summary>
public sealed partial class PdfDocument
{
    /// <summary>False when the document's author does not allow it to be printed.</summary>
    public bool MayPrint => (Native.FPDF_GetDocPermissions(_document) & 0x4) != 0;

    /// <summary>What the author allows, unless the document was opened with the owner password.</summary>
    public DocumentRights Rights
    {
        get
        {
            var allowed = Native.FPDF_GetDocPermissions(_document);
            var rights = DocumentRights.None;
            if ((allowed & 0x8) != 0) rights |= DocumentRights.Modify | DocumentRights.Assemble;
            // Before revision 3 there was no separate permission to move pages about.
            if ((allowed & 0x400) != 0 && Native.FPDF_GetSecurityHandlerRevision(_document) != 2) rights |= DocumentRights.Assemble;
            if ((allowed & 0x10) != 0) rights |= DocumentRights.Copy;
            if ((allowed & 0x20) != 0) rights |= DocumentRights.Comment | DocumentRights.FillForms;
            if ((allowed & 0x100) != 0 && Native.FPDF_GetSecurityHandlerRevision(_document) != 2) rights |= DocumentRights.FillForms;
            if (Native.FPDF_GetSignatureCount(_document) > 0) rights |= DocumentRights.Signed;
            return rights;
        }
    }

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
