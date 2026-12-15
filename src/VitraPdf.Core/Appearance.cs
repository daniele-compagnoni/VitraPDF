using System.Globalization;
using System.Text;

namespace VitraPdf.Core;

/// <summary>
/// How an annotation is drawn, as the PDF form that goes with it. Readers show this form, so an
/// annotation looks the same in all of them.
/// </summary>
/// <param name="Rect">Where it goes on the page, in PDF coordinates.</param>
/// <param name="Box">The area the form draws in, which readers fit to <paramref name="Rect"/> after applying <paramref name="Matrix"/>.</param>
/// <param name="Content">A content stream of plain ASCII.</param>
/// <param name="Font">The standard font used, named /F in the content, or null.</param>
/// <param name="Alpha">Below 1, or with <paramref name="Multiply"/>, the content expects a graphics state named /G.</param>
public sealed record Appearance(float[] Rect, float[] Box, float[] Matrix, string Content, string? Font = null,
    float Alpha = 1, bool Multiply = false, SignaturePicture? Picture = null)
{
    private static readonly float[] Straight = [1, 0, 0, 1, 0, 0];

    public const string Regular = "Helvetica";
    public const string Bold = "Helvetica-Bold";

    /// <summary>A note's icon is this many points square.</summary>
    public const float NoteSize = 20;

    /// <returns>Null for a kind that is not drawn here, or whose words the standard fonts cannot show.</returns>
    public static Appearance? Of(Mark mark, PageSpace space)
    {
        var alpha = Math.Clamp(mark.Opacity, 0.05f, 1);
        switch (mark.Kind)
        {
            case MarkKind.Highlight or MarkKind.Underline or MarkKind.StrikeOut:
                return Markup(mark, space, alpha);
            case MarkKind.Ink:
                return Ink(mark, space, alpha);
            case MarkKind.Line or MarkKind.Arrow:
                return Line(mark, space, alpha);
            case MarkKind.Rectangle or MarkKind.Ellipse:
                return Shape(mark, space, alpha);
            case MarkKind.Note or MarkKind.Text or MarkKind.Stamp:
            case MarkKind.Signature when mark.Picture is not null:
                return Upright(mark, space, alpha);
            default:
                return null;
        }
    }

    // ---- drawn straight in page coordinates ----

    private static Appearance Markup(Mark mark, PageSpace space, float alpha)
    {
        var draw = new Pen();
        var quads = mark.Quads.Count > 0 ? mark.Quads : [mark.Area];
        bool highlight = mark.Kind == MarkKind.Highlight;
        if (highlight) draw.Fill(mark.Colour);
        else draw.Stroke(mark.Colour);

        foreach (var quad in quads)
        {
            if (highlight)
            {
                draw.Move(space.ToUser(quad.Left, quad.Top));
                draw.Line(space.ToUser(quad.Right, quad.Top));
                draw.Line(space.ToUser(quad.Right, quad.Bottom));
                draw.Line(space.ToUser(quad.Left, quad.Bottom));
                draw.Op("f");
                continue;
            }
            // A line along the foot of the text, or through its middle, sized to the text.
            float tall = (quad.Bottom - quad.Top) * space.Shown.Height;
            float v = mark.Kind == MarkKind.Underline
                ? quad.Bottom - (quad.Bottom - quad.Top) * 0.08f
                : quad.Top + (quad.Bottom - quad.Top) * 0.55f;
            draw.Width(Math.Max(tall / 14, 0.5f));
            draw.Move(space.ToUser(quad.Left, v));
            draw.Line(space.ToUser(quad.Right, v));
            draw.Op("S");
        }

        var rect = space.ToUser(mark.Area);
        return new Appearance(rect, rect, Straight, draw.ToString(), Alpha: alpha, Multiply: highlight);
    }

    private static Appearance Ink(Mark mark, PageSpace space, float alpha)
    {
        var draw = new Pen();
        draw.Stroke(mark.Colour);
        draw.Round();
        float widest = mark.Width;
        foreach (var stroke in mark.Strokes)
        {
            if (stroke.Count == 0) continue;
            bool even = stroke.All(p => Math.Abs(p.Pressure - stroke[0].Pressure) < 0.01f);
            if (stroke.Count == 1 || even)
            {
                float width = PenWidth(mark.Width, stroke[0].Pressure);
                widest = Math.Max(widest, width);
                draw.Width(width);
                draw.Move(space.ToUser(stroke[0].X, stroke[0].Y));
                // A single tap is a dot: a line of no length with round ends.
                foreach (var point in stroke.Count == 1 ? stroke : stroke.Skip(1)) draw.Line(space.ToUser(point.X, point.Y));
                draw.Op("S");
                continue;
            }
            for (int i = 1; i < stroke.Count; i++)
            {
                float width = PenWidth(mark.Width, (stroke[i - 1].Pressure + stroke[i].Pressure) / 2);
                widest = Math.Max(widest, width);
                draw.Width(width);
                draw.Move(space.ToUser(stroke[i - 1].X, stroke[i - 1].Y));
                draw.Line(space.ToUser(stroke[i].X, stroke[i].Y));
                draw.Op("S");
            }
        }
        var rect = Grow(space.ToUser(mark.Area), widest / 2 + 1);
        return new Appearance(rect, rect, Straight, draw.ToString(), Alpha: alpha);
    }

    /// <summary>From about a third of the set width at no pressure to two thirds over it at full.</summary>
    public static float PenWidth(float width, float pressure) => width * (0.35f + 1.3f * Math.Clamp(pressure, 0, 1));

    private static Appearance Line(Mark mark, PageSpace space, float alpha)
    {
        var draw = new Pen();
        draw.Stroke(mark.Colour);
        draw.Round();
        draw.Width(mark.Width);
        float head = 0;
        if (mark.Strokes is [{ Count: >= 2 } ends, ..])
        {
            var from = space.ToUser(ends[0].X, ends[0].Y);
            var to = space.ToUser(ends[^1].X, ends[^1].Y);
            draw.Move(from);
            draw.Line(to);
            draw.Op("S");
            if (mark.Kind == MarkKind.Arrow)
            {
                head = Math.Max(9, mark.Width * 4);
                double back = Math.Atan2(from.Y - to.Y, from.X - to.X);
                (float, float) Barb(double angle) => ((float)(to.X + head * Math.Cos(angle)), (float)(to.Y + head * Math.Sin(angle)));
                draw.Move(Barb(back - 0.45));
                draw.Line(to);
                draw.Line(Barb(back + 0.45));
                draw.Op("S");
            }
        }
        var rect = Grow(space.ToUser(mark.Area), head + mark.Width + 1);
        return new Appearance(rect, rect, Straight, draw.ToString(), Alpha: alpha);
    }

    private static Appearance Shape(Mark mark, PageSpace space, float alpha)
    {
        var rect = space.ToUser(mark.Area);
        var draw = new Pen();
        draw.Stroke(mark.Colour);
        draw.Width(mark.Width);
        // The line stays inside the annotation's rectangle.
        float inset = mark.Width / 2;
        float left = rect[0] + inset, bottom = rect[1] + inset;
        float width = Math.Max(rect[2] - rect[0] - mark.Width, 0.1f), height = Math.Max(rect[3] - rect[1] - mark.Width, 0.1f);
        if (mark.Kind == MarkKind.Rectangle) draw.Rectangle(left, bottom, width, height);
        else draw.Ellipse(left, bottom, width, height);
        draw.Op("S");
        return new Appearance(rect, rect, Straight, draw.ToString(), Alpha: alpha);
    }

    // ---- drawn the way up the reader saw them ----

    private static Appearance? Upright(Mark mark, PageSpace space, float alpha)
    {
        var rect = space.ToUser(mark.Area);
        int turns = (space.Rotate + mark.Upright) & 3;
        float width = rect[2] - rect[0], height = rect[3] - rect[1];
        if ((turns & 1) == 1) (width, height) = (height, width);

        var draw = new Pen();
        string? font = null;
        switch (mark.Kind)
        {
            case MarkKind.Note:
                NoteIcon(draw, mark.Colour, width, height);
                break;
            case MarkKind.Signature:
                // The picture fills the box; it is named /Im.
                draw.Op($"q {Number(width)} 0 0 {Number(height)} 0 0 cm /Im Do Q");
                break;
            case MarkKind.Text:
                if (WinAnsi.Encode(mark.Text) is null) return null;
                font = Regular;
                TextBox(draw, mark, width, height);
                break;
            default:
                if (WinAnsi.Encode(mark.Text) is null) return null;
                font = Bold;
                StampFace(draw, mark, width, height);
                break;
        }
        return new Appearance(rect, [0, 0, width, height], Turned(turns), draw.ToString(), font, alpha, Picture: mark.Picture);
    }

    /// <summary>Quarter turns anticlockwise, which undoes a page shown turned clockwise.</summary>
    public static float[] Turned(int quarters) => (quarters & 3) switch
    {
        1 => [0, 1, -1, 0, 0, 0],
        2 => [-1, 0, 0, -1, 0, 0],
        3 => [0, -1, 1, 0, 0, 0],
        _ => Straight,
    };

    private static void NoteIcon(Pen draw, int colour, float width, float height)
    {
        draw.Fill(colour);
        draw.Rectangle(0.5f, 0.5f, width - 1, height - 1);
        draw.Op("f");
        draw.Stroke(Contrasting(colour));
        draw.Width(Math.Max(height / 16, 0.5f));
        draw.Rectangle(0.5f, 0.5f, width - 1, height - 1);
        foreach (var at in (float[])[0.7f, 0.5f, 0.3f])
        {
            draw.Move((width * 0.2f, height * at));
            draw.Line((width * 0.8f, height * at));
        }
        draw.Op("S");
    }

    /// <summary>Black on light colours, white on dark ones.</summary>
    private static int Contrasting(int colour) =>
        (colour >> 16 & 255) * 299 + (colour >> 8 & 255) * 587 + (colour & 255) * 114 > 140_000 ? 0 : 0xFFFFFF;

    private const float Padding = 2;
    private const float Leading = 1.2f;

    private static void TextBox(Pen draw, Mark mark, float width, float height)
    {
        float size = mark.FontSize;
        draw.Clip(width, height);
        draw.Fill(mark.Colour);
        float y = height - Padding - size * 0.9f;
        foreach (var line in Wrap(mark.Text, Regular, size, width - 2 * Padding))
        {
            draw.Words(Padding, y, size, line);
            y -= size * Leading;
        }
    }

    /// <summary>How tall a text box must be to hold its words, in points.</summary>
    public static float TextHeight(string text, float size, float width) =>
        Wrap(text, Regular, size, width - 2 * Padding).Count * size * Leading + 2 * Padding;

    private static void StampFace(Pen draw, Mark mark, float width, float height)
    {
        float line = Math.Max(height / 14, 1);
        draw.Stroke(mark.Colour);
        draw.Width(line);
        draw.Rectangle(line, line, width - 2 * line, height - 2 * line);
        draw.Op("S");

        float size = height * 0.55f;
        float wide = Measure(mark.Text, Bold, size), room = width - 6 * line;
        if (wide > room && wide > 0) size *= room / wide;
        draw.Fill(mark.Colour);
        draw.Words((width - Measure(mark.Text, Bold, size)) / 2, height / 2 - size * 0.36f, size, mark.Text);
    }

    // ---- words ----

    /// <summary>Breaks text into lines no wider than <paramref name="width"/>, at spaces where it can.</summary>
    public static IReadOnlyList<string> Wrap(string text, string font, float size, float width)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' '))
            {
                var longer = line.Length == 0 ? word : $"{line} {word}";
                if (Measure(longer, font, size) <= width)
                {
                    line = longer;
                    continue;
                }
                if (line.Length > 0) lines.Add(line);
                line = word;
                // A word wider than the box is cut.
                while (line.Length > 1 && Measure(line, font, size) > width)
                {
                    int cut = line.Length - 1;
                    while (cut > 1 && Measure(line[..cut], font, size) > width) cut--;
                    lines.Add(line[..cut]);
                    line = line[cut..];
                }
            }
            lines.Add(line);
        }
        return lines;
    }

    public static float Measure(string text, string font, float size)
    {
        var widths = font == Bold ? HelveticaWidths.Bold : HelveticaWidths.Regular;
        int total = 0;
        foreach (var character in text)
        {
            char plain = character;
            // An accented letter is as wide as the letter.
            if (plain > 126) plain = plain.ToString().Normalize(NormalizationForm.FormD)[0];
            total += plain is >= ' ' and <= '~' ? widths[plain - ' '] : 556;
        }
        return total * size / 1000;
    }

    private static float[] Grow(float[] rect, float by) => [rect[0] - by, rect[1] - by, rect[2] + by, rect[3] + by];

    public static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Writes a content stream.</summary>
    public sealed class Pen
    {
        private readonly StringBuilder _content = new();

        public void Op(string op) => _content.Append(op).Append('\n');

        private void Op(string op, params ReadOnlySpan<float> operands)
        {
            foreach (var operand in operands) _content.Append(Number(operand)).Append(' ');
            Op(op);
        }

        public void Fill(int colour) => Op("rg", (colour >> 16 & 255) / 255f, (colour >> 8 & 255) / 255f, (colour & 255) / 255f);

        public void Stroke(int colour) => Op("RG", (colour >> 16 & 255) / 255f, (colour >> 8 & 255) / 255f, (colour & 255) / 255f);

        public void Width(float width) => Op("w", width);

        public void Round() => Op("1 J 1 j");

        public void Move((float X, float Y) to) => Op("m", to.X, to.Y);

        public void Line((float X, float Y) to) => Op("l", to.X, to.Y);

        public void Rectangle(float x, float y, float width, float height) => Op("re", x, y, width, height);

        public void Clip(float width, float height)
        {
            Rectangle(0, 0, width, height);
            Op("W n");
        }

        public void Ellipse(float x, float y, float width, float height)
        {
            const float k = 0.5523f; // how far a curve's handles reach to make a quarter circle
            float rx = width / 2, ry = height / 2, cx = x + rx, cy = y + ry;
            Move((cx + rx, cy));
            Op("c", cx + rx, cy + ry * k, cx + rx * k, cy + ry, cx, cy + ry);
            Op("c", cx - rx * k, cy + ry, cx - rx, cy + ry * k, cx - rx, cy);
            Op("c", cx - rx, cy - ry * k, cx - rx * k, cy - ry, cx, cy - ry);
            Op("c", cx + rx * k, cy - ry, cx + rx, cy - ry * k, cx + rx, cy);
        }

        /// <summary>A line of text in the font named /F. The text must be encodable.</summary>
        public void Words(float x, float y, float size, string text)
        {
            _content.Append("BT /F ").Append(Number(size)).Append(" Tf ").Append(Number(x)).Append(' ').Append(Number(y)).Append(" Td <");
            foreach (var code in WinAnsi.Encode(text) ?? []) _content.Append(code.ToString("X2"));
            _content.Append("> Tj ET\n");
        }

        public override string ToString() => _content.ToString();
    }
}

