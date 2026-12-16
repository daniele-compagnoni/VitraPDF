using System.Text;
using VitraPdf.Core;

namespace VitraPdf.Qpdf;

/// <summary>Cropping, page numbers, watermarks and smaller pictures, applied to a document about to be written.</summary>
internal static class Finisher
{
    public static void Apply(Qpdf pdf, Finish finish, IPictureShrinker? shrinker)
    {
        int count = pdf.PageCount;
        if (finish.Crop is { } crop)
        {
            if (!crop.IsUsable) throw new QpdfException("Nothing would be left of the page.");
            foreach (int i in crop.Pages ?? Enumerable.Range(0, count).ToArray())
                if (i >= 0 && i < count) Cut(pdf, pdf.Page(i), crop);
        }

        var lines = finish.Lines?.Where(l => !string.IsNullOrWhiteSpace(l.Text)).ToArray() ?? [];
        var mark = finish.Watermark is { } w && !string.IsNullOrWhiteSpace(w.Text) ? w : null;
        if (lines.Length > 0 || mark is not null)
        {
            int pages = count + finish.FirstNumber - 1;
            for (int i = 0; i < count; i++)
            {
                var here = finish.SkipFirst && i == 0 ? [] : lines;
                if (here.Length == 0 && mark is null) continue;
                var page = pdf.Page(i);
                Draw(pdf, page, here, mark, i + finish.FirstNumber, pages);
            }
        }

        if (finish.Compress is Compression.Balanced or Compression.Small && shrinker is not null)
            Pictures.Shrink(pdf, finish.Compress.Value, shrinker);
    }

    private static void Cut(Qpdf pdf, uint page, Crop crop)
    {
        var space = Annotations.Space(pdf, page);
        var box = space.ToUser(new NormRect(crop.Left, crop.Top, 1 - crop.Right, 1 - crop.Bottom));
        pdf.Set(page, "/CropBox", pdf.Parse($"[{string.Join(' ', box.Select(Appearance.Number))}]"));
        // These would otherwise reach outside what is now the page.
        foreach (var key in new[] { "/TrimBox", "/BleedBox", "/ArtBox" })
            if (pdf.Has(page, key)) pdf.Remove(page, key);
    }

