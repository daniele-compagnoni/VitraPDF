namespace VitraPdf.Core;

/// <summary>A page's size in PDF points (1/72 inch), after its own rotation.</summary>
public readonly record struct PageSize(float Width, float Height)
{
    /// <summary>The size as shown after turning by quarter turns.</summary>
    public PageSize Turned(int quarters) => (quarters & 1) == 0 ? this : new PageSize(Height, Width);
}

public enum LayoutMode
{
    Continuous,
    Single,
    TwoPages,
    /// <summary>Two pages side by side, with the first alone on the right like a book's cover.</summary>
    Book,
}

/// <summary>Where a page sits, in device-independent pixels at 100% zoom.</summary>
public readonly record struct PageBox(double X, double Y, double Width, double Height)
{
    public double Bottom => Y + Height;
}

/// <summary>Positions of pages in rows of one or two. Single-page view is a column of one.</summary>
public sealed class DocumentLayout
{
    public const double DipsPerPoint = 96.0 / 72.0;
    public const double Margin = 16;
    public const double Gap = 12;

    private readonly PageBox[] _boxes;
    private readonly List<(int First, int Count, double Bottom)> _rows = [];
    private readonly int[] _rowOfPage;

    public DocumentLayout(IReadOnlyList<PageSize> pages, LayoutMode mode = LayoutMode.Continuous)
    {
        _boxes = new PageBox[pages.Count];
        _rowOfPage = new int[pages.Count];
        bool paired = mode is LayoutMode.TwoPages or LayoutMode.Book;

        double widest = 0;
        foreach (var page in pages) widest = Math.Max(widest, page.Width * DipsPerPoint);
        Width = (paired ? 2 * widest + Gap : widest) + 2 * Margin;

        double y = Margin;
        for (int first = 0; first < pages.Count;)
        {
            bool alone = !paired || (mode == LayoutMode.Book && first == 0);
            int count = Math.Min(alone ? 1 : 2, pages.Count - first);
            double tallest = 0;
            for (int i = first; i < first + count; i++) tallest = Math.Max(tallest, pages[i].Height * DipsPerPoint);

            for (int i = first; i < first + count; i++)
            {
                double width = pages[i].Width * DipsPerPoint, height = pages[i].Height * DipsPerPoint;
                // Pairs meet at the spine; a book's cover is on the right of it.
                bool onRight = paired && (i > first || (mode == LayoutMode.Book && first == 0));
                double x = !paired ? (Width - width) / 2
                    : onRight ? Width / 2 + Gap / 2
                    : Width / 2 - Gap / 2 - width;
                _boxes[i] = new PageBox(x, y + (tallest - height) / 2, width, height);
                _rowOfPage[i] = _rows.Count;
            }
            _rows.Add((first, count, y + tallest));
            y += tallest + Gap;
            first += count;
        }
        Height = pages.Count == 0 ? 0 : y - Gap + Margin;
    }

    public double Width { get; }

    public double Height { get; }

    public int Count => _boxes.Length;

    public PageBox this[int index] => _boxes[index];

    /// <summary>The area covered by a page and the one beside it.</summary>
    public PageBox Spread(int page)
    {
        var (first, count, _) = _rows[_rowOfPage[page]];
        var box = _boxes[first];
        double left = box.X, top = box.Y, right = box.X + box.Width, bottom = box.Bottom;
        if (count == 2)
        {
            var other = _boxes[first + 1];
            (left, top) = (Math.Min(left, other.X), Math.Min(top, other.Y));
            (right, bottom) = (Math.Max(right, other.X + other.Width), Math.Max(bottom, other.Bottom));
        }
        return new PageBox(left, top, right - left, bottom - top);
    }

    /// <summary>The first page of the row after (1) or before (-1) the one holding a page; the page itself at either end.</summary>
    public int Step(int page, int direction)
    {
        int row = Math.Clamp(_rowOfPage[page] + Math.Sign(direction), 0, _rows.Count - 1);
        return row == _rowOfPage[page] ? page : _rows[row].First;
    }

    /// <returns>The first page of the first row that ends below <paramref name="y"/>, or of the last row.</returns>
    public int PageAt(double y) => _rows[RowAt(y)].First;

    /// <summary>The pages that overlap a band of the column.</summary>
    public (int First, int Last) Visible(double top, double bottom)
    {
        int first = RowAt(top), last = RowAt(bottom);
        if (last > first && _boxes[_rows[last].First].Y >= bottom) last--;
        return (_rows[first].First, _rows[last].First + _rows[last].Count - 1);
    }

    private int RowAt(double y)
    {
        int low = 0, high = _rows.Count - 1;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (_rows[middle].Bottom > y) high = middle;
            else low = middle + 1;
        }
        return low;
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
