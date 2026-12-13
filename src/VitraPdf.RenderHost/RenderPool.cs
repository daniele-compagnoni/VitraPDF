using System.Runtime.InteropServices;
using VitraPdf.Core;

namespace VitraPdf.RenderHost;

/// <summary>Lower runs first.</summary>
public enum RenderPriority
{
    Preview,
    Visible,
    Nearby,
    Thumbnail,
    /// <summary>Searching the whole document.</summary>
    Background,
}

/// <summary>
/// BGRA pixels in native memory, freed on dispose. Pages are tens of MB each; on the managed heap
/// they would linger as garbage long after use.
/// </summary>
public sealed unsafe class RenderedBitmap : IDisposable
{
    private byte* _pixels;

    internal RenderedBitmap(int width, int height)
    {
        (Width, Height) = (width, height);
        _pixels = (byte*)NativeMemory.Alloc((nuint)Length);
    }

    public int Width { get; }

    public int Height { get; }

    public int Length => Width * Height * 4;

    public Span<byte> Pixels => _pixels is not null ? new Span<byte>(_pixels, Length) : throw new ObjectDisposedException(nameof(RenderedBitmap));

    public void Dispose()
    {
        NativeMemory.Free(_pixels);
        _pixels = null;
        GC.SuppressFinalize(this);
    }

    ~RenderedBitmap() => NativeMemory.Free(_pixels);
}

/// <summary>
/// A few worker processes fed from one priority queue. It starts with one and adds more only
/// when work is waiting. A worker that crashes or hangs is replaced and its request retried once.
/// </summary>
public sealed class RenderPool(Func<WorkerConnection> start, int maximumWorkers = 3, TimeSpan? timeout = null) : IDisposable
{
    private static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(5);

    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(30);
    private readonly object _gate = new();
    private readonly PriorityQueue<Job, (RenderPriority, long)> _queue = new();
    private readonly List<Thread> _threads = [];
    private readonly HashSet<int> _closed = [];
    private long _sequence;
    private int _idle;
    private bool _disposed;

    /// <summary>Raised when a worker had to be replaced.</summary>
    public event Action<Exception>? WorkerFailed;

    /// <summary>A worker outside the pool, for work that holds on to one, such as printing. Dispose it when done.</summary>
    public WorkerConnection StartDedicated() => start();

    /// <summary>Starts the first worker ahead of the first request.</summary>
    public void Warm()
    {
        lock (_gate)
            if (_threads.Count == 0) AddThread();
    }

    public Task<DocumentInfo> OpenAsync(DocumentRef document, CancellationToken cancel = default) =>
        Enqueue(RenderPriority.Visible, worker => worker.Info(document), cancel);

    /// <returns>Null when the page cannot be drawn.</returns>
    public Task<RenderedBitmap?> RenderAsync(DocumentRef document, int page, int pageWidth, int pageHeight, TileRect tile,
        RenderPriority priority, CancellationToken cancel = default, int turn = 0, PageColours colours = PageColours.Original) =>
        Enqueue(priority, worker =>
        {
            var bitmap = new RenderedBitmap(tile.Width, tile.Height);
            if (worker.Render(document, page, pageWidth, pageHeight, tile, bitmap.Pixels, turn, colours)) return bitmap;
            bitmap.Dispose();
            return null;
        }, cancel);

    public Task<PageText> TextAsync(DocumentRef document, int page, CancellationToken cancel = default) =>
        Enqueue(RenderPriority.Nearby, worker => worker.Text(document, page), cancel);

    public Task<IReadOnlyList<PageLink>> LinksAsync(DocumentRef document, int page, CancellationToken cancel = default) =>
        Enqueue(RenderPriority.Nearby, worker => worker.Links(document, page), cancel);

    public Task<IReadOnlyList<OutlineEntry>> OutlineAsync(DocumentRef document, CancellationToken cancel = default) =>
        Enqueue(RenderPriority.Nearby, worker => worker.Outline(document), cancel);

