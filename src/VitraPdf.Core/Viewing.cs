namespace VitraPdf.Core;

/// <summary>A page's size in PDF points (1/72 inch), after its own rotation.</summary>
public readonly record struct PageSize(float Width, float Height);

/// <summary>Where a page sits, in device-independent pixels at 100% zoom.</summary>
public readonly record struct PageBox(double X, double Y, double Width, double Height)
{
    public double Bottom => Y + Height;
}

/// <summary>Positions of pages in a continuous column. Single-page view is a column of one.</summary>
public sealed class DocumentLayout
{
    public const double DipsPerPoint = 96.0 / 72.0;
    public const double Margin = 16;
    public const double Gap = 12;

    private readonly PageBox[] _boxes;

    public DocumentLayout(IReadOnlyList<PageSize> pages)
    {
        _boxes = new PageBox[pages.Count];
        double widest = 0;
        foreach (var page in pages) widest = Math.Max(widest, page.Width * DipsPerPoint);
        Width = widest + 2 * Margin;

        double y = Margin;
        for (int i = 0; i < pages.Count; i++)
        {
            double width = pages[i].Width * DipsPerPoint, height = pages[i].Height * DipsPerPoint;
            _boxes[i] = new PageBox((Width - width) / 2, y, width, height);
            y += height + Gap;
        }
        Height = pages.Count == 0 ? 0 : y - Gap + Margin;
    }

    public double Width { get; }

    public double Height { get; }

    public int Count => _boxes.Length;

    public PageBox this[int index] => _boxes[index];

    /// <returns>The first page that ends below <paramref name="y"/>, or the last page.</returns>
    public int PageAt(double y)
    {
        int low = 0, high = _boxes.Length - 1;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_boxes[middle].Bottom > y) high = middle;
            else low = middle + 1;
        }
        return low;
    }

    /// <summary>The pages that overlap a band of the column.</summary>
    public (int First, int Last) Visible(double top, double bottom)
    {
        int first = PageAt(top), last = PageAt(bottom);
        if (last > first && _boxes[last].Y >= bottom) last--;
        return (first, last);
    }
}

/// <summary>A rectangle of a rendered page, in pixels.</summary>
public readonly record struct TileRect(int X, int Y, int Width, int Height)
{
    public bool Overlaps(double left, double top, double right, double bottom) =>
        X < right && X + Width > left && Y < bottom && Y + Height > top;
}

public static class Tiles
{
    public const int Size = 1024;

    /// <summary>Up to this many pixels a page is rendered in one piece, which is cheaper for busy pages.</summary>
    public const long WholePageLimit = 8_000_000;

    public static IReadOnlyList<TileRect> For(int width, int height)
    {
        if ((long)width * height <= WholePageLimit) return [new TileRect(0, 0, width, height)];
        var tiles = new List<TileRect>();
        for (int y = 0; y < height; y += Size)
            for (int x = 0; x < width; x += Size)
                tiles.Add(new TileRect(x, y, Math.Min(Size, width - x), Math.Min(Size, height - y)));
        return tiles;
    }
}

public static class Zoom
{
    public const double Minimum = 0.1;
    public const double Maximum = 8;

    private static readonly double[] Steps = [0.1, 0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4, 6, 8];

    public static double In(double zoom) => Steps.FirstOrDefault(s => s > zoom * 1.01, Maximum);

    public static double Out(double zoom) => Steps.LastOrDefault(s => s < zoom * 0.99, Minimum);

    public static double FitWidth(double viewportWidth, DocumentLayout layout) =>
        Math.Clamp(viewportWidth / layout.Width, Minimum, Maximum);

    public static double FitPage(double viewportWidth, double viewportHeight, PageBox page) =>
        Math.Clamp(Math.Min(viewportWidth / (page.Width + 2 * DocumentLayout.Margin),
                            viewportHeight / (page.Height + 2 * DocumentLayout.Margin)), Minimum, Maximum);
}

/// <summary>Keeps the most recently used values within a size budget. Not thread-safe.</summary>
public sealed class LruCache<TKey, TValue>(long budget, Func<TValue, long> sizeOf) where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _nodes = [];
    private readonly LinkedList<(TKey Key, TValue Value)> _order = new(); // newest first

    public long Bytes { get; private set; }

    public bool TryGet(TKey key, out TValue value)
    {
        if (_nodes.TryGetValue(key, out var node))
        {
            _order.Remove(node);
            _order.AddFirst(node);
            value = node.Value.Value;
            return true;
        }
        value = default!;
        return false;
    }

    public void Add(TKey key, TValue value)
    {
        if (_nodes.TryGetValue(key, out var old)) Drop(old);
        _nodes[key] = _order.AddFirst((key, value));
        Bytes += sizeOf(value);
        while (Bytes > budget && _order.Count > 1) Drop(_order.Last!);
    }

    public void RemoveWhere(Func<TKey, bool> match)
    {
        foreach (var node in _nodes.Values.Where(n => match(n.Value.Key)).ToArray()) Drop(node);
    }

    private void Drop(LinkedListNode<(TKey Key, TValue Value)> node)
    {
        _order.Remove(node);
        _nodes.Remove(node.Value.Key);
        Bytes -= sizeOf(node.Value.Value);
    }
}
