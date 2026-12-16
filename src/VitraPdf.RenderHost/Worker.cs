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
        PrintSession? print = null;
        bool first = true;
        try
        {
            while (true)
            {
                Command command;
                try { command = (Command)reader.ReadByte(); }
                catch (EndOfStreamException) { return; } // the app is gone

                // A worker asked to print keeps its rights, which the spooler needs, and does nothing else.
                // Any other gives them up before it has read a byte of a document.
                if (first && ownProcess && command != Command.PrintStart) Sandbox.Enter();
                first = false;

                switch (command)
                {
                    case Command.Info:
                        Info(reader.ReadDocumentRef(), documents, writer);
                        break;
                    case Command.Render:
                        Render(reader, documents, writer, shared, view.Capacity);
                        break;
                    case Command.Text:
                        Text(reader, documents, writer);
                        break;
                    case Command.Search:
                        Search(reader, documents, writer);
                        break;
                    case Command.Links:
                        Links(reader, documents, writer);
                        break;
                    case Command.Outline:
                        Outline(reader, documents, writer);
                        break;
                    case Command.Details:
                        Details(reader, documents, writer);
                        break;
                    case Command.Words:
                        Words(reader, documents, writer);
                        break;
                    case Command.PrintStart:
                        print?.Dispose();
                        print = StartPrint(reader, writer);
                        break;
                    case Command.PrintPage:
                        int page = reader.ReadInt32();
                        var scale = (PrintScale)reader.ReadByte();
                        writer.Write(print?.Page(page, scale) ?? false);
                        break;
                    case Command.PrintEnd:
                        // Without Finish, disposing cancels the job.
                        bool finish = reader.ReadBoolean();
                        writer.Write(finish && (print?.Finish() ?? false));
                        print?.Dispose();
                        print = null;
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

                // Reopening costs under a millisecond and returns the memory.
                if (ownProcess && PrivateBytes() > MemoryBudget)
                {
                    foreach (var document in documents.Values) document.Dispose();
                    documents.Clear();
                    print?.Trim();
                }
                foreach (var document in documents.Values) document.ReleaseFile();
                print?.ReleaseFile();
                writer.Flush();
            }
        }
        finally
        {
            print?.Dispose();
            foreach (var document in documents.Values) document.Dispose();
            view.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }

    private static PrintSession? StartPrint(BinaryReader reader, BinaryWriter writer)
    {
        var reference = reader.ReadDocumentRef();
        var printer = reader.ReadString();
        var settings = reader.ReadBytes(reader.ReadInt32());
        var title = reader.ReadString();
        var output = reader.ReadString();

        var (session, status) = PrintSession.Start(reference, printer, settings.Length > 0 ? settings : null,
            title, output.Length > 0 ? output : null);
        writer.Write((byte)status);
        return session;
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
        writer.Write(document.MayPrint);
        writer.Write((byte)document.Rights);
        writer.Write(document.PageCount);
        for (int i = 0; i < document.PageCount; i++)
        {
            var size = document.GetPageSize(i);
            writer.Write(size.Width);
            writer.Write(size.Height);
        }
    }

    private static void Render(BinaryReader reader, Dictionary<int, PdfDocument> documents, BinaryWriter writer,
        byte* shared, long capacity)
    {
        var reference = reader.ReadDocumentRef();
        int page = reader.ReadInt32(), width = reader.ReadInt32(), height = reader.ReadInt32();
        var tile = new TileRect(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
        int turn = reader.ReadByte();
        var colours = (PageColours)reader.ReadByte();

        bool drawn = false;
        try
        {
            if (tile.Width > 0 && tile.Height > 0 && (long)tile.Width * tile.Height * 4 <= capacity)
                drawn = Get(reference, documents).Render(page, width, height, tile, shared, turn, colours);
        }
        catch (Exception error) when (error is PdfOpenException or IOException or UnauthorizedAccessException)
        {
        }
        writer.Write(drawn);
    }

    private static void Text(BinaryReader reader, Dictionary<int, PdfDocument> documents, BinaryWriter writer)
    {
        var reference = reader.ReadDocumentRef();
        int page = reader.ReadInt32();
        var text = Read(reference, documents, d => d.GetText(page), PageText.Empty);
        writer.Write(text.Count);
        for (int i = 0; i < text.Count; i++)
        {
            writer.Write(text.Chars[i]);
            writer.Write(text.Boxes[i]);
        }
    }

    private static void Details(BinaryReader reader, Dictionary<int, PdfDocument> documents, BinaryWriter writer)
    {
        var reference = reader.ReadDocumentRef();
        var values = Read(reference, documents,
            d => new[] { d.GetInfo("Title"), d.GetInfo("Author"), d.GetInfo("Subject"), d.GetInfo("Keywords"), d.GetInfo("CreationDate") },
            ["", "", "", "", ""]);
        foreach (var value in values) writer.Write(value);
    }

    private static void Words(BinaryReader reader, Dictionary<int, PdfDocument> documents, BinaryWriter writer)
    {
        var reference = reader.ReadDocumentRef();
        int first = reader.ReadInt32(), count = reader.ReadInt32();
        var pages = Read(reference, documents,
            d => Enumerable.Range(first, Math.Clamp(d.PageCount - first, 0, count)).Select(d.GetWords).ToArray(), []);
        writer.WriteList(pages, writer.Write);
    }

    private static void Search(BinaryReader reader, Dictionary<int, PdfDocument> documents, BinaryWriter writer)
    {
        var reference = reader.ReadDocumentRef();
        var query = reader.ReadString();
        bool matchCase = reader.ReadBoolean(), wholeWord = reader.ReadBoolean();
        int first = reader.ReadInt32(), count = reader.ReadInt32(), limit = reader.ReadInt32();

        var hits = Read(reference, documents, document =>
        {
            var found = new List<SearchHit>();
            for (int page = first; page < Math.Min(first + count, document.PageCount) && found.Count < limit; page++)
                found.AddRange(document.Search(page, query, matchCase, wholeWord, limit - found.Count));
            return found;
        }, []);

        writer.WriteList(hits, hit =>
        {
            writer.Write(hit.Page);
            writer.Write(hit.Start);
            writer.Write(hit.Length);
            writer.Write(hit.Snippet);
            writer.WriteList(hit.Areas, writer.Write);
        });
    }

    private static void Links(BinaryReader reader, Dictionary<int, PdfDocument> documents, BinaryWriter writer)
    {
        var reference = reader.ReadDocumentRef();
        int page = reader.ReadInt32();
        writer.WriteList(Read(reference, documents, d => d.GetLinks(page), []), link =>
        {
            writer.Write(link.Area);
            writer.Write(link.Page);
            writer.Write(link.Top);
            writer.Write(link.Uri ?? "");
        });
    }

    private static void Outline(BinaryReader reader, Dictionary<int, PdfDocument> documents, BinaryWriter writer)
    {
        var reference = reader.ReadDocumentRef();
        writer.WriteList(Read(reference, documents, d => d.GetOutline(), []), entry =>
        {
            writer.Write(entry.Title);
            writer.Write(entry.Depth);
            writer.Write(entry.Page);
            writer.Write(entry.Top);
        });
    }

    /// <summary>Runs a query against a document; a file that cannot be read gives the fallback.</summary>
    private static T Read<T>(DocumentRef reference, Dictionary<int, PdfDocument> documents, Func<PdfDocument, T> query, T fallback)
    {
        try
        {
            return query(Get(reference, documents));
        }
        catch (Exception error) when (error is PdfOpenException or IOException or UnauthorizedAccessException)
        {
            return fallback;
        }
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
