using System.Text.Json;
using System.Text.Json.Serialization;

namespace VitraPdf.Core;

/// <summary>A document on the desk, or one page of it. The file itself is only referred to.</summary>
/// <param name="Page">The page, counted from 0, or -1 for the whole document.</param>
/// <param name="Range">Which pages a merge takes, as typed; empty for all of them.</param>
/// <param name="Turn">Quarter turns clockwise a merge gives them.</param>
public sealed record DeskItem(string Path, int Page = -1, string Range = "", int Turn = 0);

/// <summary>Something that can be picked up: one item, or a stack of several that move as one.</summary>
public sealed record DeskCard(int Id, double X, double Y, IReadOnlyList<DeskItem> Items, string Name = "")
{
    [JsonIgnore]
    public bool IsStack => Items.Count > 1;
}

public enum DeskEdge { Left, Right, Top, Bottom }

/// <summary>
/// What is on a desk. Later cards lie on top. Every change makes a new state, so undo is only
/// going back to the one before; a change that does nothing returns the same state.
/// </summary>
public sealed partial record DeskState(IReadOnlyList<DeskCard> Cards)
{
    public const double CardWidth = 148, CardHeight = 232, Gap = 20;

    /// <summary>A document with more pages than this is not spread out.</summary>
    public const int MostSpread = 200;

    public static DeskState Empty { get; } = new([]);

    private int NextId => Cards.Count == 0 ? 1 : Cards.Max(c => c.Id) + 1;

    /// <summary>New cards, one for each item, in rows from the given corner.</summary>
    public DeskState Add(IReadOnlyList<DeskItem> items, double x, double y, int columns = 6)
    {
        if (items.Count == 0) return this;
        int id = NextId;
        columns = Math.Max(columns, 1);
        return this with { Cards = [.. Cards, .. items.Select((item, i) => new DeskCard(id + i,
            x + i % columns * (CardWidth + Gap), y + i / columns * (CardHeight + Gap), [item]))] };
    }

    /// <summary>Takes cards off the desk. Files are not touched.</summary>
    public DeskState Remove(IReadOnlyCollection<int> ids)
    {
        var left = Cards.Where(c => !ids.Contains(c.Id)).ToArray();
        return left.Length == Cards.Count ? this : this with { Cards = left };
    }

    /// <summary>Moves cards together and leaves them on top.</summary>
    public DeskState Move(IReadOnlyCollection<int> ids, double dx, double dy)
    {
        if ((dx == 0 && dy == 0) || !Cards.Any(c => ids.Contains(c.Id))) return this;
        return this with { Cards = [.. Cards.Where(c => !ids.Contains(c.Id)),
            .. Cards.Where(c => ids.Contains(c.Id)).Select(c => c with { X = c.X + dx, Y = c.Y + dy })] };
    }

    /// <summary>Puts the chosen cards in one stack, where the first of them was.</summary>
    public DeskState Stack(IReadOnlyCollection<int> ids, string name)
    {
        var chosen = ReadingOrder(Cards.Where(c => ids.Contains(c.Id))).ToArray();
        if (chosen.Length < 2) return this;
        var stack = new DeskCard(NextId, chosen[0].X, chosen[0].Y, chosen.SelectMany(c => c.Items).ToArray(), name);
        return this with { Cards = [.. Cards.Where(c => !ids.Contains(c.Id)), stack] };
    }

    /// <summary>Lays the members of the chosen stacks side by side, from where each stack was.</summary>
    public DeskState Unstack(IReadOnlyCollection<int> ids, int columns = 6)
    {
        var stacks = Cards.Where(c => c.IsStack && ids.Contains(c.Id)).ToArray();
        var state = Remove(stacks.Select(c => c.Id).ToArray());
        foreach (var stack in stacks) state = state.Add(stack.Items, stack.X, stack.Y, columns);
        return stacks.Length == 0 ? this : state;
    }

    /// <summary>A file was renamed: the cards that show it follow.</summary>
    public DeskState Repath(string from, string to)
    {
        bool Is(DeskItem item) => string.Equals(item.Path, from, StringComparison.OrdinalIgnoreCase);
        return Change(c => !c.Items.Any(Is) ? c : c with { Items = c.Items.Select(i => Is(i) ? i with { Path = to } : i).ToArray() });
    }

    public DeskState Rename(int id, string name) =>
        Change(c => c.Id == id && c.IsStack ? c with { Name = name } : c);

