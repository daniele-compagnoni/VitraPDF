namespace VitraPdf.Core;

public enum MarkKind : byte
{
    Highlight,
    Underline,
    StrikeOut,
    Note,
    Ink,
    Rectangle,
    Ellipse,
    Line,
    Arrow,
    Text,
    Stamp,
    /// <summary>A signature as a picture: drawn, typed or imported. It proves nothing by itself.</summary>
    Signature,
    /// <summary>A kind made elsewhere: it can be commented on and removed, not redrawn.</summary>
    Other,
}

/// <summary>A point of a pen stroke, as fractions of the page like <see cref="NormRect"/>.</summary>
/// <param name="Pressure">0 to 1; a half where the device does not say, which draws at the set width.</param>
public readonly record struct PagePoint(float X, float Y, float Pressure = 0.5f);

/// <summary>A page of a source. Copies of one page are told apart, so each has its own annotations.</summary>
public readonly record struct PageRef(int Source, int Page, int Copy = 0);

/// <summary>
/// An annotation. Places are fractions of the page as the file shows it, before any turning in the
/// reader or by unsaved edits, so they stay with the page wherever it goes.
/// </summary>
public sealed record Mark(PageRef Page, MarkKind Kind, NormRect Area)
{
    private static int _last;

    /// <summary>Tells apart annotations that are not in the file yet.</summary>
    public int Id { get; init; }

    /// <summary>Its position among the source page's annotations, or -1 for one added here.</summary>
    public int Existing { get; init; } = -1;

    /// <summary>One area per line of marked text.</summary>
    public IReadOnlyList<NormRect> Quads { get; init; } = [];

    /// <summary>Pen strokes; a line or arrow is one stroke of two points.</summary>
    public IReadOnlyList<IReadOnlyList<PagePoint>> Strokes { get; init; } = [];

    /// <summary>0xRRGGBB.</summary>
    public int Colour { get; init; } = 0xD1433A;

    /// <summary>Line width in points.</summary>
    public float Width { get; init; } = 2;

    public float Opacity { get; init; } = 1;

    public float FontSize { get; init; } = 12;

    /// <summary>What a signature looks like, until it is in a file. One read from a file keeps its drawing there.</summary>
    public SignaturePicture? Picture { get; init; }

    /// <summary>The words of a text box or stamp, else the comment.</summary>
    public string Text { get; init; } = "";

    public string Author { get; init; } = "";

    /// <summary>Quarter turns the page had beyond the file's own when words were put on it, so they read upright.</summary>
    public int Upright { get; init; }

    /// <summary>For one from the file: whether it has to be drawn anew, not only have its comment changed.</summary>
    public bool Redraw { get; init; }

    public static Mark Added(PageRef page, MarkKind kind, NormRect area) => new(page, kind, area) { Id = Interlocked.Increment(ref _last) };

    public bool IsMarkup => Kind is MarkKind.Highlight or MarkKind.Underline or MarkKind.StrikeOut;

    /// <summary>Whether this is the same annotation, however it has been changed.</summary>
    public bool Is(Mark other) => Page == other.Page && Existing == other.Existing && (Existing >= 0 || Id == other.Id);

    /// <summary>Marked text stays on its text; everything else can be picked up.</summary>
    public bool CanMove => !IsMarkup && Kind != MarkKind.Other;

    public bool CanResize => Kind is MarkKind.Ink or MarkKind.Rectangle or MarkKind.Ellipse or MarkKind.Line or MarkKind.Arrow
        or MarkKind.Text or MarkKind.Stamp or MarkKind.Signature;

    public static NormRect Around(IEnumerable<PagePoint> points)
    {
        float left = 1, top = 1, right = 0, bottom = 0;
        foreach (var point in points)
        {
            left = Math.Min(left, point.X);
            top = Math.Min(top, point.Y);
            right = Math.Max(right, point.X);
            bottom = Math.Max(bottom, point.Y);
        }
        return new NormRect(left, top, right, bottom);
    }