    /// <summary>Searches a run of pages. Call for successive runs, so results arrive as they are found.</summary>
    public Task<IReadOnlyList<SearchHit>> SearchAsync(DocumentRef document, string query, bool matchCase, bool wholeWord,
        int firstPage, int pages, int limit, CancellationToken cancel = default) =>
        Enqueue(RenderPriority.Background, worker => worker.Search(document, query, matchCase, wholeWord, firstPage, pages, limit), cancel);

    /// <summary>Workers forget the document before their next request.</summary>
    public void Close(DocumentRef document)
    {
        lock (_gate) _closed.Add(document.Id);
    }

    private Task<T> Enqueue<T>(RenderPriority priority, Func<WorkerConnection, T> work, CancellationToken cancel)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = new Job(worker =>
        {
            var result = work(worker);
            if (!done.TrySetResult(result)) (result as IDisposable)?.Dispose();
        }, error => done.TrySetException(error), () => done.TrySetCanceled(), cancel);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Newest first within a priority: what was asked for last is what is on screen now.
            _queue.Enqueue(job, (priority, -++_sequence));
            if (_threads.Count == 0 || (_queue.Count > _idle && _threads.Count < maximumWorkers)) AddThread();
            Monitor.Pulse(_gate);
        }
        return done.Task;
    }

    private void AddThread()
    {
        bool extra = _threads.Count > 0;
        var thread = new Thread(() => Loop(extra)) { IsBackground = true, Name = $"render {_threads.Count + 1}" };
        _threads.Add(thread);
        thread.Start();
    }

    /// <param name="extra">An extra worker gives its memory back when there has been nothing to do for a while.</param>
    private void Loop(bool extra)
    {
        WorkerConnection? worker = null;
        try
        {
            worker = TryStart();
            while (true)
            {
                Job job;
                int[] closed;
                lock (_gate)
                {
                    while (!_disposed && _queue.Count == 0)
                    {
                        _idle++;
                        bool woken = Monitor.Wait(_gate, extra && worker is not null ? IdleLimit : Timeout.InfiniteTimeSpan);
                        _idle--;
                        if (!woken && _queue.Count == 0)
                        {
                            worker!.Dispose(); // under the lock, but ending an idle worker is quick
                            worker = null;
                        }
                    }
                    if (_disposed) return;
                    job = _queue.Dequeue();
                    closed = worker is null ? [] : [.. worker.Documents.Where(_closed.Contains)];
                }

                if (job.Cancel.IsCancellationRequested) job.Cancelled();
                else worker = Do(job, worker, closed);
            }
        }
        finally
        {
            worker?.Dispose();
        }
    }

    private WorkerConnection? Do(Job job, WorkerConnection? worker, int[] closed)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                worker ??= start();
                using (new Timer(static w => ((WorkerConnection)w!).Kill(), worker, _timeout, Timeout.InfiniteTimeSpan))
                {
                    foreach (var id in closed) worker.Close(id);
                    closed = [];
                    job.Run(worker);
                }
                return worker;
            }
            catch (Exception error)
            {
                WorkerFailed?.Invoke(error);
                worker?.Dispose();
                worker = null;
                closed = [];
                if (attempt < 2) continue;
                job.Failed(error);
                return null;
            }
        }
    }

    private WorkerConnection? TryStart()
    {
        try
        {
            return start();
        }
        catch (Exception error)
        {
            WorkerFailed?.Invoke(error);
            return null; // the first job will try again and report
        }
    }

    public void Dispose()
    {
        Thread[] threads;
        lock (_gate)
        {
            _disposed = true;
            while (_queue.TryDequeue(out var job, out _)) job.Cancelled();
            threads = [.. _threads];
            Monitor.PulseAll(_gate);
        }
        foreach (var thread in threads) thread.Join(3000);
    }

    private sealed record Job(Action<WorkerConnection> Run, Action<Exception> Failed, Action Cancelled, CancellationToken Cancel);
}
