using System.Globalization;
using System.Text;
using VitraPdf.Core;

namespace VitraPdf.Qpdf;

/// <summary>Reading and writing what sits on pages: annotations and the boxes of form fields.</summary>
internal static class Annotations
{
    private const int Hidden = 2, NoView = 32, Print = 4, NoZoom = 8, NoRotate = 16;

    // Field flags.
    private const int ReadOnly = 1, Multiline = 1 << 12, Password = 1 << 13, Radio = 1 << 15, Pushbutton = 1 << 16,
        Combo = 1 << 17, Edit = 1 << 18;

    // ---- small helpers ----

    private static uint? Find(Qpdf pdf, uint dictionary, string key) => pdf.Has(dictionary, key) ? pdf.Get(dictionary, key) : null;

    private static string Subtype(Qpdf pdf, uint annotation) => Find(pdf, annotation, "/Subtype") is { } s ? pdf.Name(s) : "";

    private static string TextOf(Qpdf pdf, uint dictionary, string key) => Find(pdf, dictionary, key) is { } t ? pdf.Utf8(t) : "";

    private static float[] Numbers(Qpdf pdf, uint dictionary, string key)
    {
        if (Find(pdf, dictionary, key) is not { } array) return [];
        var numbers = new float[pdf.Count(array)];
        for (int i = 0; i < numbers.Length; i++) numbers[i] = pdf.Number(pdf.Item(array, i));
        return numbers;
    }

    private static uint Array(Qpdf pdf, IEnumerable<float> numbers) =>
        pdf.Parse($"[{string.Join(' ', numbers.Select(Appearance.Number))}]");

    private static uint[] Items(Qpdf pdf, uint array)
    {
        var items = new uint[pdf.Count(array)];
        for (int i = 0; i < items.Length; i++) items[i] = pdf.Item(array, i);
        return items;
    }

    /// <summary>The annotations of a page, in the order it lists them.</summary>
    public static uint[] Of(Qpdf pdf, uint page) => Find(pdf, page, "/Annots") is { } array ? Items(pdf, array) : [];

    /// <summary>The part of a page that is shown. Inherited attributes must have been pushed to the page.</summary>
    public static PageSpace Space(Qpdf pdf, uint page)
    {
        var media = Numbers(pdf, page, "/MediaBox");
        if (media.Length != 4) media = [0, 0, 612, 792];
        var crop = Numbers(pdf, page, "/CropBox");
        float left = Math.Min(media[0], media[2]), right = Math.Max(media[0], media[2]);
        float bottom = Math.Min(media[1], media[3]), top = Math.Max(media[1], media[3]);
        if (crop.Length == 4)
        {
            left = Math.Max(left, Math.Min(crop[0], crop[2]));
            right = Math.Min(right, Math.Max(crop[0], crop[2]));
            bottom = Math.Max(bottom, Math.Min(crop[1], crop[3]));
            top = Math.Min(top, Math.Max(crop[1], crop[3]));
        }
        int rotate = Find(pdf, page, "/Rotate") is { } r ? (int)(pdf.Int(r) / 90) & 3 : 0;
        return new PageSpace(left, bottom, Math.Max(right - left, 1), Math.Max(top - bottom, 1), rotate);
    }

    // ---- reading ----

    /// <summary>Every page's annotations and form boxes, as source 0.</summary>
    public static PageMarks Read(Qpdf pdf)
    {
        pdf.PushInheritedAttributes();
        var marks = new List<Mark>();
        var boxes = new List<FormBox>();
        for (int p = 0; p < pdf.PageCount; p++)
        {
            var page = pdf.Page(p);
            var space = Space(pdf, page);
            var annotations = Of(pdf, page);
            for (int i = 0; i < annotations.Length; i++)
            {
                var annotation = annotations[i];
                if (!pdf.IsDictionary(annotation)) continue;
                var subtype = Subtype(pdf, annotation);
                if (subtype == "/Widget")
                {
                    if (Box(pdf, annotation, new PageRef(0, p), i, space) is { } box) boxes.Add(box);
                }
                else if (subtype is not ("/Link" or "/Popup" or ""))
                {
                    if (((Find(pdf, annotation, "/F") is { } f ? pdf.Int(f) : 0) & (Hidden | NoView)) != 0) continue;
                    marks.Add(ReadMark(pdf, annotation, subtype, new PageRef(0, p), i, space));
                }
            }
        }
        return new PageMarks(marks, boxes);
    }

