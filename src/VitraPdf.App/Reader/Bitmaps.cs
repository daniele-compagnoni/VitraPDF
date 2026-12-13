using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using VitraPdf.Core;
using VitraPdf.RenderHost;

namespace VitraPdf.App.Reader;

/// <summary>Rendered pages kept in memory, shared by all tabs. UI thread only.</summary>
internal static class Bitmaps
{
    /// <summary>Width in pixels of thumbnails, which also stand in for a page until it is sharp.</summary>
    public const int ThumbnailWidth = 200;

    public static LruCache<(int Document, int Page, int Width, TileRect Tile, int Turn, PageColours Colours), WriteableBitmap> Pages { get; }
        = new(64 * 1024 * 1024, Size);

    public static LruCache<(int Document, int Page, int Turn, PageColours Colours), WriteableBitmap> Thumbnails { get; }
        = new(16 * 1024 * 1024, Size);

    /// <summary>
    /// A bitmap is a tiny .NET object in front of a large native buffer, so the garbage collector
    /// sees no reason to run while hundreds of MB of discarded ones pile up. Ask it to.
    /// </summary>
    private const long CollectAfter = 32 * 1024 * 1024;
    private static long _sinceCollect;
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _quiet;

    public static void Forget(DocumentRef document)
    {
        Pages.RemoveWhere(k => k.Document == document.Id);
        Thumbnails.RemoveWhere(k => k.Document == document.Id);
    }

    public static WriteableBitmap From(RenderedBitmap rendered)
    {
        var bitmap = new WriteableBitmap(rendered.Width, rendered.Height);
        using (var buffer = bitmap.PixelBuffer.AsStream()) buffer.Write(rendered.Pixels);
        if ((_sinceCollect += rendered.Length) > CollectAfter) Collect();

        // And once more when rendering has stopped, for what was dropped last.
        if (_quiet is null)
        {
            _quiet = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
            _quiet.Interval = TimeSpan.FromSeconds(2);
            _quiet.IsRepeating = false;
            _quiet.Tick += (_, _) => Collect();
        }
        _quiet.Stop();
        _quiet.Start();
        return bitmap;
    }

    private static void Collect()
    {
        _sinceCollect = 0;
        GC.Collect(2, GCCollectionMode.Forced, blocking: false); // in the background
    }

    /// <param name="size">The page's size before turning.</param>
    /// <returns>Null when the page cannot be drawn.</returns>
    public static async Task<WriteableBitmap?> ThumbnailAsync(DocumentRef document, int page, PageSize size,
        RenderPriority priority, CancellationToken cancel, int turn = 0, PageColours colours = PageColours.Original)
    {
        var key = (document.Id, page, turn, colours);
        if (Thumbnails.TryGet(key, out var cached)) return cached;

        var shown = size.Turned(turn);
        int height = Math.Clamp((int)Math.Round(ThumbnailWidth * shown.Height / shown.Width), 1, 2000);
        using var rendered = await Program.Renderer.RenderAsync(document, page, ThumbnailWidth, height,
            new TileRect(0, 0, ThumbnailWidth, height), priority, cancel, turn, colours);
        if (rendered is null) return null;
        var bitmap = From(rendered);
        Thumbnails.Add(key, bitmap);
        return bitmap;
    }

    private static long Size(WriteableBitmap bitmap) => 4L * bitmap.PixelWidth * bitmap.PixelHeight;
}
