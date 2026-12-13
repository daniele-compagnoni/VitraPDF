using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;

// Our own signer: qpdf reads the structure, we append an incremental update,
// and .NET's SignedCms produces the signature. The original bytes are never touched.
internal static class OwnSigner
{
    private const int SignatureBytes = 16 * 1024; // room reserved for the CMS blob
    private static readonly Encoding Latin1 = Encoding.Latin1;

    public static byte[] Sign(byte[] original, string path, X509Certificate2 certificate, string reason, bool visible = false)
    {
        using var pdf = Qpdf.Open(path);
        _ = pdf.PageCount;
        if (pdf.Warnings() > 0) throw new InvalidOperationException("damaged file: refusing to sign");
        if (pdf.IsEncrypted) throw new NotSupportedException("encrypted files are not handled by this writer");

        var trailer = pdf.Trailer;
        int next = (int)pdf.Int(pdf.Get(trailer, "/Size"));
        var objects = new SortedDictionary<int, (int Generation, string Body)>();
        int New(string body)
        {
            objects[next] = (0, body);
            return next++;
        }

        // The signature itself, with space to be filled in afterwards.
        var date = DateTimeOffset.Now.ToString("yyyyMMddHHmmsszzz", CultureInfo.InvariantCulture).Replace(":", "'") + "'";
        int signature = New(
            "<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /ETSI.CAdES.detached"
            + $" /M (D:{date}) /Reason {TextString(reason)}"
            + " /ByteRange [0 0000000000 0000000000 0000000000]"
            + $" /Contents <{new string('0', SignatureBytes * 2)}> >>");

        // An invisible field, or a box with a line of text.
        var page = pdf.Page(0);
        var appearance = "";
        if (visible)
        {
            var drawing = $"0.18 0.29 0.56 RG 0.5 0.5 219 39 re S BT /F 10 Tf 0 g 8 16 Td (Digitally signed: VitraPDF test) Tj ET";
            int form = New($"<< /Type /XObject /Subtype /Form /BBox [0 0 220 40] /Resources << /Font << /F << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> /Length {drawing.Length} >>\nstream\n{drawing}\nendstream");
            appearance = $" /AP << /N {form} 0 R >>";
        }

        var catalog = pdf.Root;
        bool hasForm = pdf.Has(catalog, "/AcroForm");
        var acroForm = hasForm ? pdf.Get(catalog, "/AcroForm") : 0;
        var fields = new List<string>();
        var names = new HashSet<string>();
        if (hasForm && pdf.Has(acroForm, "/Fields"))
        {
            var array = pdf.Get(acroForm, "/Fields");
            for (int i = 0; i < pdf.Count(array); i++)
            {
                var field = pdf.Item(array, i);
                fields.Add(pdf.Reference(field));
                if (pdf.Has(field, "/T")) names.Add(pdf.Utf8(pdf.Get(field, "/T")));
            }
        }
        int number = 1;
        while (names.Contains($"Signature{number}")) number++;

        var rect = visible ? $"[{36 + (number - 1) * 230} 36 {256 + (number - 1) * 230} 76]" : "[0 0 0 0]";
        int widget = New(
            $"<< /Type /Annot /Subtype /Widget /FT /Sig /T (Signature{number}) /V {signature} 0 R"
            + $" /F 132 /Rect {rect} /P {pdf.Id(page)} 0 R{appearance} >>");

        // Replace the page so it lists the new widget.
        var annotations = new List<string>();
        if (pdf.Has(page, "/Annots"))
        {
            var array = pdf.Get(page, "/Annots");
            for (int i = 0; i < pdf.Count(array); i++) annotations.Add(pdf.Reference(pdf.Item(array, i)));
        }
        annotations.Add($"{widget} 0 R");
        objects[pdf.Id(page)] = (pdf.Generation(page), Dictionary(pdf, page, ("/Annots", $"[ {string.Join(' ', annotations)} ]")));

        // Register the field in the form, wherever the form lives.
        fields.Add($"{widget} 0 R");
        (string, string)[] formChanges = [("/Fields", $"[ {string.Join(' ', fields)} ]"), ("/SigFlags", "3")];
        if (hasForm && pdf.Id(acroForm) != 0)
        {
            objects[pdf.Id(acroForm)] = (pdf.Generation(acroForm), Dictionary(pdf, acroForm, formChanges));
        }
        else
        {
            var form = hasForm ? Dictionary(pdf, acroForm, formChanges) : $"<< /Fields [ {widget} 0 R ] /SigFlags 3 >>";
            objects[pdf.Id(catalog)] = (pdf.Generation(catalog), Dictionary(pdf, catalog, ("/AcroForm", form)));
        }

        var output = Append(original, pdf, trailer, objects, next);
        Seal(output, certificate);
        return output;
    }

