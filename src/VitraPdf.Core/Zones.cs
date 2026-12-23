namespace VitraPdf.Core;

/// <summary>What happens to the cards of a zone. A desk has at most one zone of each kind.</summary>
public enum ZoneKind { Merge, Split, Transform, OutTray }

/// <summary>Which bookmarks a merged document gets.</summary>
public enum OutlineMode { Keep, PerFile, None }

public enum SplitMode { EveryPages, Ranges, Bookmarks, Size, OddEven }

/// <summary>How a merge is made. Passwords are deliberately not part of it: this is saved.</summary>
public sealed record MergeOptions(bool Interleave = false, OutlineMode Outline = OutlineMode.PerFile,
    string Name = MergeOptions.DefaultName, string Title = "", string Author = "")
{
    public const string DefaultName = "{first} merged";
}

public sealed record SplitOptions(SplitMode Mode = SplitMode.EveryPages, int Pages = 1, string Ranges = "",
    double Megabytes = 10, string Name = SplitOptions.DefaultName)
{
    public const string DefaultName = "{first} part {part}";
}

/// <param name="Turn">Quarter turns clockwise for every page.</param>
/// <param name="ClearMetadata">Take out what the document says about itself.</param>
public sealed record TransformOptions(int Turn = 0, bool ClearMetadata = false, string Title = "", string Author = "",
    string Subject = "", string Keywords = "", string Watermark = "", bool PageNumbers = false, Compression? Compress = null)
{
    /// <summary>What is drawn on or done to the copy, or null when nothing is.</summary>
    public Finish? Finish => Watermark.Length == 0 && !PageNumbers && Compress is null ? null
        : new Finish(PageNumbers ? [new PageLine("{page}", Corner.BottomCentre)] : null,
            Watermark: Watermark.Length == 0 ? null : new Watermark(Watermark), Compress: Compress);
}

/// <summary>An area of the desk that acts on the cards in it.</summary>
/// <param name="Folder">Where the out tray saves to.</param>
/// <param name="Tucked">The cards a collapsed zone holds; they are out of sight until it is opened.</param>
public sealed record DeskZone(ZoneKind Kind, double X, double Y, double Width, double Height, bool Collapsed = false,
    string Folder = "", IReadOnlyList<int>? Tucked = null, MergeOptions? Merge = null, SplitOptions? Split = null,
    TransformOptions? Transform = null)
{
    public const double Header = 40;
    public const double SmallestWidth = DeskState.CardWidth + 2 * DeskState.Gap;
    public const double SmallestHeight = Header + DeskState.CardHeight + 2 * DeskState.Gap;

    public bool Holds(double x, double y) => x >= X && x < X + Width && y >= Y && y < Y + (Collapsed ? Header : Height);
}

public sealed partial record DeskState
{
    /// <summary>Later zones lie over earlier ones. A zone that is hidden is simply not here.</summary>
    public IReadOnlyList<DeskZone> Zones { get; init; } = [];

    public DeskZone? Zone(ZoneKind kind) => Zones.FirstOrDefault(z => z.Kind == kind);

    /// <summary>The zone a card is in: the one its centre is inside, or none.</summary>
    public ZoneKind? ZoneOf(DeskCard card)
    {
        foreach (var zone in Zones)
            if (zone.Collapsed && zone.Tucked?.Contains(card.Id) == true) return zone.Kind;
        var open = Zones.LastOrDefault(z => !z.Collapsed && z.Holds(card.X + CardWidth / 2, card.Y + CardHeight / 2));
        return open?.Kind;
    }

    /// <summary>The cards of a zone, in the order they are read.</summary>
    public IReadOnlyList<DeskCard> Members(ZoneKind kind) => ReadingOrder(Cards.Where(c => ZoneOf(c) == kind)).ToArray();

    /// <summary>Cards out of sight inside a collapsed zone.</summary>
    public bool IsTucked(int id) => Zones.Any(z => z.Collapsed && z.Tucked?.Contains(id) == true);

    public DeskState AddZone(ZoneKind kind, double x, double y)
    {
        if (Zone(kind) is not null) return this;
        const double width = 3 * (CardWidth + Gap) + Gap;
        return this with { Zones = [.. Zones, new DeskZone(kind, x, y, width, DeskZone.SmallestHeight)] };
    }