    /// <summary>Moved and stretched to fill another area.</summary>
    public Mark Fitted(NormRect area)
    {
        float width = Area.Right - Area.Left, height = Area.Bottom - Area.Top;
        float X(float x) => width <= 0 ? area.Left : area.Left + (x - Area.Left) / width * (area.Right - area.Left);
        float Y(float y) => height <= 0 ? area.Top : area.Top + (y - Area.Top) / height * (area.Bottom - area.Top);
        return this with
        {
            Area = area,
            Quads = Quads.Select(q => new NormRect(X(q.Left), Y(q.Top), X(q.Right), Y(q.Bottom))).ToArray(),
            Strokes = Strokes.Select(s => (IReadOnlyList<PagePoint>)s.Select(p => p with { X = X(p.X), Y = Y(p.Y) }).ToArray()).ToArray(),
            Redraw = true,
        };
    }

    public Mark Moved(float across, float down) =>
        Fitted(new NormRect(Area.Left + across, Area.Top + down, Area.Right + across, Area.Bottom + down));
}

/// <summary>An annotation of the file that is to go.</summary>
public readonly record struct MarkRef(PageRef Page, int Existing);

public enum FieldKind : byte
{
    Text,
    Check,
    Radio,
    Combo,
    List,
    /// <summary>Buttons and signature boxes: shown, not filled.</summary>
    Other,
}

/// <summary>One box of a form field on a page.</summary>
/// <param name="Index">Its position among the page's annotations.</param>
/// <param name="Name">The field's full name; boxes with one name share one value.</param>
/// <param name="Value">For a check box or radio button, the name of the state that is on, or "Off".</param>
/// <param name="OnState">The state this box stands for, for check boxes and radio buttons.</param>
public sealed record FormBox(PageRef Page, int Index, NormRect Area, string Name, FieldKind Kind, string Value)
{
    public string OnState { get; init; } = "";

    public string Label { get; init; } = "";

    public bool ReadOnly { get; init; }

    public bool Multiline { get; init; }

    public bool Password { get; init; }

    public bool Editable { get; init; }

    /// <summary>0 for no limit.</summary>
    public int MaxLength { get; init; }

    public IReadOnlyList<string> Options { get; init; } = [];
}

/// <summary>What a form field is to hold.</summary>
public sealed record FieldValue(int Source, string Name, string Value);

/// <summary>What a document has on its pages beyond their content.</summary>
public sealed record PageMarks(IReadOnlyList<Mark> Marks, IReadOnlyList<FormBox> Boxes)
{
    public static PageMarks None { get; } = new([], []);
}

/// <summary>
/// How fractions of a page as shown relate to PDF coordinates: the visible box of the page, and the
/// quarter turns clockwise the file shows it with.
/// </summary>
public readonly record struct PageSpace(float Left, float Bottom, float Width, float Height, int Rotate)
{
    public (float X, float Y) ToUser(float u, float v)
    {
        var (across, down) = Turn.ToPage(u, v, Rotate);
        return (Left + across * Width, Bottom + (1 - down) * Height);
    }

    public (float U, float V) FromUser(float x, float y) =>
        Turn.ToView((x - Left) / Width, 1 - (y - Bottom) / Height, Rotate);

    /// <returns>Left, bottom, right, top.</returns>
    public float[] ToUser(NormRect area)
    {
        var (x1, y1) = ToUser(area.Left, area.Top);
        var (x2, y2) = ToUser(area.Right, area.Bottom);
        return [Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2)];
    }

    public NormRect FromUser(float x1, float y1, float x2, float y2)
    {
        var (u1, v1) = FromUser(x1, y1);
        var (u2, v2) = FromUser(x2, y2);
        return new NormRect(Math.Min(u1, u2), Math.Min(v1, v2), Math.Max(u1, u2), Math.Max(v1, v2));
    }

    /// <summary>The page's size in points as the file shows it.</summary>
    public PageSize Shown => new PageSize(Width, Height).Turned(Rotate);
}