    private static byte[] Append(byte[] original, Qpdf pdf, uint trailer, SortedDictionary<int, (int Generation, string Body)> objects, int next)
    {
        var text = Latin1.GetString(original);
        int keyword = text.LastIndexOf("startxref", StringComparison.Ordinal);
        long previous = long.Parse(text[(keyword + 9)..].TrimStart().Split(['\r', '\n', ' '], 2)[0], CultureInfo.InvariantCulture);
        bool table = text.AsSpan((int)previous).StartsWith("xref"); // otherwise it is a cross-reference stream

        var file = new MemoryStream();
        file.Write(original);
        void Write(string s) => file.Write(Latin1.GetBytes(s));
        Write("\n");

        var offsets = new SortedDictionary<int, (long Offset, int Generation)>();
        foreach (var (id, (generation, body)) in objects)
        {
            offsets[id] = (file.Position, generation);
            Write($"{id} {generation} obj\n{body}\nendobj\n");
        }

        var keys = new StringBuilder($"/Root {pdf.Reference(pdf.Root)} /Prev {previous}");
        if (pdf.Has(trailer, "/Info")) keys.Append($" /Info {pdf.Reference(pdf.Get(trailer, "/Info"))}");
        if (pdf.Has(trailer, "/ID"))
            keys.Append($" /ID [ {pdf.Unparse(pdf.Item(pdf.Get(trailer, "/ID"), 0))} <{Convert.ToHexString(RandomNumberGenerator.GetBytes(16))}> ]");

        long start = file.Position;
        if (table)
        {
            Write("xref\n0 1\n0000000000 65535 f \n");
            foreach (var run in Runs(offsets.Keys))
            {
                Write($"{run[0]} {run.Count}\n");
                foreach (var id in run) Write($"{offsets[id].Offset:D10} {offsets[id].Generation:D5} n \n");
            }
            Write($"trailer\n<< /Size {next} {keys} >>\n");
        }
        else
        {
            int self = next++;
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
            Write($"{self} 0 obj\n<< /Type /XRef /Size {next} /W [1 4 2] /Index [{index}] /Length {entries.Length} {keys} >>\nstream\n");
            file.Write(entries.ToArray());
            Write("\nendstream\nendobj\n");
        }
        Write($"startxref\n{start}\n%%EOF\n");
        return file.ToArray();
    }

    /// <summary>Fills in the byte range, then signs everything except the signature's own hex string.</summary>
    private static void Seal(byte[] file, X509Certificate2 certificate)
    {
        var text = Latin1.GetString(file);
        int contents = text.LastIndexOf("/Contents <", StringComparison.Ordinal) + "/Contents ".Length;
        int after = contents + SignatureBytes * 2 + 2;
        int range = text.LastIndexOf("/ByteRange [0 ", StringComparison.Ordinal) + "/ByteRange ".Length;
        Latin1.GetBytes($"[0 {contents:D10} {after:D10} {file.Length - after:D10}]").CopyTo(file, range);

        var signed = new byte[contents + file.Length - after];
        file.AsSpan(0, contents).CopyTo(signed);
        file.AsSpan(after).CopyTo(signed.AsSpan(contents));

        var cms = new SignedCms(new ContentInfo(signed), detached: true);
        var signer = new CmsSigner(certificate) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"), IncludeOption = X509IncludeOption.WholeChain };
        signer.SignedAttributes.Add(SigningCertificateV2(certificate)); // required by PAdES
        cms.ComputeSignature(signer, silent: false);
        var encoded = cms.Encode();
        if (encoded.Length > SignatureBytes) throw new InvalidOperationException("signature larger than the reserved space");
        Latin1.GetBytes(Convert.ToHexString(encoded)).CopyTo(file, contents + 1);
    }

    private static AsnEncodedData SigningCertificateV2(X509Certificate2 certificate)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
            writer.WriteOctetString(SHA256.HashData(certificate.RawData));
        return new AsnEncodedData(new Oid("1.2.840.113549.1.9.16.2.47"), writer.Encode());
    }

    /// <summary>A dictionary rewritten key by key, keeping references as references.</summary>
    private static string Dictionary(Qpdf pdf, uint dictionary, params (string Key, string Value)[] changes)
    {
        var result = new StringBuilder("<<");
        foreach (var key in pdf.Keys(dictionary))
            if (changes.All(c => c.Key != key))
                result.Append(' ').Append(Name(key)).Append(' ').Append(pdf.Reference(pdf.Get(dictionary, key)));
        foreach (var (key, value) in changes) result.Append(' ').Append(key).Append(' ').Append(value);
        return result.Append(" >>").ToString();
    }

    private static string Name(string name)
    {
        var result = new StringBuilder("/");
        foreach (var b in Encoding.UTF8.GetBytes(name[1..]))
            result.Append(b is > 32 and < 127 && !"()<>[]{}/%#".Contains((char)b) ? ((char)b).ToString() : $"#{b:X2}");
        return result.ToString();
    }

    private static string TextString(string value) => "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(value)) + ">";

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