    private static Mark ReadMark(Qpdf pdf, uint annotation, string subtype, PageRef page, int index, PageSpace space)
    {
        var kind = subtype switch
        {
            "/Highlight" => MarkKind.Highlight,
            "/Underline" => MarkKind.Underline,
            "/StrikeOut" => MarkKind.StrikeOut,
            "/Text" => MarkKind.Note,
            "/Ink" => MarkKind.Ink,
            "/Square" => MarkKind.Rectangle,
            "/Circle" => MarkKind.Ellipse,
            "/Line" => MarkKind.Line,
            "/FreeText" => MarkKind.Text,
            "/Stamp" => MarkKind.Stamp,
            _ => MarkKind.Other,
        };
        // Stamps of other programs are often pictures: they can be moved away, not redrawn as words.
        if (kind == MarkKind.Stamp && !pdf.Has(annotation, "/VPUpright")) kind = MarkKind.Other;
        if (kind == MarkKind.Stamp && pdf.Has(annotation, "/VPSignature")) kind = MarkKind.Signature;

        var rect = Numbers(pdf, annotation, "/Rect");
        var area = rect.Length == 4 ? space.FromUser(rect[0], rect[1], rect[2], rect[3]) : new NormRect(0, 0, 0, 0);

        var quads = new List<NormRect>();
        var points = Numbers(pdf, annotation, "/QuadPoints");
        for (int i = 0; i + 7 < points.Length; i += 8)
        {
            var corners = Enumerable.Range(0, 4).Select(n => space.FromUser(points[i + 2 * n], points[i + 2 * n + 1])).ToArray();
            quads.Add(new NormRect(corners.Min(c => c.U), corners.Min(c => c.V), corners.Max(c => c.U), corners.Max(c => c.V)));
        }

        var strokes = new List<IReadOnlyList<PagePoint>>();
        var pressures = new Queue<float>(Numbers(pdf, annotation, "/VPPressure"));
        PagePoint[] Points(float[] xy) => Enumerable.Range(0, xy.Length / 2).Select(n =>
        {
            var (u, v) = space.FromUser(xy[2 * n], xy[2 * n + 1]);
            return new PagePoint(u, v, pressures.Count > 0 ? pressures.Dequeue() : 0.5f);
        }).ToArray();
        if (Find(pdf, annotation, "/InkList") is { } ink)
            foreach (var stroke in Items(pdf, ink))
                strokes.Add(Points(Items(pdf, stroke).Select(pdf.Number).ToArray()));
        var line = Numbers(pdf, annotation, "/L");
        if (line.Length == 4)
        {
            strokes.Add(Points(line));
            if (Find(pdf, annotation, "/LE") is { } ends && pdf.Count(ends) == 2 && pdf.Name(pdf.Item(ends, 1)).Contains("Arrow"))
                kind = MarkKind.Arrow;
        }

        // Our ink, lines and arrows have room around them for the line's width: the points say where they are.
        if (strokes.Count > 0) area = Mark.Around(strokes.SelectMany(s => s));
        else if (quads.Count > 0)
            area = new NormRect(quads.Min(q => q.Left), quads.Min(q => q.Top), quads.Max(q => q.Right), quads.Max(q => q.Bottom));

        float width = 2;
        if (Find(pdf, annotation, "/BS") is { } border && Find(pdf, border, "/W") is { } w) width = pdf.Number(w);
        float fontSize = 12;
        int colour = Colour(Numbers(pdf, annotation, "/C"), kind == MarkKind.Highlight ? 0xFFD54F : 0x2F4B8F);
        if (kind == MarkKind.Text)
        {
            var (size, ink2) = Appearances(TextOf(pdf, annotation, "/DA"));
            fontSize = size > 0 ? size : 12;
            colour = ink2 ?? 0;
        }

        return new Mark(page, kind, area)
        {
            Existing = index,
            Quads = quads,
            Strokes = strokes,
            Colour = colour,
            Width = width,
            FontSize = fontSize,
            Opacity = Find(pdf, annotation, "/CA") is { } ca && pdf.IsNumber(ca) ? pdf.Number(ca) : 1,
            Text = TextOf(pdf, annotation, "/Contents"),
            Author = TextOf(pdf, annotation, "/T"),
            Upright = Find(pdf, annotation, "/VPUpright") is { } up ? (int)pdf.Int(up) & 3 : 0,
            Picture = kind == MarkKind.Note ? ReadPicture(pdf, annotation) : null,
        };
    }

    /// <returns>The picture kept with a note, or null when it has none or it cannot be read.</returns>
    private static SignaturePicture? ReadPicture(Qpdf pdf, uint annotation)
    {
        try
        {
            if (Find(pdf, annotation, "/VPImage") is not { } image || !pdf.IsStream(image)) return null;
            var about = pdf.StreamDictionary(image);
            if (Find(pdf, about, "/Width") is not { } width || Find(pdf, about, "/Height") is not { } height) return null;
            byte[]? alpha = null;
            if (Find(pdf, about, "/SMask") is { } mask && pdf.IsStream(mask)) alpha = pdf.StreamData(mask);
            return SignaturePicture.FromSamples((int)pdf.Int(width), (int)pdf.Int(height), pdf.StreamData(image), alpha);
        }
        catch (QpdfException)
        {
            return null;
        }
    }

    private static int Colour(float[] parts, int otherwise)
    {
        static int Byte(float value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 255);
        static int Rgb(float r, float g, float b) => Byte(r) << 16 | Byte(g) << 8 | Byte(b);
        return parts.Length switch
        {
            1 => Rgb(parts[0], parts[0], parts[0]),
            3 => Rgb(parts[0], parts[1], parts[2]),
            4 => Rgb((1 - parts[0]) * (1 - parts[3]), (1 - parts[1]) * (1 - parts[3]), (1 - parts[2]) * (1 - parts[3])),
            _ => otherwise,
        };
    }

