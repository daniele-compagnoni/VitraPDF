using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using VitraPdf.Core;
using VitraPdf.Pdfium;

namespace VitraPdf.RenderHost;

/// <summary>
/// The worker side. It owns PDFium, takes commands from one stream, answers on another
/// and draws straight into a block of shared memory.
/// </summary>
public static unsafe partial class Worker
{
    /// <summary>PDFium keeps image data for every page it has shown; past this, documents are reopened.</summary>
    private const long MemoryBudget = 64 * 1024 * 1024;

    /// <summary>Entry point of a worker process.</summary>
    public static int Run(string mapName)
    {
        // Without this, Windows Error Reporting holds a crashed worker open for seconds.
        SetErrorMode(0x0001 | 0x0002); // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX
        Serve(mapName, Console.OpenStandardInput(), Console.OpenStandardOutput(), ownProcess: true);
        return 0;
    }

    /// <summary>Serves until the other side closes its stream. Separate from <see cref="Run"/> so tests can use a thread.</summary>
    public static void Serve(string mapName, Stream input, Stream output, bool ownProcess = false)
    {
        using var map = MemoryMappedFile.OpenExisting(mapName);
        using var view = map.CreateViewAccessor();
        byte* shared = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref shared);

        var reader = new BinaryReader(input);
        var writer = new BinaryWriter(output);
        var documents = new Dictionary<int, PdfDocument>();
        try
        {
            while (true)
            {
                Command command;
                try { command = (Command)reader.ReadByte(); }
                catch (EndOfStreamException) { return; } // the app is gone

                switch (command)
                {
                    case Command.Info:
                        Info(reader.ReadDocumentRef(), documents, writer);
                        break;
                    case Command.Render:
                        Render(reader, documents, writer, shared, view.Capacity, ownProcess);
                        break;
                    case Command.Close:
                        if (documents.Remove(reader.ReadInt32(), out var closed)) closed.Dispose();
                        writer.Write(true);
                        break;
                    case Command.Crash when ownProcess:
                        Marshal.WriteInt32(unchecked((nint)0x7FFF_FFFF_0000), 1);
                        break;
                    default:
                        return;
                }

                foreach (var document in documents.Values) document.ReleaseFile();
                writer.Flush();
            }
        }
        finally
        {
            foreach (var document in documents.Values) document.Dispose();
            view.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }

    private static PdfDocument Get(DocumentRef reference, Dictionary<int, PdfDocument> documents)
    {
        if (!documents.TryGetValue(reference.Id, out var document))
            documents[reference.Id] = document = PdfDocument.Open(reference.Path, reference.Password);
        return document;
    }

    private static void Info(DocumentRef reference, Dictionary<int, PdfDocument> documents, BinaryWriter writer)
    {
        PdfDocument document;
        try
        {
            document = Get(reference, documents);
        }
        catch (PdfOpenException error)
        {
            writer.Write((byte)(error.NeedsPassword ? OpenStatus.NeedsPassword : OpenStatus.Failed));
            return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            writer.Write((byte)OpenStatus.Failed);
            return;
        }

        writer.Write((byte)OpenStatus.Ok);
        writer.Write(document.PageCount);
        for (int i = 0; i < document.PageCount; i++)
        {
            var size = document.GetPageSize(i);
            writer.Write(size.Width);
            writer.Write(size.Height);
        }
    }

    private static void Render(BinaryReader reader, Dictionary<int, PdfDocument> documents, BinaryWriter writer,
        byte* shared, long capacity, bool ownProcess)
    {
        var reference = reader.ReadDocumentRef();
        int page = reader.ReadInt32(), width = reader.ReadInt32(), height = reader.ReadInt32();
        var tile = new TileRect(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());

        bool drawn = false;
        try
        {
            if (tile.Width > 0 && tile.Height > 0 && (long)tile.Width * tile.Height * 4 <= capacity)
                drawn = Get(reference, documents).Render(page, width, height, tile, shared);
        }
        catch (Exception error) when (error is PdfOpenException or IOException or UnauthorizedAccessException)
        {
        }
        writer.Write(drawn);

        // Reopening costs under a millisecond and returns the memory.
        if (ownProcess && PrivateBytes() > MemoryBudget && documents.Remove(reference.Id, out var document))
            document.Dispose();
    }

    private static long PrivateBytes()
    {
        var counters = new MemoryCounters { Size = (uint)sizeof(MemoryCounters) };
        return K32GetProcessMemoryInfo(-1 /* this process */, &counters, counters.Size) ? (long)counters.PagefileUsage : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public uint Size, PageFaults;
        public nuint PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool, PagefileUsage, PeakPagefileUsage;
    }

    [LibraryImport("kernel32")]
    private static partial uint SetErrorMode(uint mode);

    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool K32GetProcessMemoryInfo(nint process, MemoryCounters* counters, uint size);
}
