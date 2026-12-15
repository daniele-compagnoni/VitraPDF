using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using VitraPdf.Core;
using VitraPdf.Qpdf;
using Pdf = VitraPdf.Qpdf.Qpdf;

namespace VitraPdf.Signing;

/// <summary>What a new signature is to say, and where it goes.</summary>
/// <param name="Lines">The words of a visible signature, one line each.</param>
/// <param name="Page">The page a visible signature is drawn on; an invisible one sits on the first.</param>
/// <param name="Area">Where on the page, as fractions of it as the file shows it. Null makes it invisible.</param>
public sealed record PrepareRequest(string Source, string? Password, string Output, DateTimeOffset When,
    string Name, string Reason, string Location, IReadOnlyList<string> Lines, int Page = 0, NormRect? Area = null);

public enum PrepareStatus
{
    Ok,
    NeedsPassword,
    /// <summary>qpdf had to repair the file, so what it says about its own structure cannot be built on.</summary>
    Damaged,
    /// <summary>The author does not allow it without the owner password.</summary>
    NotAllowed,
    /// <summary>The document is certified as final: any addition breaks that.</summary>
    Certified,
    /// <summary>Encrypted in a way we cannot append to.</summary>
    Unsupported,
    Failed,
}

/// <summary>
/// Adds an empty signature to a document by incremental update: the original bytes, then the new and
/// changed objects, then a cross-reference for them. <see cref="Sealer"/> fills the signature in. This
/// half reads an untrusted file and so belongs in a worker; it never sees a key.
/// </summary>
public static class SignaturePreparer
{
    /// <summary>Room for the signature, its certificates and a timestamp.</summary>
    internal const int ReservedBytes = 32 * 1024;

    internal const string RangePlaceholder = "[0 0000000000 0000000000 0000000000]";

    private static readonly Encoding Latin1 = Encoding.Latin1;

    public static PrepareStatus Prepare(PrepareRequest request)
    {
        try
        {
            var original = File.ReadAllBytes(request.Source);
            if (!original.AsSpan().StartsWith("%PDF-"u8)) return PrepareStatus.Damaged; // offsets would not be ours to trust
            using var pdf = Pdf.Open(request.Source, request.Password);
            int pages = pdf.PageCount;
            if (request.Page < 0 || request.Page >= pages) return PrepareStatus.Failed;

            var trailer = pdf.Trailer;
            PdfEncryption? encryption = null;
            if (pdf.IsEncrypted)
            {
                if (Describe(pdf, trailer) is not { } described) return PrepareStatus.Unsupported;
                encryption = PdfEncryption.Open(described, request.Password ?? "");
                if (encryption is null) return PrepareStatus.Unsupported;
                if (!encryption.IsOwner && !(pdf.AllowsForms || pdf.AllowsComments || pdf.AllowsModify)) return PrepareStatus.NotAllowed;
            }
            if (IsFinal(pdf)) return PrepareStatus.Certified;

            var update = new Update(pdf, encryption, NextId(pdf, trailer, original));
            Add(pdf, update, request);
            if (pdf.HadWarnings()) return PrepareStatus.Damaged;

            if (update.Append(original, trailer) is not { } result) return PrepareStatus.Damaged;
            File.WriteAllBytes(request.Output, result);
            return PrepareStatus.Ok;
        }
        catch (QpdfException error)
        {
            return error.NeedsPassword ? PrepareStatus.NeedsPassword : PrepareStatus.Failed;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return PrepareStatus.Failed;
        }
    }

    private static PdfEncryption.Parameters? Describe(Pdf pdf, uint trailer)
    {
        if (!pdf.Has(trailer, "/Encrypt")) return null;
        var e = pdf.Get(trailer, "/Encrypt");
        if (!pdf.Has(e, "/Filter") || pdf.Name(pdf.Get(e, "/Filter")) != "/Standard") return null;

        int Int(string key, int otherwise) => pdf.Has(e, key) ? unchecked((int)pdf.Int(pdf.Get(e, key))) : otherwise;
        byte[] Bytes(string key) => pdf.Has(e, key) ? pdf.Bytes(pdf.Get(e, key)) : [];
        string Method(string which)
        {
            var name = pdf.Has(e, which) ? pdf.Name(pdf.Get(e, which)) : "/Identity";
            if (name == "/Identity" || !pdf.Has(e, "/CF")) return name;
            var filters = pdf.Get(e, "/CF");
            if (!pdf.Has(filters, name)) return "";
            var filter = pdf.Get(filters, name);
            return pdf.Has(filter, "/CFM") ? pdf.Name(pdf.Get(filter, "/CFM")) : "/None";
        }

        var ids = pdf.Has(trailer, "/ID") ? pdf.Get(trailer, "/ID") : 0;
        return new PdfEncryption.Parameters(Int("/V", 0), Int("/R", 0), Int("/Length", 40), Int("/P", 0),
            Bytes("/O"), Bytes("/U"), Bytes("/OE"), Bytes("/UE"),
            ids != 0 && pdf.Count(ids) > 0 ? pdf.Bytes(pdf.Item(ids, 0)) : [],
            !pdf.Has(e, "/EncryptMetadata") || pdf.Unparse(pdf.Get(e, "/EncryptMetadata")) != "false",
            Method("/StrF"), Method("/StmF"));
    }

