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
    public static WorkerConnection StartProcess(string program, string argument)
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
        var pages = new PageSize[_reader.ReadInt32()];
        for (int i = 0; i < pages.Length; i++) pages[i] = new PageSize(_reader.ReadSingle(), _reader.ReadSingle());
        return new DocumentInfo(status, pages);
    }

    /// <summary>Fills <paramref name="pixels"/> with BGRA rows of the tile.</summary>
    /// <returns>False when the page could not be drawn.</returns>
    public bool Render(DocumentRef document, int page, int pageWidth, int pageHeight, TileRect tile, Span<byte> pixels)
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
        _writer.Flush();

        if (!_reader.ReadBoolean()) return false;
        _view.SafeMemoryMappedViewHandle.ReadSpan(0, pixels[..(tile.Width * tile.Height * 4)]);
        return true;
    }

    public void Close(int documentId)
    {
        _writer.Write((byte)Command.Close);
        _writer.Write(documentId);
        _writer.Flush();
        _reader.ReadBoolean();
        Documents.Remove(documentId);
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