    /// <summary>
    /// Puts a zone on a drawn rectangle: made there, or, if the desk has one of that kind already, moved
    /// there with its cards. The cards whose middles lie inside it are laid into it.
    /// </summary>
    public DeskState PlaceZone(ZoneKind kind, double x, double y, double width, double height)
    {
        var state = this;
        if (Zone(kind) is { } old) state = state.CollapseZone(kind, false).MoveZone(kind, x - old.X, y - old.Y);
        else state = state.AddZone(kind, x, y);
        state = state.ResizeZone(kind, width, height);
        var inside = state.Cards.Where(c => state.ZoneOf(c) is null
            && c.X + CardWidth / 2 >= x && c.X + CardWidth / 2 <= x + width
            && c.Y + CardHeight / 2 >= y && c.Y + CardHeight / 2 <= y + height).Select(c => c.Id).ToArray();
        return inside.Length == 0 ? state : state.MoveInto(kind, inside);
    }

    /// <summary>Takes a zone away. Its cards stay on the desk, shown again if they were tucked in.</summary>
    public DeskState HideZone(ZoneKind kind) =>
        Zone(kind) is null ? this : this with { Zones = Zones.Where(z => z.Kind != kind).ToArray() };

    /// <summary>Moves a zone and everything in it.</summary>
    public DeskState MoveZone(ZoneKind kind, double dx, double dy)
    {
        if (Zone(kind) is not { } zone || (dx == 0 && dy == 0)) return this;
        var inside = Members(kind).Select(c => c.Id).ToHashSet();
        return Move(inside, dx, dy).ChangeZone(kind, z => z with { X = z.X + dx, Y = z.Y + dy });
    }

    public DeskState ResizeZone(ZoneKind kind, double width, double height) => ChangeZone(kind, z => z with
    {
        Width = Math.Max(width, DeskZone.SmallestWidth),
        Height = Math.Max(height, DeskZone.SmallestHeight),
    });

    public DeskState CollapseZone(ZoneKind kind, bool collapsed)
    {
        if (Zone(kind) is not { } zone || zone.Collapsed == collapsed) return this;
        var tucked = collapsed ? Members(kind).Select(c => c.Id).ToArray() : null;
        return ChangeZone(kind, z => z with { Collapsed = collapsed, Tucked = tucked });
    }

    public DeskState ChangeZone(ZoneKind kind, Func<DeskZone, DeskZone> change)
    {
        var next = Zones.Select(z => z.Kind == kind ? change(z) : z).ToArray();
        return next.SequenceEqual(Zones) ? this : this with { Zones = next };
    }

    /// <summary>
    /// Puts cards into a zone, after those already there, and tidies them all into its grid. The zone
    /// grows if it must.
    /// </summary>
    public DeskState MoveInto(ZoneKind kind, IReadOnlyCollection<int> ids)
    {
        if (Zone(kind) is null) return this;
        var there = Members(kind).Select(c => c.Id).Where(id => !ids.Contains(id));
        var arriving = ReadingOrder(Cards.Where(c => ids.Contains(c.Id))).Select(c => c.Id);
        return CollapseZone(kind, false).Lay(kind, [.. there, .. arriving]);
    }

    /// <summary>Lays cards out in a zone's grid, in the order given.</summary>
    public DeskState Lay(ZoneKind kind, IReadOnlyList<int> order)
    {
        if (Zone(kind) is not { } zone) return this;
        int columns = Math.Max((int)((zone.Width - Gap) / (CardWidth + Gap)), 1);
        var places = order.Select((id, i) => (id, X: zone.X + Gap + i % columns * (CardWidth + Gap),
            Y: zone.Y + DeskZone.Header + Gap + i / columns * (CardHeight + Gap))).ToDictionary(p => p.id);
        var cards = Cards.Select(c => places.TryGetValue(c.Id, out var p) ? c with { X = p.X, Y = p.Y } : c).ToArray();
        int rows = Math.Max((order.Count + columns - 1) / columns, 1);
        double height = DeskZone.Header + Gap + rows * (CardHeight + Gap);
        var next = cards.SequenceEqual(Cards) ? this : this with { Cards = cards };
        return height <= zone.Height ? next : next.ChangeZone(kind, z => z with { Height = height });
    }

