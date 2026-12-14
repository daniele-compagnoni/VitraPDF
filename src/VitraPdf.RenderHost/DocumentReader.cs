using VitraPdf.Core;

namespace VitraPdf.RenderHost;

/// <summary>
/// Reads documents for the library in a worker of its own, so it never waits on the one drawing
/// pages and a file that breaks PDFium costs only that file. Used from one thread at a time.
/// </summary>
public sealed class DocumentReader(Func<WorkerConnection> start, TimeSpan? timeout = null) : IDisposable
{
    private const int PagesAtOnce = 40, MostPages = 5000, CoverWidth = 96, CoverHeight = 128;

    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromMinutes(1);
    private WorkerConnection? _worker;

    public ExtractedDocument Read(string path, CancellationToken cancel = default)
    {
        var document = DocumentRef.For(path);
        try
        {
            var info = Ask(worker => worker.Info(document));
            if (info.Status == OpenStatus.NeedsPassword) return ExtractedDocument.Unreadable(IndexStatus.Locked);
            if (info.Status != OpenStatus.Ok) return ExtractedDocument.Unreadable(IndexStatus.Failed);

            var details = Ask(worker => worker.Details(document));
            var pages = new List<string>();
            for (int first = 0; first < Math.Min(info.Pages.Count, MostPages); first += PagesAtOnce)
            {
                cancel.ThrowIfCancellationRequested();
                pages.AddRange(Ask(worker => worker.Words(document, first, PagesAtOnce)));
            }

            var cover = info.Pages.Count > 0 ? Ask(worker => Draw(worker, document, info.Pages[0])) : null;
            Ask(worker =>
            {
                worker.Close(document.Id);
                return true;
            });
            return new ExtractedDocument(IndexStatus.Done, pages, info.Pages.Count, details.Title, details.Author,
                details.Subject, details.Keywords, PdfDate.Parse(details.Created)?.Year ?? 0, cover);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or ObjectDisposedException)
        {
            // The worker died or was stopped for taking too long. The next file gets a new one.
            Dispose();
            return ExtractedDocument.Unreadable(IndexStatus.Failed);
        }
    }

    private T Ask<T>(Func<WorkerConnection, T> request)
    {
        var worker = _worker ??= start();
        using (new Timer(static w => ((WorkerConnection)w!).Kill(), worker, _timeout, Timeout.InfiniteTimeSpan))
            return request(worker);
    }

    private static Cover? Draw(WorkerConnection worker, DocumentRef document, PageSize page)
    {
        double scale = Math.Min(CoverWidth / page.Width, CoverHeight / page.Height);
        int width = Math.Max((int)(page.Width * scale), 1), height = Math.Max((int)(page.Height * scale), 1);
        var pixels = new byte[width * height * 4];
        return worker.Render(document, 0, width, height, new TileRect(0, 0, width, height), pixels, 0, PageColours.Original)
            ? new Cover(width, height, pixels)
            : null;
    }

    public void Dispose() => Interlocked.Exchange(ref _worker, null)?.Dispose();
}