    private static bool IsFinal(Pdf pdf)
    {
        if (!pdf.Has(pdf.Root, "/Perms")) return false;
        var perms = pdf.Get(pdf.Root, "/Perms");
        if (!pdf.Has(perms, "/DocMDP")) return false;
        var signature = pdf.Get(perms, "/DocMDP");
        if (!pdf.Has(signature, "/Reference")) return false;
        var references = pdf.Get(signature, "/Reference");
        for (int i = 0; i < pdf.Count(references); i++)
        {
            var reference = pdf.Item(references, i);
            if (!pdf.Has(reference, "/TransformParams")) continue;
            var parameters = pdf.Get(reference, "/TransformParams");
            if (pdf.Has(parameters, "/P") && pdf.Int(pdf.Get(parameters, "/P")) == 1) return true;
        }
        return false;
    }

    /// <summary>The first free object number. /Size should say, but is sometimes too small.</summary>
    private static int NextId(Pdf pdf, uint trailer, byte[] original)
    {
        int next = pdf.Has(trailer, "/Size") ? (int)pdf.Int(pdf.Get(trailer, "/Size")) : 1;
        ReadOnlySpan<byte> rest = original;
        while (rest.IndexOf(" obj"u8) is int at and >= 0)
        {
            int end = at;
            while (end > 0 && char.IsAsciiDigit((char)rest[end - 1])) end--;
            if (end < at && end > 0 && rest[end - 1] == ' ')
            {
                int last = end - 1, first = last;
                while (first > 0 && char.IsAsciiDigit((char)rest[first - 1])) first--;
                if (first < last && int.TryParse(rest[first..last], out int id) && id < 8_388_607) next = Math.Max(next, id + 1);
            }
            rest = rest[(at + 4)..];
        }
        return next;
    }