    /// <summary>
    /// Draws over a page, in a form of its own whose coordinates are the page as it is shown: origin
    /// bottom left, upright whatever the page's rotation.
    /// </summary>
    private static void Draw(Qpdf pdf, uint page, IReadOnlyList<PageLine> lines, Watermark? mark, int number, int pages)
    {
        var space = Annotations.Space(pdf, page);
        var shown = space.Shown;
        float width = shown.Width, height = shown.Height;

        var content = new StringBuilder();
        if (mark is not null)
        {
            // As large as fits along the diagonal, or across the page.
            double angle = mark.Diagonal ? Math.Atan2(height, width) : 0;
            float room = (float)(mark.Diagonal ? Math.Sqrt(width * width + height * height) * 0.7 : width * 0.8);
            float size = Math.Min(room / Math.Max(Appearance.Measure(mark.Text, Appearance.Bold, 1), 0.01f), Math.Min(width, height) * 0.3f);
            float wide = Appearance.Measure(mark.Text, Appearance.Bold, size);
            float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
            content.Append("q /G gs 0.5 g ")
                .Append(string.Join(' ', new[] { cos, sin, -sin, cos, width / 2, height / 2 }.Select(Appearance.Number))).Append(" cm\n")
                .Append(Words("B", -wide / 2, -size * 0.36f, size, mark.Text)).Append("Q\n");
        }
        foreach (var line in lines)
        {
            var text = Finish.Fill(line.Text, number, pages);
            float size = Finish.LineSize, wide = Appearance.Measure(text, Appearance.Regular, size);
            float margin = Math.Min(Finish.LineMargin, height / 12);
            float x = line.At switch
            {
                Corner.TopLeft or Corner.BottomLeft => margin,
                Corner.TopRight or Corner.BottomRight => width - margin - wide,
                _ => (width - wide) / 2,
            };
            float y = line.At <= Corner.TopRight ? height - margin - size * 0.7f : margin;
            content.Append("0 g ").Append(Words("R", x, y, size, text));
        }

        var form = pdf.NewStream(Encoding.ASCII.GetBytes(content.ToString()));
        var about = pdf.StreamDictionary(form);
        pdf.Set(about, "/Type", pdf.NewName("/XObject"));
        pdf.Set(about, "/Subtype", pdf.NewName("/Form"));
        pdf.Set(about, "/BBox", pdf.Parse($"[0 0 {Appearance.Number(width)} {Appearance.Number(height)}]"));
        var (ox, oy) = space.ToUser(0, 1);
        var (rx, ry) = space.ToUser(1, 1);
        var (tx, ty) = space.ToUser(0, 0);
        float[] matrix = [(rx - ox) / width, (ry - oy) / width, (tx - ox) / height, (ty - oy) / height, ox, oy];
        pdf.Set(about, "/Matrix", pdf.Parse($"[{string.Join(' ', matrix.Select(Appearance.Number))}]"));
        var alpha = Appearance.Number(Math.Clamp(mark?.Opacity ?? 1, 0.02f, 1));
        pdf.Set(about, "/Resources", pdf.Parse(
            "<< /Font << /R << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"
            + " /B << /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >> >>"
            + $" /ExtGState << /G << /ca {alpha} /CA {alpha} >> >> >>"));

        // The page's resources may be shared with other pages, so this one gets its own.
        var resources = pdf.Has(page, "/Resources") ? pdf.Copy(pdf.Get(page, "/Resources")) : pdf.NewDictionary();
        var objects = pdf.Has(resources, "/XObject") ? pdf.Copy(pdf.Get(resources, "/XObject")) : pdf.NewDictionary();
        int free = 0;
        while (pdf.Has(objects, $"/VPFinish{free}")) free++;
        pdf.Set(objects, $"/VPFinish{free}", form);
        pdf.Set(resources, "/XObject", objects);
        pdf.Set(page, "/Resources", resources);

        // What the page draws is fenced off, so whatever state it leaves behind does not reach the form.
        var contents = pdf.NewArray();
        pdf.Append(contents, pdf.NewStream("q\n"u8.ToArray()));
        if (pdf.Has(page, "/Contents"))
        {
            var old = pdf.Get(page, "/Contents");
            if (pdf.IsArray(old))
                for (int i = 0; i < pdf.Count(old); i++) pdf.Append(contents, pdf.Item(old, i));
            else pdf.Append(contents, old);
        }
        pdf.Append(contents, pdf.NewStream(Encoding.ASCII.GetBytes($"\nQ\nq /VPFinish{free} Do Q\n")));
        pdf.Set(page, "/Contents", contents);
    }

    private static string Words(string font, float x, float y, float size, string text)
    {
        var codes = WinAnsi.Encode(text) ?? throw new QpdfException("These words cannot be written in the standard font.");
        return $"BT /{font} {Appearance.Number(size)} Tf {Appearance.Number(x)} {Appearance.Number(y)} Td <{Convert.ToHexString(codes)}> Tj ET\n";
    }

    private static class Pictures
    {
        public static void Shrink(Qpdf pdf, Compression how, IPictureShrinker shrinker)
        {
            (int dpi, int quality) = how == Compression.Small ? (110, 60) : (170, 76);

            // Where a picture is drawn, and how large, is not worked out. It is taken to fill its page at most.
            var found = new Dictionary<int, (uint Image, float Side)>();
            for (int i = 0; i < pdf.PageCount; i++)
            {
                var page = pdf.Page(i);
                var shown = Annotations.Space(pdf, page).Shown;
                if (pdf.Has(page, "/Resources"))
                    Collect(pdf, pdf.Get(page, "/Resources"), Math.Max(shown.Width, shown.Height), found, [], 0);
            }

            foreach (var (image, side) in found.Values)
            {
                int longest = Math.Max((int)(side / 72 * dpi), 64);
                Replace(pdf, image, longest, quality, shrinker);
            }
        }

