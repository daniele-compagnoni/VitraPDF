using System.Globalization;

namespace VitraPdf.Core;

// What can be done when one card is dropped on another.
public sealed partial record DeskState
{
    /// <summary>
    /// The card a dragged group is over: the topmost one, not in the group, that holds the middle of the
    /// group's first card after it has moved by (dx, dy). Cards out of sight in a collapsed zone are not there.
    /// </summary>
    public DeskCard? CardUnder(IReadOnlyCollection<int> moving, double dx, double dy)
    {
        var grabbed = ReadingOrder(Cards.Where(c => moving.Contains(c.Id))).FirstOrDefault();
        if (grabbed is null) return null;
        double x = grabbed.X + dx + CardWidth / 2, y = grabbed.Y + dy + CardHeight / 2;
        return Cards.LastOrDefault(c => !moving.Contains(c.Id) && !IsTucked(c.Id)
            && x >= c.X && x < c.X + CardWidth && y >= c.Y && y < c.Y + CardHeight);
    }

    /// <summary>
    /// The dropped cards and the one they were dropped on become one stack, where the target was.
    /// Without <paramref name="droppedFirst"/> the target's pages come first.
    /// </summary>
    public DeskState Combine(IReadOnlyCollection<int> dropped, int target, bool droppedFirst, string name = "")
    {
        var under = Cards.FirstOrDefault(c => c.Id == target);
        var group = ReadingOrder(Cards.Where(c => dropped.Contains(c.Id) && c.Id != target)).ToArray();
        if (under is null || group.Length == 0) return this;
        var items = droppedFirst
            ? group.SelectMany(c => c.Items).Concat(under.Items)
            : under.Items.Concat(group.SelectMany(c => c.Items));
        var stack = new DeskCard(NextId, under.X, under.Y, items.ToArray(), under.IsStack && name.Length == 0 ? under.Name : name);
        return this with { Cards = [.. Cards.Where(c => c.Id != target && !dropped.Contains(c.Id)), stack] };
    }

    /// <summary>The dropped cards go to the right of the target, each in the first place that is free.</summary>
    public DeskState Beside(IReadOnlyCollection<int> dropped, int target)
    {
        var under = Cards.FirstOrDefault(c => c.Id == target);
        var group = ReadingOrder(Cards.Where(c => dropped.Contains(c.Id) && c.Id != target)).ToArray();
        if (under is null || group.Length == 0) return this;

        var placed = Cards.Where(c => !dropped.Contains(c.Id)).ToList();
        var next = new Dictionary<int, DeskCard>();
        double x = under.X;
        foreach (var card in group)
        {
            do x += CardWidth + Gap;
            while (placed.Any(p => Math.Abs(p.X - x) < CardWidth && Math.Abs(p.Y - under.Y) < CardHeight));
            var moved = card with { X = x, Y = under.Y };
            next[card.Id] = moved;
            placed.Add(moved);
        }
        return this with { Cards = [.. Cards.Where(c => !next.ContainsKey(c.Id)), .. group.Select(c => next[c.Id])] };
    }

    /// <summary>
    /// Whether the names say which of two whole documents comes first, as "Part 2" and "Part 10" do.
    /// </summary>
    /// <returns>True when the dropped one belongs before the target; false when after, or when the names say nothing.</returns>
    public static bool DroppedBelongsFirst(DeskCard dropped, DeskCard target)
    {
        if (dropped.IsStack || target.IsStack || dropped.Items[0].Page >= 0 || target.Items[0].Page >= 0) return false;
        string a = Path.GetFileNameWithoutExtension(dropped.Items[0].Path), b = Path.GetFileNameWithoutExtension(target.Items[0].Path);
        if (!a.Any(char.IsDigit) || !b.Any(char.IsDigit)) return false;
        return string.Compare(a, b, CultureInfo.InvariantCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase) < 0;
    }
}
