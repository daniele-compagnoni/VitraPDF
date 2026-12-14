using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using VitraPdf.Core;

namespace VitraPdf.RenderHost;

/// <summary>The app's handle on one worker. Used by one thread at a time.</summary>
public sealed class WorkerConnection : IDisposable
{
    private static int _last;

    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    private readonly BinaryReader _reader;
    private readonly BinaryWriter _writer;
    private readonly Action _kill;
    private readonly Action _wait;

    private WorkerConnection(MemoryMappedFile map, Stream toWorker, Stream fromWorker, Action kill, Action wait)
    {
        (_map, _kill, _wait) = (map, kill, wait);
        _view = map.CreateViewAccessor();
        _writer = new BinaryWriter(toWorker);
        _reader = new BinaryReader(fromWorker);
    }

    /// <summary>The documents this worker has been asked about.</summary>
    internal HashSet<int> Documents { get; } = [];

    private static (string Name, MemoryMappedFile Map) CreateMap()
    {
        var name = $"VitraPDF-render-{Environment.ProcessId}-{Interlocked.Increment(ref _last)}";
        return (name, MemoryMappedFile.CreateNew(name, Protocol.SharedCapacity));
    }

    /// <param name="program">A program that calls <see cref="Worker.Run"/> when given the argument and a name.</param>
    /// <param name="quiet">For work nobody is waiting on: it gives way to everything else.</param>
    public static WorkerConnection StartProcess(string program, string argument, bool quiet = false)
    {
        var (name, map) = CreateMap();
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        start.ArgumentList.Add(argument);
        start.ArgumentList.Add(name);
        var process = Process.Start(start)!;
        if (quiet)
        {
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }

        return new WorkerConnection(map, process.StandardInput.BaseStream, process.StandardOutput.BaseStream,
            kill: () =>
            {
                try { process.Kill(); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            },
            wait: () =>
            {
                if (!process.WaitForExit(2000)) process.Kill();
                process.Dispose();
            });
    }

    /// <summary>A worker on a thread of this process, for tests. It cannot survive a crash in PDFium.</summary>
    public static WorkerConnection StartThread()
    {
        var (name, map) = CreateMap();
        var toWorker = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
        var workerIn = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, toWorker.ClientSafePipeHandle);
        var fromWorker = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.In);
        var workerOut = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.Out, fromWorker.ClientSafePipeHandle);

        var thread = new Thread(() =>
        {
            using (workerIn)
            using (workerOut)
                Worker.Serve(name, workerIn, workerOut);
        }) { IsBackground = true };
        thread.Start();

        return new WorkerConnection(map, toWorker, fromWorker, kill: toWorker.Dispose, wait: () => thread.Join(2000));
    }

    public DocumentInfo Info(DocumentRef document)
    {
        Documents.Add(document.Id);
        _writer.Write((byte)Command.Info);
        _writer.Write(document);
        _writer.Flush();

        var status = (OpenStatus)_reader.ReadByte();
        if (status != OpenStatus.Ok) return new DocumentInfo(status, []);
        bool mayPrint = _reader.ReadBoolean();
        var rights = (DocumentRights)_reader.ReadByte();
        var pages = new PageSize[_reader.ReadInt32()];
        for (int i = 0; i < pages.Length; i++) pages[i] = new PageSize(_reader.ReadSingle(), _reader.ReadSingle());
        return new DocumentInfo(status, pages, mayPrint, rights);
    }

    /// <summary>Fills <paramref name="pixels"/> with BGRA rows of the tile.</summary>
    /// <returns>False when the page could not be drawn.</returns>
    public bool Render(DocumentRef document, int page, int pageWidth, int pageHeight, TileRect tile, Span<byte> pixels,
        int turn, PageColours colours)
    {
        Documents.Add(document.Id);
        _writer.Write((byte)Command.Render);
        _writer.Write(document);
        _writer.Write(page);
        _writer.Write(pageWidth);
        _writer.Write(pageHeight);
        _writer.Write(tile.X);
        _writer.Write(tile.Y);
        _writer.Write(tile.Width);
        _writer.Write(tile.Height);
        _writer.Write((byte)turn);
        _writer.Write((byte)colours);
        _writer.Flush();

        if (!_reader.ReadBoolean()) return false;
        _view.SafeMemoryMappedViewHandle.ReadSpan(0, pixels[..(tile.Width * tile.Height * 4)]);
        return true;
    }

    public PageText Text(DocumentRef document, int page)
    {
        Begin(Command.Text, document);
        _writer.Write(page);
        _writer.Flush();

        int count = _reader.ReadInt32();
        var chars = new int[count];
        var boxes = new NormRect[count];
        for (int i = 0; i < count; i++) (chars[i], boxes[i]) = (_reader.ReadInt32(), _reader.ReadRect());
        return new PageText(chars, boxes);
    }

    public DocumentNames Details(DocumentRef document)
    {
        Begin(Command.Details, document);
        _writer.Flush();
        return new DocumentNames(_reader.ReadString(), _reader.ReadString(), _reader.ReadString(), _reader.ReadString(), _reader.ReadString());
    }

    /// <summary>The words of a run of pages, one string each.</summary>
    public string[] Words(DocumentRef document, int firstPage, int pages)
    {
        Begin(Command.Words, document);
        _writer.Write(firstPage);
        _writer.Write(pages);
        _writer.Flush();
        return _reader.ReadList(_reader.ReadString);
    }

    public IReadOnlyList<SearchHit> Search(DocumentRef document, string query, bool matchCase, bool wholeWord, int firstPage, int pages, int limit)
    {
        Begin(Command.Search, document);
        _writer.Write(query);
        _writer.Write(matchCase);
        _writer.Write(wholeWord);
        _writer.Write(firstPage);
        _writer.Write(pages);
        _writer.Write(limit);
        _writer.Flush();

        return _reader.ReadList(() => new SearchHit(_reader.ReadInt32(), _reader.ReadInt32(), _reader.ReadInt32(),
            _reader.ReadString(), _reader.ReadList(_reader.ReadRect)));
    }

    public IReadOnlyList<PageLink> Links(DocumentRef document, int page)
    {
        Begin(Command.Links, document);
        _writer.Write(page);
        _writer.Flush();

        return _reader.ReadList(() => new PageLink(_reader.ReadRect(), _reader.ReadInt32(), _reader.ReadSingle(),
            _reader.ReadString() is { Length: > 0 } uri ? uri : null));
    }

    public IReadOnlyList<OutlineEntry> Outline(DocumentRef document)
    {
        Begin(Command.Outline, document);
        _writer.Flush();

        return _reader.ReadList(() => new OutlineEntry(_reader.ReadString(), _reader.ReadInt32(), _reader.ReadInt32(), _reader.ReadSingle()));
    }

    private void Begin(Command command, DocumentRef document)
    {
        Documents.Add(document.Id);
        _writer.Write((byte)command);
        _writer.Write(document);
    }

    public void Close(int documentId)
    {
        _writer.Write((byte)Command.Close);
        _writer.Write(documentId);
        _writer.Flush();
        _reader.ReadBoolean();
        Documents.Remove(documentId);
    }

    /// <summary>Opens a print job. Use a worker of its own: a job holds it until <see cref="PrintEnd"/>.</summary>
    /// <param name="settings">The printer's settings (DEVMODE), or null for its defaults.</param>
    /// <param name="output">A file to print into instead of to the printer's port, or null.</param>
    public PrintStatus PrintStart(DocumentRef document, string printer, byte[]? settings, string title, string? output = null)
    {
        Begin(Command.PrintStart, document);
        _writer.Write(printer);
        _writer.Write(settings?.Length ?? 0);
        _writer.Write(settings ?? []);
        _writer.Write(title);
        _writer.Write(output ?? "");
        _writer.Flush();
        return (PrintStatus)_reader.ReadByte();
    }

    public bool PrintPage(int page, PrintScale scale)
    {
        _writer.Write((byte)Command.PrintPage);
        _writer.Write(page);
        _writer.Write((byte)scale);
        _writer.Flush();
        return _reader.ReadBoolean();
    }

    /// <param name="finish">False cancels the job.</param>
    public bool PrintEnd(bool finish)
    {
        _writer.Write((byte)Command.PrintEnd);
        _writer.Write(finish);
        _writer.Flush();
        return _reader.ReadBoolean();
    }

    /// <summary>Makes the worker crash, to test recovery.</summary>
    public void Crash()
    {
        _writer.Write((byte)Command.Crash);
        _writer.Flush();
    }

    /// <summary>Ends a worker that has stopped answering. A pending call then fails.</summary>
    public void Kill() => _kill();

    public void Dispose()
    {
        try { _writer.Dispose(); }
        catch (IOException) { }
        _wait();
        _reader.Dispose();
        _view.Dispose();
        _map.Dispose();
    }
}