        private static void Collect(Qpdf pdf, uint resources, float side, Dictionary<int, (uint, float)> found, HashSet<int> forms, int depth)
        {
            if (depth > 12 || !pdf.Has(resources, "/XObject")) return;
            var objects = pdf.Get(resources, "/XObject");
            foreach (var key in pdf.Keys(objects))
            {
                var item = pdf.Get(objects, key);
                if (!pdf.IsStream(item)) continue;
                var about = pdf.StreamDictionary(item);
                var subtype = pdf.Has(about, "/Subtype") ? pdf.Name(pdf.Get(about, "/Subtype")) : "";
                int id = pdf.Id(item);
                if (subtype == "/Image")
                {
                    if (!found.TryGetValue(id, out var had) || had.Item2 < side) found[id] = (item, side);
                }
                else if (subtype == "/Form" && forms.Add(id) && pdf.Has(about, "/Resources"))
                    Collect(pdf, pdf.Get(about, "/Resources"), side, found, forms, depth + 1);
            }
        }

        private static void Replace(Qpdf pdf, uint image, int longest, int quality, IPictureShrinker shrinker)
        {
            var about = pdf.StreamDictionary(image);
            long Whole(string key) => pdf.Has(about, key) ? pdf.Int(pdf.Get(about, key)) : 0;

            int width = (int)Whole("/Width"), height = (int)Whole("/Height");
            if (width <= 0 || height <= 0 || (long)width * height > 120_000_000 || Whole("/BitsPerComponent") != 8) return;
            // Masks by colour and remapped values depend on exact samples, which JPEG does not keep.
            if (pdf.Has(about, "/ImageMask") || pdf.Has(about, "/Decode") || pdf.Has(about, "/Mask") || pdf.Has(about, "/SMaskInData")) return;
            if (pdf.Has(about, "/SMask") && pdf.Has(pdf.StreamDictionary(pdf.Get(about, "/SMask")), "/Matte")) return;

            int channels = Channels(pdf, about);
            if (channels == 0) return;
            var filter = Filter(pdf, about);
            bool jpeg = filter == "/DCTDecode";
            if (!jpeg && filter is not ("/FlateDecode" or "")) return;

            var stored = pdf.RawStreamData(image);
            if (stored.Length < 16 * 1024) return;
            byte[] data = stored;
            if (!jpeg)
            {
                data = pdf.StreamData(image);
                if (data.Length != (long)width * height * channels) return;
            }

            if (shrinker.Shrink(new PictureData(data, jpeg, width, height, channels), longest, quality) is not { } made) return;
            // Exact pixels are only given up for a large gain: line art and screenshots suffer as JPEGs.
            if (made.Jpeg.Length > stored.Length * (jpeg ? 0.9 : 0.5)) return;

            pdf.ReplaceStreamData(image, made.Jpeg, "/DCTDecode");
            pdf.Set(about, "/Width", pdf.NewInt(made.Width));
            pdf.Set(about, "/Height", pdf.NewInt(made.Height));
            if (made.Channels != channels) pdf.Set(about, "/ColorSpace", pdf.NewName(made.Channels == 1 ? "/DeviceGray" : "/DeviceRGB"));
        }

        /// <returns>1 for grey, 3 for colour, 0 for anything that is left alone.</returns>
        private static int Channels(Qpdf pdf, uint about)
        {
            if (!pdf.Has(about, "/ColorSpace")) return 0;
            var space = pdf.Get(about, "/ColorSpace");
            if (pdf.IsName(space))
                return pdf.Name(space) switch { "/DeviceGray" => 1, "/DeviceRGB" => 3, _ => 0 };
            if (pdf.Count(space) != 2 || pdf.Name(pdf.Item(space, 0)) != "/ICCBased") return 0;
            var profile = pdf.Item(space, 1);
            if (!pdf.IsStream(profile)) return 0;
            var about2 = pdf.StreamDictionary(profile);
            long n = pdf.Has(about2, "/N") ? pdf.Int(pdf.Get(about2, "/N")) : 0;
            return n is 1 or 3 ? (int)n : 0;
        }

        /// <returns>The one filter, "" for none, or "?" for several.</returns>
        private static string Filter(Qpdf pdf, uint about)
        {
            if (!pdf.Has(about, "/Filter")) return "";
            var filter = pdf.Get(about, "/Filter");
            if (pdf.IsName(filter)) return pdf.Name(filter);
            return pdf.Count(filter) switch { 0 => "", 1 => pdf.Name(pdf.Item(filter, 0)), _ => "?" };
        }
    }
}