    /// <summary>The size and colour a default appearance string asks for.</summary>
    private static (float Size, int? Colour) Appearances(string source)
    {
        float size = 0;
        int? colour = null;
        var operands = new List<float>();
        foreach (var part in source.Split((char[])[' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                operands.Add(number);
                continue;
            }
            if (part == "Tf" && operands.Count > 0) size = operands[^1];
            else if (part == "g" && operands.Count >= 1) colour = Colour([operands[^1]], 0);
            else if (part == "rg" && operands.Count >= 3) colour = Colour([.. operands.TakeLast(3)], 0);
            else if (part == "k" && operands.Count >= 4) colour = Colour([.. operands.TakeLast(4)], 0);
            operands.Clear();
        }
        return (size, colour);
    }

    // ---- fields ----

    /// <summary>The field a box belongs to: the box itself, or the nearest ancestor with a name.</summary>
    private static uint Field(Qpdf pdf, uint widget)
    {
        var field = widget;
        for (int depth = 0; depth < 32 && !pdf.Has(field, "/T") && pdf.Has(field, "/Parent"); depth++) field = pdf.Get(field, "/Parent");
        return field;
    }

    /// <summary>A field's full name, with its ancestors'.</summary>
    public static string FieldName(Qpdf pdf, uint widget)
    {
        var parts = new List<string>();
        var node = widget;
        for (int depth = 0; depth < 32; depth++)
        {
            if (pdf.Has(node, "/T")) parts.Add(pdf.Utf8(pdf.Get(node, "/T")));
            if (!pdf.Has(node, "/Parent")) break;
            node = pdf.Get(node, "/Parent");
        }
        parts.Reverse();
        return string.Join('.', parts);
    }

    private static uint? Inherited(Qpdf pdf, uint node, string key)
    {
        for (int depth = 0; depth < 32; depth++)
        {
            if (pdf.Has(node, key)) return pdf.Get(node, key);
            if (!pdf.Has(node, "/Parent")) break;
            node = pdf.Get(node, "/Parent");
        }
        return null;
    }

    private static int Flags(Qpdf pdf, uint widget) => Inherited(pdf, widget, "/Ff") is { } f ? (int)pdf.Int(f) : 0;

    private static FieldKind KindOf(Qpdf pdf, uint widget)
    {
        var type = Inherited(pdf, widget, "/FT") is { } t ? pdf.Name(t) : "";
        int flags = Flags(pdf, widget);
        return type switch
        {
            "/Tx" => FieldKind.Text,
            "/Btn" when (flags & Pushbutton) != 0 => FieldKind.Other,
            "/Btn" => (flags & Radio) != 0 ? FieldKind.Radio : FieldKind.Check,
            "/Ch" => (flags & Combo) != 0 ? FieldKind.Combo : FieldKind.List,
            _ => FieldKind.Other,
        };
    }

    /// <returns>The name, without its slash, of the state a check box's or radio button's box stands for.</returns>
    private static string OnState(Qpdf pdf, uint widget)
    {
        if (Find(pdf, widget, "/AP") is { } ap && Find(pdf, ap, "/N") is { } normal && pdf.IsDictionary(normal))
            foreach (var key in pdf.Keys(normal))
                if (key != "/Off") return key[1..];
        return "Yes";
    }

    private static FormBox? Box(Qpdf pdf, uint widget, PageRef page, int index, PageSpace space)
    {
        var rect = Numbers(pdf, widget, "/Rect");
        var flags = Find(pdf, widget, "/F") is { } f ? pdf.Int(f) : 0;
        if (rect.Length != 4 || (flags & (Hidden | NoView)) != 0) return null;

        var kind = KindOf(pdf, widget);
        int field = Flags(pdf, widget);
        var value = "";
        if (Inherited(pdf, widget, "/V") is { } v)
            value = pdf.IsString(v) ? pdf.Utf8(v)
                : pdf.IsName(v) ? pdf.Name(v)[1..]
                : pdf.Count(v) > 0 ? pdf.Utf8(pdf.Item(v, 0)) : "";
        if (kind is FieldKind.Check or FieldKind.Radio && value.Length == 0) value = "Off";

        var options = new List<string>();
        if (kind is FieldKind.Combo or FieldKind.List && Inherited(pdf, widget, "/Opt") is { } list)
            foreach (var item in Items(pdf, list))
                // Either the text, or a pair of what is stored and what is shown.
                options.Add(pdf.IsArray(item) && pdf.Count(item) == 2 ? pdf.Utf8(pdf.Item(item, 0)) : pdf.Utf8(item));

        return new FormBox(page, index, space.FromUser(rect[0], rect[1], rect[2], rect[3]), FieldName(pdf, widget), kind, value)
        {
            OnState = kind is FieldKind.Check or FieldKind.Radio ? OnState(pdf, widget) : "",
            Label = Inherited(pdf, widget, "/TU") is { } label ? pdf.Utf8(label) : "",
            ReadOnly = (field & ReadOnly) != 0,
            Multiline = kind == FieldKind.Text && (field & Multiline) != 0,
            Password = kind == FieldKind.Text && (field & Password) != 0,
            Editable = kind == FieldKind.Combo && (field & Edit) != 0,
            MaxLength = kind == FieldKind.Text && Inherited(pdf, widget, "/MaxLen") is { } max ? (int)pdf.Int(max) : 0,
            Options = options,
        };
    }

    // ---- writing annotations ----

    /// <param name="handles">The page's annotations by their position on the source page.</param>
    public static void Apply(Qpdf pdf, uint page, IReadOnlyDictionary<int, uint> handles, IEnumerable<Mark> marks, IEnumerable<MarkRef> removed)
    {
        var space = Space(pdf, page);
        var gone = removed.Where(r => handles.ContainsKey(r.Existing)).Select(r => pdf.Id(handles[r.Existing])).Where(id => id != 0).ToHashSet();
        var goneAt = removed.Select(r => r.Existing).Where(handles.ContainsKey).Select(i => handles[i]).ToHashSet();

        var added = new List<uint>();
        foreach (var mark in marks)
        {
            if (mark.Existing < 0) added.Add(New(pdf, page, space, mark));
            else if (handles.TryGetValue(mark.Existing, out var annotation)) Change(pdf, annotation, space, mark);
        }

        if (gone.Count + goneAt.Count + added.Count == 0) return;
        var left = pdf.NewArray();
        var all = Of(pdf, page);
        // Positions, for annotations written inline, which have no number of their own.
        var places = handles.Where(h => goneAt.Contains(h.Value)).Select(h => Unparsed(pdf, h.Value)).ToHashSet();
        foreach (var annotation in all)
        {
            int id = pdf.Id(annotation);
            if (id != 0 ? gone.Contains(id) : places.Contains(Unparsed(pdf, annotation))) continue;
            // What hangs from a removed annotation goes with it: its pop-up window and its replies.
            if (Find(pdf, annotation, "/Parent") is { } parent && Subtype(pdf, annotation) == "/Popup" && gone.Contains(pdf.Id(parent))) continue;
            if (Find(pdf, annotation, "/IRT") is { } replied && gone.Contains(pdf.Id(replied))) continue;
            pdf.Append(left, annotation);
        }
        foreach (var annotation in added) pdf.Append(left, annotation);
        pdf.Set(page, "/Annots", left);
    }

    private static string Unparsed(Qpdf pdf, uint annotation) => pdf.Unparse(annotation);

    private static string Now() => PdfDate.Format(DateTimeOffset.Now);

    private static uint New(Qpdf pdf, uint page, PageSpace space, Mark mark)
    {
        var subtype = mark.Kind switch
        {
            MarkKind.Highlight => "/Highlight",
            MarkKind.Underline => "/Underline",
            MarkKind.StrikeOut => "/StrikeOut",
            MarkKind.Note => "/Text",
            MarkKind.Ink => "/Ink",
            MarkKind.Rectangle => "/Square",
            MarkKind.Ellipse => "/Circle",
            MarkKind.Line or MarkKind.Arrow => "/Line",
            MarkKind.Text => "/FreeText",
            MarkKind.Stamp or MarkKind.Signature => "/Stamp",
            _ => throw new QpdfException("This kind of annotation cannot be added."),
        };
        var annotation = pdf.NewDictionary();
        pdf.Set(annotation, "/Type", pdf.NewName("/Annot"));
        pdf.Set(annotation, "/Subtype", pdf.NewName(subtype));
        pdf.Set(annotation, "/P", page);
        pdf.Set(annotation, "/NM", pdf.NewText(Guid.NewGuid().ToString("N")));
        pdf.Set(annotation, "/CreationDate", pdf.NewText(Now()));
        int flags = mark.Kind == MarkKind.Note ? Print | NoZoom | NoRotate : Print;
        pdf.Set(annotation, "/F", pdf.NewInt(flags));
        if (mark.Author.Length > 0) pdf.Set(annotation, "/T", pdf.NewText(mark.Author));
        if (mark.Kind == MarkKind.Note) pdf.Set(annotation, "/Name", pdf.NewName("/Comment"));
        Draw(pdf, annotation, space, mark);
        return pdf.Indirect(annotation);
    }

    private static void Change(Qpdf pdf, uint annotation, PageSpace space, Mark mark)
    {
        if (mark.Kind == MarkKind.Signature && mark.Picture is null)
        {
            // Its drawing is already in the file, and readers fit that to wherever the box now is.
            if (mark.Redraw) pdf.Set(annotation, "/Rect", Array(pdf, space.ToUser(mark.Area)));
            pdf.Set(annotation, "/M", pdf.NewText(Now()));
            return;
        }
        if (mark.Redraw && mark.Kind != MarkKind.Other)
        {
            Draw(pdf, annotation, space, mark);
            return;
        }
        pdf.Set(annotation, "/Contents", pdf.NewText(mark.Text));
        pdf.Remove(annotation, "/RC"); // the same comment as rich text, now out of date
        pdf.Set(annotation, "/M", pdf.NewText(Now()));
    }

    /// <summary>Writes everything about an annotation that its place, colour and words decide.</summary>
    private static void Draw(Qpdf pdf, uint annotation, PageSpace space, Mark mark)
    {
        var appearance = Appearance.Of(mark, space) ?? throw new QpdfException("These words cannot be drawn.");
        pdf.Set(annotation, "/Rect", Array(pdf, appearance.Rect));
        pdf.Set(annotation, "/Contents", pdf.NewText(mark.Text));
        pdf.Remove(annotation, "/RC");
        pdf.Set(annotation, "/M", pdf.NewText(Now()));

        float[] Rgb() => [(mark.Colour >> 16 & 255) / 255f, (mark.Colour >> 8 & 255) / 255f, (mark.Colour & 255) / 255f];
        // For free text the colour entry is the background, which is left clear; its words take theirs from /DA.
        if (mark.Kind == MarkKind.Text)
        {
            pdf.Remove(annotation, "/C");
            pdf.Set(annotation, "/DA", pdf.NewText($"{string.Join(' ', Rgb().Select(Appearance.Number))} rg /Helv {Appearance.Number(mark.FontSize)} Tf"));
        }
        else pdf.Set(annotation, "/C", Array(pdf, Rgb()));

        if (mark.Opacity < 1) pdf.Set(annotation, "/CA", pdf.Parse(Appearance.Number(mark.Opacity)));
        else pdf.Remove(annotation, "/CA");

        if (mark.IsMarkup)
        {
            var quads = mark.Quads.Count > 0 ? mark.Quads : [mark.Area];
            // The corners in the order readers expect: top left, top right, bottom left, bottom right.
            var points = quads.SelectMany(q => new[] { space.ToUser(q.Left, q.Top), space.ToUser(q.Right, q.Top), space.ToUser(q.Left, q.Bottom), space.ToUser(q.Right, q.Bottom) })
                .SelectMany(p => new[] { p.X, p.Y });
            pdf.Set(annotation, "/QuadPoints", Array(pdf, points));
        }

        if (mark.Kind is MarkKind.Ink or MarkKind.Rectangle or MarkKind.Ellipse or MarkKind.Line or MarkKind.Arrow)
            pdf.Set(annotation, "/BS", pdf.Parse($"<< /W {Appearance.Number(mark.Width)} >>"));

        if (mark.Kind == MarkKind.Ink)
        {
            var ink = pdf.NewArray();
            foreach (var stroke in mark.Strokes)
                pdf.Append(ink, Array(pdf, stroke.SelectMany(p =>
                {
                    var (x, y) = space.ToUser(p.X, p.Y);
                    return new[] { x, y };
                })));
            pdf.Set(annotation, "/InkList", ink);
            var pressures = mark.Strokes.SelectMany(s => s.Select(p => p.Pressure)).ToArray();
            if (pressures.Any(p => p != 0.5f)) pdf.Set(annotation, "/VPPressure", Array(pdf, pressures));
        }

        if (mark.Kind is MarkKind.Line or MarkKind.Arrow && mark.Strokes is [{ Count: >= 2 } ends, ..])
        {
            var (x1, y1) = space.ToUser(ends[0].X, ends[0].Y);
            var (x2, y2) = space.ToUser(ends[^1].X, ends[^1].Y);
            pdf.Set(annotation, "/L", Array(pdf, [x1, y1, x2, y2]));
            pdf.Set(annotation, "/LE", pdf.Parse(mark.Kind == MarkKind.Arrow ? "[/None /OpenArrow]" : "[/None /None]"));
        }

        if (mark.Kind is MarkKind.Text or MarkKind.Stamp or MarkKind.Signature) pdf.Set(annotation, "/VPUpright", pdf.NewInt(mark.Upright));
        if (mark.Kind == MarkKind.Signature) pdf.Set(annotation, "/VPSignature", pdf.Parse("true"));
        if (mark.Kind == MarkKind.Note) pdf.Set(annotation, "/VPUpright", pdf.NewInt(mark.Upright));
        // A note's picture is ours alone: other readers show the words and leave it be.
        if (mark.Kind == MarkKind.Note)
        {
            if (mark.Picture is { } picture) pdf.Set(annotation, "/VPImage", Image(pdf, picture));
            else pdf.Remove(annotation, "/VPImage");
        }

        var normal = pdf.NewDictionary();
        pdf.Set(normal, "/N", Form(pdf, appearance));
        pdf.Set(annotation, "/AP", normal);
        pdf.Remove(annotation, "/AS");
    }

    private static string FontResource(string name, string font) =>
        $"/Font << /{name} << /Type /Font /Subtype /Type1 /BaseFont /{font} /Encoding /WinAnsiEncoding >> >>";

    /// <returns>The new image, with its transparency as a mask.</returns>
    private static uint Image(Qpdf pdf, SignaturePicture picture)
    {
        uint Samples(byte[] data, string space)
        {
            var stream = pdf.NewFlateStream(data);
            var about = pdf.StreamDictionary(stream);
            pdf.Set(about, "/Type", pdf.NewName("/XObject"));
            pdf.Set(about, "/Subtype", pdf.NewName("/Image"));
            pdf.Set(about, "/Width", pdf.NewInt(picture.Width));
            pdf.Set(about, "/Height", pdf.NewInt(picture.Height));
            pdf.Set(about, "/ColorSpace", pdf.NewName(space));
            pdf.Set(about, "/BitsPerComponent", pdf.NewInt(8));
            return pdf.Indirect(stream);
        }
        var image = Samples(picture.Colour, "/DeviceRGB");
        pdf.Set(pdf.StreamDictionary(image), "/SMask", Samples(picture.Alpha, "/DeviceGray"));
        return image;
    }

    private static uint Form(Qpdf pdf, Appearance appearance)
    {
        var content = appearance.Content;
        var resources = new StringBuilder("<< ");
        if (appearance.Font is { } font) resources.Append(FontResource("F", font));
        if (appearance.Alpha < 1 || appearance.Multiply)
        {
            var alpha = Appearance.Number(appearance.Alpha);
            resources.Append($" /ExtGState << /G << /ca {alpha} /CA {alpha}{(appearance.Multiply ? " /BM /Multiply" : "")} >> >>");
            content = "/G gs\n" + content;
        }
        resources.Append(" >>");

        var form = pdf.NewStream(Encoding.ASCII.GetBytes(content));
        var about = pdf.StreamDictionary(form);
        pdf.Set(about, "/Type", pdf.NewName("/XObject"));
        pdf.Set(about, "/Subtype", pdf.NewName("/Form"));
        pdf.Set(about, "/BBox", Array(pdf, appearance.Box));
        pdf.Set(about, "/Matrix", Array(pdf, appearance.Matrix));
        var named = pdf.Parse(resources.ToString());
        if (appearance.Picture is { } picture)
        {
            var images = pdf.NewDictionary();
            pdf.Set(images, "/Im", Image(pdf, picture));
            pdf.Set(named, "/XObject", images);
        }
        pdf.Set(about, "/Resources", named);
        return form;
    }

    // ---- filling fields ----

    /// <summary>Sets field values and redraws the boxes that show them.</summary>
    /// <param name="boxes">Every box on the pages being written, with the name its field had in its source.</param>
    public static void Fill(Qpdf pdf, IReadOnlyList<(int Source, string Name, uint Widget)> boxes, IReadOnlyList<FieldValue> values)
    {
        bool filled = false;
        foreach (var value in values)
        {
            var widgets = boxes.Where(b => b.Source == value.Source && b.Name == value.Name).Select(b => b.Widget).ToArray();
            if (widgets.Length == 0) continue;
            filled = true;

            var field = Field(pdf, widgets[0]);
            var kind = KindOf(pdf, widgets[0]);
            if (kind is FieldKind.Check or FieldKind.Radio)
            {
                pdf.Set(field, "/V", pdf.NewName("/" + value.Value));
                foreach (var widget in widgets)
                {
                    if (!pdf.Has(widget, "/AP")) DrawToggle(pdf, widget, OnState(pdf, widget), kind == FieldKind.Radio);
                    pdf.Set(widget, "/AS", pdf.NewName(OnState(pdf, widget) == value.Value ? "/" + value.Value : "/Off"));
                }
            }
            else if (kind != FieldKind.Other)
            {
                pdf.Set(field, "/V", pdf.NewText(value.Value));
                if (kind != FieldKind.Text) pdf.Remove(field, "/I"); // which options were chosen, now out of date
                pdf.Remove(field, "/RV");
                foreach (var widget in widgets) DrawField(pdf, widget, kind, value.Value);
            }
        }

        if (!filled || !pdf.Has(pdf.Root, "/AcroForm")) return;
        var form = pdf.Get(pdf.Root, "/AcroForm");
        // An XML version of the form would be shown instead, with the old values.
        pdf.Remove(form, "/XFA");
    }

    /// <summary>Draws the text of a box anew. Words the standard font cannot show are left to the reader to draw.</summary>
    private static void DrawField(Qpdf pdf, uint widget, FieldKind kind, string value)
    {
        var rect = Numbers(pdf, widget, "/Rect");
        if (rect.Length != 4) return;
        if (!WinAnsi.CanShow(value))
        {
            pdf.Remove(widget, "/AP");
            if (pdf.Has(pdf.Root, "/AcroForm")) pdf.Set(pdf.Get(pdf.Root, "/AcroForm"), "/NeedAppearances", pdf.Parse("true"));
            return;
        }

        var look = Find(pdf, widget, "/MK");
        int rotate = look is { } mk && Find(pdf, mk, "/R") is { } r ? (int)(pdf.Int(r) / 90) & 3 : 0;
        float width = Math.Abs(rect[2] - rect[0]), height = Math.Abs(rect[3] - rect[1]);
        if ((rotate & 1) == 1) (width, height) = (height, width);

        var (size, colour) = Appearances(Inherited(pdf, widget, "/DA") is { } da ? pdf.Utf8(da)
            : pdf.Has(pdf.Root, "/AcroForm") ? TextOf(pdf, pdf.Get(pdf.Root, "/AcroForm"), "/DA") : "");
        int align = Inherited(pdf, widget, "/Q") is { } q ? (int)pdf.Int(q) : 0;
        int flags = Flags(pdf, widget);
        bool multiline = kind == FieldKind.Text && (flags & Multiline) != 0;
        if (kind == FieldKind.Text && (flags & Password) != 0) value = new string('*', value.Length);

        const float pad = 2;
        if (size <= 0)
        {
            // Sized to fit, as the form asked.
            size = multiline ? Math.Min(12, height - 2 * pad) : Math.Clamp((height - 2) * 0.66f, 4, 12);
            if (!multiline && Appearance.Measure(value, Appearance.Regular, size) is var wide && wide > width - 2 * pad && wide > 0)
                size = Math.Max(size * (width - 2 * pad) / wide, 4);
        }

        var pen = new Appearance.Pen();
        Background(pdf, pen, look, width, height, round: false);
        pen.Op("/Tx BMC");
        pen.Op("q");
        pen.Clip(width, height);
        pen.Fill(colour ?? 0);
        var lines = multiline ? Appearance.Wrap(value, Appearance.Regular, size, width - 2 * pad) : [value.ReplaceLineEndings(" ")];
        float y = multiline ? height - pad - size * 0.9f : height / 2 - size * 0.34f;
        int comb = (flags & (1 << 24)) != 0 && Inherited(pdf, widget, "/MaxLen") is { } max ? (int)pdf.Int(max) : 0;
        if (comb > 0 && !multiline)
        {
            // One character to a cell.
            float cell = width / comb;
            for (int i = 0; i < Math.Min(value.Length, comb); i++)
                pen.Words(cell * i + (cell - Appearance.Measure(value[i..(i + 1)], Appearance.Regular, size)) / 2, y, size, value[i..(i + 1)]);
        }
        else
            foreach (var line in lines)
            {
                float wide = Appearance.Measure(line, Appearance.Regular, size);
                float x = align == 1 ? (width - wide) / 2 : align == 2 ? width - pad - wide : pad;
                pen.Words(x, y, size, line);
                y -= size * 1.2f;
            }
        pen.Op("Q");
        pen.Op("EMC");

        var appearance = new Appearance(rect, [0, 0, width, height], Appearance.Turned(rotate), pen.ToString(), Appearance.Regular);
        var normal = pdf.NewDictionary();
        pdf.Set(normal, "/N", Form(pdf, appearance));
        pdf.Set(widget, "/AP", normal);
    }

    private static void Background(Qpdf pdf, Appearance.Pen pen, uint? look, float width, float height, bool round)
    {
        if (look is not { } mk) return;
        var fill = Numbers(pdf, mk, "/BG");
        var border = Numbers(pdf, mk, "/BC");
        void Outline()
        {
            if (round) pen.Ellipse(0.5f, 0.5f, width - 1, height - 1);
            else pen.Rectangle(0.5f, 0.5f, width - 1, height - 1);
        }
        if (fill.Length > 0)
        {
            pen.Fill(Colour(fill, 0xFFFFFF));
            Outline();
            pen.Op("f");
        }
        if (border.Length > 0)
        {
            pen.Stroke(Colour(border, 0));
            pen.Width(1);
            Outline();
            pen.Op("S");
        }
    }

    /// <summary>For a check box or radio button that came with no looks of its own.</summary>
    private static void DrawToggle(Qpdf pdf, uint widget, string state, bool radio)
    {
        var rect = Numbers(pdf, widget, "/Rect");
        if (rect.Length != 4) return;
        float width = Math.Abs(rect[2] - rect[0]), height = Math.Abs(rect[3] - rect[1]);
        uint Look(bool on)
        {
            var pen = new Appearance.Pen();
            Background(pdf, pen, Find(pdf, widget, "/MK"), width, height, radio);
            if (on)
            {
                pen.Fill(0);
                pen.Stroke(0);
                if (radio)
                {
                    pen.Ellipse(width * 0.25f, height * 0.25f, width * 0.5f, height * 0.5f);
                    pen.Op("f");
                }
                else
                {
                    pen.Width(Math.Max(Math.Min(width, height) / 9, 1));
                    pen.Move((width * 0.2f, height * 0.52f));
                    pen.Line((width * 0.42f, height * 0.28f));
                    pen.Line((width * 0.8f, height * 0.74f));
                    pen.Op("S");
                }
            }
            return Form(pdf, new Appearance(rect, [0, 0, width, height], Appearance.Turned(0), pen.ToString()));
        }
        var states = pdf.NewDictionary();
        pdf.Set(states, "/" + state, Look(true));
        pdf.Set(states, "/Off", Look(false));
        var normal = pdf.NewDictionary();
        pdf.Set(normal, "/N", states);
        pdf.Set(widget, "/AP", normal);
    }

    // ---- flattening ----

    /// <summary>Draws every annotation and field into its page's content, where it can no longer be changed.</summary>
    public static void Flatten(Qpdf pdf)
    {
        bool fieldsLeft = false;
        for (int p = 0; p < pdf.PageCount; p++)
        {
            var page = pdf.Page(p);
            var space = Space(pdf, page);
            var annotations = Of(pdf, page);
            if (annotations.Length == 0) continue;

            var kept = pdf.NewArray();
            var draws = new StringBuilder();
            // The page's resources may be shared with other pages, so this one gets its own.
            var resources = Find(pdf, page, "/Resources") is { } shared ? pdf.Copy(shared) : pdf.NewDictionary();
            var objects = Find(pdf, resources, "/XObject") is { } had ? pdf.Copy(had) : pdf.NewDictionary();
            int number = 0;

            foreach (var annotation in annotations)
            {
                var subtype = Subtype(pdf, annotation);
                if (subtype == "/Link")
                {
                    pdf.Append(kept, annotation);
                    continue;
                }
                if (subtype == "/Popup") continue;
                long flags = Find(pdf, annotation, "/F") is { } f ? pdf.Int(f) : 0;
                if ((flags & (Hidden | NoView)) != 0) continue;

                var form = Normal(pdf, annotation);
                if (form is null && subtype == "/Widget")
                {
                    var kind = KindOf(pdf, annotation);
                    var value = Inherited(pdf, annotation, "/V") is { } v && pdf.IsString(v) ? pdf.Utf8(v) : "";
                    if (kind is FieldKind.Text or FieldKind.Combo or FieldKind.List && value.Length > 0)
                    {
                        if (WinAnsi.CanShow(value)) DrawField(pdf, annotation, kind, value);
                        form = Normal(pdf, annotation);
                        if (form is null)
                        {
                            // Better left as a field than lost.
                            pdf.Append(kept, annotation);
                            fieldsLeft = true;
                            continue;
                        }
                    }
                }
                else if (form is null)
                {
                    var mark = ReadMark(pdf, annotation, subtype, new PageRef(0, p), 0, space);
                    if (Appearance.Of(mark, space) is { } drawn) form = Form(pdf, drawn);
                }
                if (form is not { } xobject) continue;

                var rect = Numbers(pdf, annotation, "/Rect");
                if (rect.Length != 4 || Placement(pdf, xobject, rect) is not { } place) continue;

                string name;
                do name = $"/VPf{number++}";
                while (pdf.Has(objects, name));
                pdf.Set(objects, name, xobject);
                draws.Append($"q {place} cm {name} Do Q\n");
            }

            pdf.Set(page, "/Annots", kept);
            if (draws.Length == 0) continue;
            pdf.Set(resources, "/XObject", objects);
            pdf.Set(page, "/Resources", resources);

            // The page's own content is fenced off, so what it leaves set does not reach what follows.
            var contents = pdf.NewArray();
            pdf.Append(contents, pdf.NewStream("q\n"u8.ToArray()));
            if (Find(pdf, page, "/Contents") is { } old)
                foreach (var part in pdf.IsArray(old) ? Items(pdf, old) : [old])
                    pdf.Append(contents, part);
            pdf.Append(contents, pdf.NewStream(Encoding.ASCII.GetBytes("\nQ\n" + draws)));
            pdf.Set(page, "/Contents", contents);
        }
        if (!fieldsLeft) pdf.Remove(pdf.Root, "/AcroForm");
    }

    /// <returns>The form an annotation shows now.</returns>
    private static uint? Normal(Qpdf pdf, uint annotation)
    {
        if (Find(pdf, annotation, "/AP") is not { } ap || Find(pdf, ap, "/N") is not { } normal) return null;
        if (pdf.IsStream(normal)) return normal;
        var state = Find(pdf, annotation, "/AS") is { } s ? pdf.Name(s) : "/Off";
        return Find(pdf, normal, state) is { } chosen && pdf.IsStream(chosen) ? chosen : null;
    }

    /// <summary>The matrix that puts a form into an annotation's rectangle, as readers do.</summary>
    private static string? Placement(Qpdf pdf, uint form, float[] rect)
    {
        var about = pdf.StreamDictionary(form);
        var box = Numbers(pdf, about, "/BBox");
        if (box.Length != 4) return null;
        var m = Numbers(pdf, about, "/Matrix");
        if (m.Length != 6) m = [1, 0, 0, 1, 0, 0];
        var corners = new[] { (box[0], box[1]), (box[2], box[1]), (box[0], box[3]), (box[2], box[3]) }
            .Select(c => (X: m[0] * c.Item1 + m[2] * c.Item2 + m[4], Y: m[1] * c.Item1 + m[3] * c.Item2 + m[5])).ToArray();
        float left = corners.Min(c => c.X), right = corners.Max(c => c.X), bottom = corners.Min(c => c.Y), top = corners.Max(c => c.Y);
        if (right - left <= 0 || top - bottom <= 0) return null;
        float across = Math.Abs(rect[2] - rect[0]) / (right - left), up = Math.Abs(rect[3] - rect[1]) / (top - bottom);
        float x = Math.Min(rect[0], rect[2]) - left * across, y = Math.Min(rect[1], rect[3]) - bottom * up;
        // A form says what it is; one borrowed from an annotation may not.
        pdf.Set(about, "/Type", pdf.NewName("/XObject"));
        pdf.Set(about, "/Subtype", pdf.NewName("/Form"));
        return $"{Appearance.Number(across)} 0 0 {Appearance.Number(up)} {Appearance.Number(x)} {Appearance.Number(y)}";
    }
}