    private static void Add(Pdf pdf, Update update, PrepareRequest request)
    {
        int signature = update.Reserve(), widget = update.Reserve();

        var about = new StringBuilder("<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /ETSI.CAdES.detached");
        about.Append(" /M ").Append(update.Text(signature, PdfDate.Format(request.When)));
        if (request.Name.Length > 0) about.Append(" /Name ").Append(update.Text(signature, request.Name));
        if (request.Reason.Length > 0) about.Append(" /Reason ").Append(update.Text(signature, request.Reason));
        if (request.Location.Length > 0) about.Append(" /Location ").Append(update.Text(signature, request.Location));
        // These two are never encrypted: they are found and filled in by position.
        about.Append(" /ByteRange ").Append(RangePlaceholder);
        about.Append(" /Contents <").Append('0', ReservedBytes * 2).Append("> >>");
        update.Put(signature, about.ToString());

        var page = pdf.Page(request.Area is null ? 0 : request.Page);
        string rect = "[0 0 0 0]", look = "";
        if (request.Area is { } area)
        {
            var space = Space(pdf, page);
            var box = space.ToUser(area);
            rect = $"[{string.Join(' ', box.Select(Appearance.Number))}]";
            look = $" /AP << /N {Draw(update, box, space.Rotate, request.Lines)} 0 R >>";
        }

        var root = pdf.Root;
        bool hasForm = pdf.Has(root, "/AcroForm");
        var form = hasForm ? pdf.Get(root, "/AcroForm") : 0;
        var fields = hasForm && pdf.Has(form, "/Fields") ? pdf.Get(form, "/Fields") : 0;
        var names = new HashSet<string>();
        var listed = new List<uint>();
        for (int i = 0; fields != 0 && i < pdf.Count(fields); i++)
        {
            var field = pdf.Item(fields, i);
            listed.Add(field);
            if (pdf.Has(field, "/T")) names.Add(pdf.Utf8(pdf.Get(field, "/T")));
        }
        int number = 1;
        while (names.Contains($"Signature{number}")) number++;

        update.Put(widget, "<< /Type /Annot /Subtype /Widget /FT /Sig /T " + update.Text(widget, $"Signature{number}")
            + $" /V {signature} 0 R /F 132 /Rect {rect} /P {Reference(pdf, page)}{look} >>");

        // The page lists the new box. Where its list is an object of its own, only that changes.
        var annotations = pdf.Has(page, "/Annots") ? pdf.Get(page, "/Annots") : 0;
        int list = annotations != 0 ? update.Owner(annotations) : 0;
        var onPage = $"{widget} 0 R ]";
        if (list != 0) update.Replace(annotations, "[ " + Items(pdf, update, annotations, list) + onPage);
        else
        {
            int id = update.Owner(page);
            var all = "[ " + (annotations != 0 ? Items(pdf, update, annotations, id) : "") + onPage;
            update.Replace(page, update.Dictionary(page, id, ("/Annots", all)));
        }

        // And the form lists the new field, wherever the form and its list live.
        int fieldList = fields != 0 ? update.Owner(fields) : 0;
        int formId = hasForm ? update.Owner(form) : 0;
        int holder = formId != 0 ? formId : update.Owner(root);
        string Fields(int owner) => "[ " + string.Concat(listed.Select(f => update.Value(f, owner) + " ")) + $"{widget} 0 R ]";
        var changes = new List<(string, string)> { ("/SigFlags", "3") };
        if (fieldList != 0) update.Replace(fields, Fields(fieldList));
        else changes.Add(("/Fields", Fields(holder)));
        if (formId != 0) update.Replace(form, update.Dictionary(form, formId, [.. changes]));
        else
        {
            var body = hasForm ? update.Dictionary(form, holder, [.. changes])
                : "<< " + string.Join(' ', changes.Select(c => $"{c.Item1} {c.Item2}")) + " >>";
            update.Replace(root, update.Dictionary(root, holder, ("/AcroForm", body)));
        }
    }

    private static string Items(Pdf pdf, Update update, uint array, int owner)
    {
        var items = new StringBuilder();
        for (int i = 0; i < pdf.Count(array); i++) items.Append(update.Value(pdf.Item(array, i), owner)).Append(' ');
        return items.ToString();
    }

    private static string Reference(Pdf pdf, uint o) => $"{pdf.Id(o)} {pdf.Generation(o)} R";

    /// <summary>The part of a page that is shown, looking to its parents for what it does not say itself.</summary>
    private static PageSpace Space(Pdf pdf, uint page)
    {
        uint? Find(string key)
        {
            var node = page;
            for (int depth = 0; depth < 32; depth++)
            {
                if (pdf.Has(node, key)) return pdf.Get(node, key);
                if (!pdf.Has(node, "/Parent")) break;
                node = pdf.Get(node, "/Parent");
            }
            return null;
        }
        float[] Box(string key) => Find(key) is { } array && pdf.Count(array) == 4
            ? [.. Enumerable.Range(0, 4).Select(i => pdf.Number(pdf.Item(array, i)))] : [];

        float[] media = Box("/MediaBox"), crop = Box("/CropBox");
        if (media.Length != 4) media = [0, 0, 612, 792];
        float left = Math.Min(media[0], media[2]), right = Math.Max(media[0], media[2]);
        float bottom = Math.Min(media[1], media[3]), top = Math.Max(media[1], media[3]);
        if (crop.Length == 4)
        {
            left = Math.Max(left, Math.Min(crop[0], crop[2]));
            right = Math.Min(right, Math.Max(crop[0], crop[2]));
            bottom = Math.Max(bottom, Math.Min(crop[1], crop[3]));
            top = Math.Min(top, Math.Max(crop[1], crop[3]));
        }
        int rotate = Find("/Rotate") is { } r ? (int)(pdf.Int(r) / 90) & 3 : 0;
        return new PageSpace(left, bottom, Math.Max(right - left, 1), Math.Max(top - bottom, 1), rotate);
    }