/// <summary>The character set of the standard fonts as we use them.</summary>
public static class WinAnsi
{
    // Codes 0x80 to 0x9F; the rest match Unicode. A zero is an unused code.
    private const string High = "€\0‚ƒ„…†‡ˆ‰Š‹Œ\0Ž\0\0‘’“”•–—˜™š›œ\0žŸ";

    /// <returns>Null when a character cannot be written.</returns>
    public static byte[]? Encode(string text)
    {
        var codes = new List<byte>(text.Length);
        foreach (var character in text)
        {
            if (character is >= ' ' and <= '~' or >= ' ' and <= 'ÿ') codes.Add((byte)character);
            else if (character is '\t' or '\r' or '\n') codes.Add((byte)' ');
            else if (High.IndexOf(character) is int at and >= 0 && character != '\0') codes.Add((byte)(0x80 + at));
            else return null;
        }
        return codes.ToArray();
    }

    /// <summary>Whether a text box or stamp can show these words. Line breaks are fine.</summary>
    public static bool CanShow(string text) => Encode(text) is not null;
}

/// <summary>Character widths of the two standard fonts used, for space to tilde, in thousandths of the size.</summary>
internal static class HelveticaWidths
{
    public static readonly short[] Regular =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278,
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556,
        556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    ];

    public static readonly short[] Bold =
    [
        278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278,
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 333, 333, 584, 584, 584, 611,
        975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 333, 278, 333, 584, 556,
        333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556, 278, 889, 611, 611,
        611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584,
    ];
}
