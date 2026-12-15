using System.Text.Json;
using VitraPdf.Core;
using VitraPdf.Qpdf;
using Pdf = VitraPdf.Qpdf.Qpdf;

namespace VitraPdf.Signing;

/// <summary>A signature as the file describes it. Nothing here has been checked yet.</summary>
/// <param name="Date">When the signer says it was made, as a PDF date.</param>
public sealed record FoundSignature(string Field, IReadOnlyList<long> ByteRange, byte[] Contents, string SubFilter,
    string Name, string Reason, string Location, string Date);

/// <summary>Finds the signatures in a document. It parses an untrusted file, so it belongs in a worker.</summary>
public static class SignatureReader
{
    /// <returns>Null when the document cannot be read. Empty signature fields are not listed.</returns>
    public static IReadOnlyList<FoundSignature>? Read(string path, string? password = null)
    {
        try
        {
            using var pdf = Pdf.Open(path, password);
            var found = new List<FoundSignature>();
            var root = pdf.Root;
            if (!pdf.Has(root, "/AcroForm")) return found;
            var form = pdf.Get(root, "/AcroForm");
            if (!pdf.Has(form, "/Fields")) return found;

            var seen = new HashSet<int>();
            void Walk(uint fields, string parent, string type, int depth)
            {
                for (int i = 0; depth < 32 && i < pdf.Count(fields); i++)
                {
                    var field = pdf.Item(fields, i);
                    int id = pdf.Id(field);
                    if (!pdf.IsDictionary(field) || (id != 0 && !seen.Add(id))) continue;

                    var own = pdf.Has(field, "/T") ? pdf.Utf8(pdf.Get(field, "/T")) : "";
                    var name = own.Length == 0 ? parent : parent.Length == 0 ? own : $"{parent}.{own}";
                    var kind = pdf.Has(field, "/FT") ? pdf.Name(pdf.Get(field, "/FT")) : type;
                    if (kind == "/Sig" && pdf.Has(field, "/V") && pdf.IsDictionary(pdf.Get(field, "/V")))
                        found.Add(Describe(pdf, name, pdf.Get(field, "/V")));
                    if (pdf.Has(field, "/Kids")) Walk(pdf.Get(field, "/Kids"), name, kind, depth + 1);
                }
            }
            Walk(pdf.Get(form, "/Fields"), "", "", 0);
            return found;
        }
        catch (Exception error) when (error is QpdfException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static FoundSignature Describe(Pdf pdf, string field, uint value)
    {
        string Text(string key) => pdf.Has(value, key) ? pdf.Utf8(pdf.Get(value, key)) : "";
        var range = new List<long>();
        if (pdf.Has(value, "/ByteRange"))
        {
            var array = pdf.Get(value, "/ByteRange");
            for (int i = 0; i < Math.Min(pdf.Count(array), 16); i++) range.Add(pdf.Int(pdf.Item(array, i)));
        }
        return new FoundSignature(field, range, pdf.Has(value, "/Contents") ? pdf.Bytes(pdf.Get(value, "/Contents")) : [],
            pdf.Has(value, "/SubFilter") ? pdf.Name(pdf.Get(value, "/SubFilter")).TrimStart('/') : "",
            Text("/Name"), Text("/Reason"), Text("/Location"), Text("/M"));
    }
}