    /// <summary>
    /// Puts the items of a zone's cards in a new order. A stack stays together, where its first item
    /// now comes, and takes the order given within itself.
    /// </summary>
    public DeskState Reorder(ZoneKind kind, IReadOnlyList<(int Card, int Item)> order)
    {
        var inside = Members(kind).ToDictionary(c => c.Id);
        var cards = order.Select(o => o.Card).Distinct().Where(inside.ContainsKey).ToArray();
        if (cards.Length != inside.Count || order.Count != inside.Values.Sum(c => c.Items.Count)) return this; // out of date
        var changed = cards.ToDictionary(id => id,
            id => inside[id] with { Items = order.Where(o => o.Card == id).Select(o => inside[id].Items[o.Item]).ToArray() });
        var next = Cards.Select(c => changed.TryGetValue(c.Id, out var other) && !other.Items.SequenceEqual(c.Items) ? other : c).ToArray();
        var state = next.SequenceEqual(Cards) ? this : this with { Cards = next };
        return Members(kind).Select(c => c.Id).SequenceEqual(cards) ? state : state.Lay(kind, cards);
    }

    /// <summary>
    /// The order of a merge's rows after the one at <paramref name="from"/> is put at <paramref name="to"/>.
    /// Within its own stack it moves row by row. Past another card it takes its whole card with it,
    /// and a stack is passed over whole, never broken into.
    /// </summary>
    public static IReadOnlyList<(int Card, int Item)> MoveRow(IReadOnlyList<(int Card, int Item)> order, int from, int to)
    {
        if (from < 0 || from >= order.Count || to < 0 || to >= order.Count || from == to) return order;
        var moved = order[from];
        var rows = order.ToList();
        if (order[to].Card == moved.Card)
        {
            rows.RemoveAt(from);
            rows.Insert(to, moved);
            return rows;
        }
        var mine = rows.Where(r => r.Card == moved.Card).ToArray();
        rows.RemoveAll(r => r.Card == moved.Card);
        int target = order[to].Card;
        int at = to < from ? rows.FindIndex(r => r.Card == target) : rows.FindLastIndex(r => r.Card == target) + 1;
        rows.InsertRange(at, mine);
        return rows;
    }

    /// <summary>A free place for a card to the right of a zone, outside every zone.</summary>
    public (double X, double Y) Beside(ZoneKind kind)
    {
        var zone = Zone(kind);
        double x = zone is null ? 0 : zone.X + zone.Width + Gap, y = zone?.Y ?? 0, top = y;
        for (int tries = 0; tries < 10_000; tries++)
        {
            bool taken = Cards.Any(c => Math.Abs(c.X - x) < CardWidth && Math.Abs(c.Y - y) < CardHeight)
                || Zones.Any(z => x < z.X + z.Width && x + CardWidth > z.X && y < z.Y + z.Height && y + CardHeight > z.Y);
            if (!taken) break;
            y += CardHeight + Gap;
            if (y - top < 4 * (CardHeight + Gap)) continue;
            y = top;
            x += CardWidth + Gap;
        }
        return (x, y);
    }

    /// <summary>Where a new zone goes: right of everything on the desk.</summary>
    public (double X, double Y) FreeCorner()
    {
        var right = Cards.Select(c => c.X + CardWidth).Concat(Zones.Select(z => z.X + z.Width)).ToArray();
        if (right.Length == 0) return (Gap, Gap);
        var top = Cards.Select(c => c.Y).Concat(Zones.Select(z => z.Y)).Min();
        return (right.Max() + Gap, top);
    }

    /// <summary>Points every mention of a file at another, as when a result is saved somewhere.</summary>
    public DeskState Repoint(string from, string to)
    {
        var next = Cards.Select(c => c.Items.Any(i => Same(i.Path, from))
            ? c with { Items = c.Items.Select(i => Same(i.Path, from) ? i with { Path = to } : i).ToArray() }
            : c).ToArray();
        return next.SequenceEqual(Cards) ? this : this with { Cards = next };

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}
