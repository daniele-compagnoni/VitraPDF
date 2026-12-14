using System.Text;
using VitraPdf.Core;

namespace VitraPdf.Qpdf;

/// <summary>A font used by the document, for the information panel.</summary>
public sealed record FontUse(string Name, string Kind, bool Embedded);

/// <summary>What the information and metadata panels show.</summary>
public sealed record DocumentDetails(string Version, bool Linearised, bool Encrypted, SecurityChange Allowed,
    DocumentProperties Properties, IReadOnlyList<FontUse> Fonts, IReadOnlyList<OutlineItem> Outline,
    IReadOnlyList<Attachment> Attachments, IReadOnlyList<LabelRange> Labels);

/// <summary>Read a document's details, or with an attachment named, write that attachment out.</summary>
public sealed record InspectRequest(string Path, string? Password = null, string? Attachment = null, string? Output = null, bool Marks = false);

/// <summary>Reads and writes what a document says about itself.</summary>
internal static class Properties
{
    private const int MostFontPages = 2000;

    public static DocumentDetails Read(Qpdf pdf) => new(pdf.Version, pdf.IsLinearized, pdf.IsEncrypted,
        new SecurityChange(false, Print: pdf.AllowsPrint, Copy: pdf.AllowsCopy, Modify: pdf.AllowsModify,
            Assemble: pdf.AllowsAssembly, Comment: pdf.AllowsComments, FillForms: pdf.AllowsForms),
        ReadProperties(pdf), Fonts(pdf), Structure.Outline(pdf), Structure.Attachments(pdf), Structure.Labels(pdf));

    private static DocumentProperties ReadProperties(Qpdf pdf)
    {
        var entries = new List<InfoEntry>();
        if (pdf.Has(pdf.Trailer, "/Info"))
        {
            var info = pdf.Get(pdf.Trailer, "/Info");
            foreach (var key in pdf.Keys(info))
            {
                var value = pdf.Get(info, key);
                if (pdf.IsString(value)) entries.Add(new InfoEntry(key[1..], pdf.Utf8(value)));
            }
        }

        var root = pdf.Root;
        string Named(string key) => pdf.Has(root, key) ? pdf.Name(pdf.Get(root, key)).TrimStart('/') : "";
        string? xmp = null;
        if (pdf.Has(root, "/Metadata") && pdf.IsStream(pdf.Get(root, "/Metadata")))
            xmp = Decode(pdf.StreamData(pdf.Get(root, "/Metadata")));
        return new DocumentProperties(entries, xmp, pdf.Has(root, "/Lang") ? pdf.Utf8(pdf.Get(root, "/Lang")) : "",
            Named("/PageLayout"), Named("/PageMode"));
    }