    /// <returns>The number of the form object that draws a visible signature.</returns>
    private static int Draw(Update update, float[] rect, int rotate, IReadOnlyList<string> lines)
    {
        float width = rect[2] - rect[0], height = rect[3] - rect[1];
        if ((rotate & 1) == 1) (width, height) = (height, width);

        // The standard font shows Western European characters only.
        var shown = lines.Select(line => string.Concat(line.Select(c => WinAnsi.CanShow(c.ToString()) ? c : '?'))).ToArray();
        float pad = Math.Min(4, height / 8);
        float size = Math.Min(12, (height - 2 * pad) / (Math.Max(shown.Length, 1) * 1.2f));
        float widest = shown.Length == 0 ? 0 : shown.Max(line => Appearance.Measure(line, Appearance.Regular, size));
        if (widest > width - 2 * pad && widest > 0) size *= Math.Max(width - 2 * pad, 1) / widest;

        var pen = new Appearance.Pen();
        pen.Stroke(0x2F4B8F);
        pen.Width(0.75f);
        pen.Rectangle(0.5f, 0.5f, width - 1, height - 1);
        pen.Op("S");
        pen.Fill(0x1F1D1A);
        float y = height / 2 + shown.Length * size * 0.6f - size * 0.95f;
        foreach (var line in shown)
        {
            pen.Words(pad, y, size, line);
            y -= size * 1.2f;
        }

        int id = update.Reserve();
        var matrix = string.Join(' ', Appearance.Turned(rotate).Select(Appearance.Number));
        update.PutStream(id, "/Type /XObject /Subtype /Form"
            + $" /BBox [0 0 {Appearance.Number(width)} {Appearance.Number(height)}] /Matrix [{matrix}]"
            + " /Resources << /Font << /F << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> >> >>",
            Encoding.ASCII.GetBytes(pen.ToString()));
        return id;
    }

    /// <summary>The objects of one incremental update, and how they are written.</summary>
    private sealed class Update(Pdf pdf, PdfEncryption? encryption, int next)
    {
        private readonly SortedDictionary<int, (int Generation, byte[] Body)> _objects = [];
        private readonly Dictionary<int, int> _generations = [];

        /// <summary>The number of an object about to be rewritten, noting the generation its strings are encrypted for.</summary>
        public int Owner(uint o)
        {
            int id = pdf.Id(o);
            if (id != 0) _generations[id] = pdf.Generation(o);
            return id;
        }

        private int _next = next;

        public int Reserve() => _next++;

        public void Put(int id, string body) => _objects[id] = (0, Latin1.GetBytes(body));

        public void Replace(uint o, string body) => _objects[pdf.Id(o)] = (pdf.Generation(o), Latin1.GetBytes(body));

        public void PutStream(int id, string entries, byte[] data)
        {
            if (encryption is not null) data = encryption.EncryptStream(id, 0, data);
            _objects[id] = (0, [.. Latin1.GetBytes($"<< {entries} /Length {data.Length} >>\nstream\n"), .. data, .. "\nendstream"u8]);
        }

        /// <summary>A text string for a new object, encrypted as that object's strings are.</summary>
        public string Text(int owner, string value)
        {
            byte[] bytes = value.All(char.IsAscii) ? Encoding.ASCII.GetBytes(value) : [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(value)];
            return Hex(owner, 0, bytes);
        }

        private string Hex(int owner, int generation, byte[] bytes) =>
            "<" + Convert.ToHexString(encryption?.EncryptString(owner, generation, bytes) ?? bytes) + ">";

        /// <summary>
        /// A value as it is written inside object <paramref name="owner"/>: references stay references, and
        /// strings, which qpdf hands over decrypted, are encrypted again.
        /// </summary>
        public string Value(uint o, int owner, int depth = 0)
        {
            if (depth > 64) throw new QpdfException("nested too deeply");
            if (pdf.IsIndirect(o)) return Reference(pdf, o);
            if (pdf.IsString(o)) return Hex(owner, _generations.GetValueOrDefault(owner), pdf.Bytes(o));
            if (pdf.IsArray(o))
                return "[ " + string.Concat(Enumerable.Range(0, pdf.Count(o)).Select(i => Value(pdf.Item(o, i), owner, depth + 1) + " ")) + "]";
            if (pdf.IsDictionary(o))
                return "<<" + string.Concat(pdf.Keys(o).Select(k => $" {NameToken(k)} {Value(pdf.Get(o, k), owner, depth + 1)}")) + " >>";
            return pdf.Unparse(o);
        }



        /// <summary>A dictionary with some entries set and the rest as they were.</summary>
        public string Dictionary(uint dictionary, int owner, params (string Key, string Value)[] changes)
        {
            var result = new StringBuilder("<<");
            foreach (var key in pdf.Keys(dictionary))
                if (changes.All(c => c.Key != key))
                    result.Append(' ').Append(NameToken(key)).Append(' ').Append(Value(pdf.Get(dictionary, key), owner, 1));
            foreach (var (key, value) in changes) result.Append(' ').Append(key).Append(' ').Append(value);
            return result.Append(" >>").ToString();
        }