    public DeskState Align(IReadOnlyCollection<int> ids, DeskEdge edge)
    {
        var chosen = Cards.Where(c => ids.Contains(c.Id)).ToArray();
        if (chosen.Length < 2) return this;
        double to = edge switch
        {
            DeskEdge.Left => chosen.Min(c => c.X),
            DeskEdge.Right => chosen.Max(c => c.X),
            DeskEdge.Top => chosen.Min(c => c.Y),
            _ => chosen.Max(c => c.Y),
        };
        bool sideways = edge is DeskEdge.Left or DeskEdge.Right;
        return Change(c => !ids.Contains(c.Id) ? c : sideways ? c with { X = to } : c with { Y = to });
    }

    /// <summary>Tidies cards into a grid, keeping the order they are read in.</summary>
    /// <param name="ids">Which cards; all of them when fewer than two are given.</param>
    public DeskState Arrange(IReadOnlyCollection<int> ids, int columns)
    {
        var chosen = ReadingOrder(ids.Count < 2 ? Cards : Cards.Where(c => ids.Contains(c.Id))).ToArray();
        if (chosen.Length == 0) return this;
        columns = Math.Max(columns, 1);
        double left = chosen.Min(c => c.X), top = chosen.Min(c => c.Y);
        var places = chosen.Select((card, i) => (card.Id, X: left + i % columns * (CardWidth + Gap), Y: top + i / columns * (CardHeight + Gap)))
            .ToDictionary(p => p.Id);
        return Change(c => places.TryGetValue(c.Id, out var p) ? c with { X = p.X, Y = p.Y } : c);
    }

    /// <summary>Lays a document's pages out below it, one card each. The document stays.</summary>
    public DeskState Spread(int id, int pageCount, int columns = 8)
    {
        var card = Cards.FirstOrDefault(c => c.Id == id);
        if (card is null || card.IsStack || card.Items[0].Page >= 0 || pageCount < 1 || pageCount > MostSpread) return this;
        var pages = Enumerable.Range(0, pageCount).Select(p => card.Items[0] with { Page = p }).ToArray();
        return Add(pages, card.X, card.Y + CardHeight + Gap, columns);
    }

    /// <summary>Row by row, left to right. Cards a little out of line count as one row.</summary>
    public static IEnumerable<DeskCard> ReadingOrder(IEnumerable<DeskCard> cards)
    {
        var rows = new List<List<DeskCard>>();
        foreach (var card in cards.OrderBy(c => c.Y))
        {
            if (rows.Count == 0 || card.Y - rows[^1][0].Y > CardHeight / 2) rows.Add([]);
            rows[^1].Add(card);
        }
        return rows.SelectMany(row => row.OrderBy(c => c.X));
    }

    private DeskState Change(Func<DeskCard, DeskCard> change)
    {
        var next = Cards.Select(change).ToArray();
        return next.SequenceEqual(Cards) ? this : this with { Cards = next };
    }

    public string ToJson() => JsonSerializer.Serialize(this, DeskJson.Default.DeskState);

    /// <summary>An empty desk when the text cannot be understood.</summary>
    public static DeskState FromJson(string json) => TryFromJson(json, out var state) ? state : Empty;

    public static bool TryFromJson(string json, out DeskState desk)
    {
        desk = Empty;
        try
        {
            var state = JsonSerializer.Deserialize(json, DeskJson.Default.DeskState);
            if (state?.Cards is null) return false;
            desk = state with
            {
                Cards = state.Cards.Where(c => c?.Items is { Count: > 0 }).ToArray(),
                Zones = state.Zones?.Where(z => z is not null && Enum.IsDefined(z.Kind)).DistinctBy(z => z.Kind).ToArray() ?? [],
            };
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

[JsonSerializable(typeof(DeskState))]
internal sealed partial class DeskJson : JsonSerializerContext;

/// <summary>Undo and redo for a desk.</summary>
public sealed class DeskHistory(DeskState start)
{
    private const int Most = 200;
    private readonly LinkedList<DeskState> _undo = new();
    private readonly Stack<DeskState> _redo = new();

    public DeskState Current { get; private set; } = start;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>Replaces the current state without a step to undo, for what has happened outside the desk.</summary>
    public void Amend(DeskState next) => Current = next;

    /// <returns>False when nothing changes.</returns>
    public bool Do(DeskState next)
    {
        if (ReferenceEquals(next, Current)) return false;
        _undo.AddLast(Current);
        if (_undo.Count > Most) _undo.RemoveFirst();
        _redo.Clear();
        Current = next;
        return true;
    }

    public bool Undo()
    {
        if (_undo.Last is not { } last) return false;
        _redo.Push(Current);
        Current = last.Value;
        _undo.RemoveLast();
        return true;
    }

    public bool Redo()
    {
        if (!_redo.TryPop(out var next)) return false;
        _undo.AddLast(Current);
        Current = next;
        return true;
    }
}