    /// <summary>XMP is usually UTF-8, but may be UTF-16 with a mark saying so.</summary>
    private static string Decode(byte[] data)
    {
        using var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static IReadOnlyList<FontUse> Fonts(Qpdf pdf)
    {
        var found = new SortedDictionary<string, FontUse>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<int>();

        void Look(uint holder, int depth)
        {
            if (depth > 4 || !pdf.Has(holder, "/Resources")) return;
            var resources = pdf.Get(holder, "/Resources");
            if (pdf.Has(resources, "/Font"))
            {
                var fonts = pdf.Get(resources, "/Font");
                foreach (var key in pdf.Keys(fonts))
                {
                    var font = pdf.Get(fonts, key);
                    int id = pdf.Id(font);
                    if (id != 0 && !seen.Add(id)) continue;
                    var use = Describe(pdf, font);
                    found.TryAdd($"{use.Name}\u0001{use.Kind}\u0001{use.Embedded}", use);
                }
            }
            if (!pdf.Has(resources, "/XObject")) return;
            var objects = pdf.Get(resources, "/XObject");
            foreach (var key in pdf.Keys(objects))
            {
                var form = pdf.Get(objects, key);
                if (!pdf.IsStream(form) || !seen.Add(pdf.Id(form))) continue;
                Look(pdf.StreamDictionary(form), depth + 1);
            }
        }

        for (int i = 0; i < Math.Min(pdf.PageCount, MostFontPages); i++) Look(pdf.Page(i), 0);
        return found.Values.ToArray();
    }

    private static FontUse Describe(Qpdf pdf, uint font)
    {
        string kind = pdf.Has(font, "/Subtype") ? pdf.Name(pdf.Get(font, "/Subtype")).TrimStart('/') : "";
        var name = pdf.Has(font, "/BaseFont") ? pdf.Name(pdf.Get(font, "/BaseFont")).TrimStart('/') : "";
        // A subset is marked with six capitals and a plus, which mean nothing to a reader.
        if (name.Length > 7 && name[6] == '+' && name[..6].All(char.IsAsciiLetterUpper)) name = name[7..];

        var described = font;
        if (pdf.Has(font, "/DescendantFonts") && pdf.Count(pdf.Get(font, "/DescendantFonts")) > 0)
            described = pdf.Item(pdf.Get(font, "/DescendantFonts"), 0);
        bool embedded = kind == "Type3";
        if (pdf.Has(described, "/FontDescriptor"))
        {
            var descriptor = pdf.Get(described, "/FontDescriptor");
            embedded |= pdf.Has(descriptor, "/FontFile") || pdf.Has(descriptor, "/FontFile2") || pdf.Has(descriptor, "/FontFile3");
        }
        return new FontUse(name, kind, embedded);
    }

    public static void Write(Qpdf pdf, DocumentProperties properties)
    {
        var trailer = pdf.Trailer;
        var info = pdf.Has(trailer, "/Info") ? pdf.Get(trailer, "/Info") : 0;

        // Entries that are not text (such as /Trapped) are not shown, so they are not touched either.
        if (info != 0)
            foreach (var key in pdf.Keys(info).Where(k => pdf.IsString(pdf.Get(info, k)) || properties.RemoveHidden).ToArray())
                pdf.Remove(info, key);
        if (properties.Info.Count > 0)
        {
            if (info == 0 || !pdf.IsDictionary(info))
            {
                info = pdf.Indirect(pdf.NewDictionary());
                pdf.Set(trailer, "/Info", info);
            }
            foreach (var entry in properties.Info) pdf.Set(info, "/" + entry.Key, pdf.NewText(entry.Value));
        }
        else if (info != 0 && pdf.Keys(info).Count == 0) pdf.Remove(trailer, "/Info");

        var root = pdf.Root;
        void Named(string key, string value)
        {
            if (value.Length > 0) pdf.Set(root, key, pdf.NewName("/" + value));
            else pdf.Remove(root, key);
        }
        Named("/PageLayout", properties.PageLayout);
        Named("/PageMode", properties.PageMode);
        if (properties.Language.Length > 0) pdf.Set(root, "/Lang", pdf.NewText(properties.Language));
        else pdf.Remove(root, "/Lang");

        if (properties.Xmp is null) pdf.Remove(root, "/Metadata");
        else
        {
            var stream = pdf.NewStream(Encoding.UTF8.GetBytes(properties.Xmp));
            var dictionary = pdf.StreamDictionary(stream);
            pdf.Set(dictionary, "/Type", pdf.NewName("/Metadata"));
            pdf.Set(dictionary, "/Subtype", pdf.NewName("/XML"));
            pdf.Set(root, "/Metadata", pdf.Indirect(stream));
        }

        if (!properties.RemoveHidden) return;
        pdf.Remove(root, "/PieceInfo");
        for (int i = 0; i < pdf.PageCount; i++)
        {
            pdf.Remove(pdf.Page(i), "/Metadata");
            pdf.Remove(pdf.Page(i), "/PieceInfo");
        }
    }
}