        private static string NameToken(string name)
        {
            var result = new StringBuilder("/");
            foreach (var b in Encoding.UTF8.GetBytes(name[1..]))
                result.Append(b is > 32 and < 127 && !"()<>[]{}/%#".Contains((char)b) ? ((char)b).ToString() : $"#{b:X2}");
            return result.ToString();
        }

        /// <returns>The original with the update after it, or null when the original's end cannot be understood.</returns>
        public byte[]? Append(byte[] original, uint trailer)
        {
            int keyword = original.AsSpan().LastIndexOf("startxref"u8);
            if (keyword < 0) return null;
            var after = Latin1.GetString(original.AsSpan(keyword + 9, Math.Min(64, original.Length - keyword - 9)))
                .TrimStart().Split(['\r', '\n', ' ', '%'], 2)[0];
            if (!long.TryParse(after, NumberStyles.None, CultureInfo.InvariantCulture, out long previous) || previous >= original.Length) return null;
            bool table = original.AsSpan((int)previous).StartsWith("xref"u8); // otherwise it is a cross-reference stream

            var file = new MemoryStream(original.Length + ReservedBytes * 3);
            file.Write(original);
            void Write(string s) => file.Write(Latin1.GetBytes(s));
            Write("\n");

            var offsets = new SortedDictionary<int, (long Offset, int Generation)>();
            foreach (var (id, (generation, body)) in _objects)
            {
                offsets[id] = (file.Position, generation);
                Write($"{id} {generation} obj\n");
                file.Write(body);
                Write("\nendobj\n");
            }

            // The trailer of an encrypted file goes on saying how it is encrypted. Its ID is not encrypted.
            var keys = new StringBuilder($"/Root {Reference(pdf, pdf.Root)} /Prev {previous}");
            if (pdf.Has(trailer, "/Info") && pdf.IsIndirect(pdf.Get(trailer, "/Info"))) keys.Append($" /Info {Reference(pdf, pdf.Get(trailer, "/Info"))}");
            if (pdf.Has(trailer, "/Encrypt"))
            {
                var encrypt = pdf.Get(trailer, "/Encrypt");
                if (!pdf.IsIndirect(encrypt)) return null;
                keys.Append($" /Encrypt {Reference(pdf, encrypt)}");
            }
            if (pdf.Has(trailer, "/ID") && pdf.Count(pdf.Get(trailer, "/ID")) > 0)
                keys.Append($" /ID [ <{Convert.ToHexString(pdf.Bytes(pdf.Item(pdf.Get(trailer, "/ID"), 0)))}> <{Convert.ToHexString(RandomNumberGenerator.GetBytes(16))}> ]");

            long start = file.Position;
            if (table)
            {
                Write("xref\n0 1\n0000000000 65535 f \n");
                foreach (var run in Runs(offsets.Keys))
                {
                    Write($"{run[0]} {run.Count}\n");
                    foreach (var id in run) Write($"{offsets[id].Offset:D10} {offsets[id].Generation:D5} n \n");
                }
                Write($"trailer\n<< /Size {_next} {keys} >>\n");
            }
            else
            {
                int self = _next++;
                offsets[self] = (start, 0);
                var index = string.Join(' ', Runs(offsets.Keys).Select(run => $"{run[0]} {run.Count}"));
                var entries = new MemoryStream();
                foreach (var (offset, generation) in offsets.Values)
                {
                    entries.WriteByte(1);
                    for (int shift = 24; shift >= 0; shift -= 8) entries.WriteByte((byte)(offset >> shift));
                    entries.WriteByte((byte)(generation >> 8));
                    entries.WriteByte((byte)generation);
                }
                Write($"{self} 0 obj\n<< /Type /XRef /Size {_next} /W [1 4 2] /Index [{index}] /Length {entries.Length} {keys} >>\nstream\n");
                file.Write(entries.ToArray());
                Write("\nendstream\nendobj\n");
            }
            Write($"startxref\n{start}\n%%EOF\n");
            return file.ToArray();
        }

        private static List<List<int>> Runs(IEnumerable<int> ids)
        {
            var runs = new List<List<int>>();
            foreach (var id in ids)
            {
                if (runs.Count == 0 || runs[^1][^1] + 1 != id) runs.Add([]);
                runs[^1].Add(id);
            }
            return runs;
        }
    }
}
