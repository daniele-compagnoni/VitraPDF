using VitraPdf.Core;

namespace VitraPdf.RenderHost;

/// <summary>A document as the workers know it. A reloaded file gets a new id.</summary>
public sealed record DocumentRef(int Id, string Path, string? Password = null)
{
    private static int _last;

    public static DocumentRef For(string path, string? password = null) => new(Interlocked.Increment(ref _last), path, password);
}

public enum OpenStatus : byte
{
    Ok,
    NeedsPassword,
    Failed,
}

/// <summary>What a document says about itself, for the library.</summary>
public sealed record DocumentNames(string Title, string Author, string Subject, string Keywords, string Created);

public sealed record DocumentInfo(OpenStatus Status, IReadOnlyList<PageSize> Pages, bool MayPrint = true, DocumentRights Rights = DocumentRights.None);

internal enum Command : byte
{
    Info,
    Render,
    Close,
    Text,
    Search,
    Links,
    Outline,
    Crash, // for tests: stands in for a native crash inside PDFium
    PrintStart,
    PrintPage,
    PrintEnd,
    Details,
    Words,
}

/// <summary>Messages between the app and a worker. Pixels travel through shared memory, not through here.</summary>
internal static class Protocol
{
    public const int SharedCapacity = 64 * 1024 * 1024;

    public static void Write(this BinaryWriter writer, DocumentRef document)
    {
        writer.Write(document.Id);
        writer.Write(document.Path);
        writer.Write(document.Password is not null);
        if (document.Password is not null) writer.Write(document.Password);
    }

    public static DocumentRef ReadDocumentRef(this BinaryReader reader) =>
        new(reader.ReadInt32(), reader.ReadString(), reader.ReadBoolean() ? reader.ReadString() : null);

    public static void Write(this BinaryWriter writer, NormRect area)
    {
        writer.Write(area.Left);
        writer.Write(area.Top);
        writer.Write(area.Right);
        writer.Write(area.Bottom);
    }

    public static NormRect ReadRect(this BinaryReader reader) =>
        new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

    public static void WriteList<T>(this BinaryWriter writer, IReadOnlyList<T> items, Action<T> write)
    {
        writer.Write(items.Count);
        foreach (var item in items) write(item);
    }

    /// <summary>More than any real document has of anything that travels as a list, and little enough to allocate.</summary>
    public const int MostItems = 8_000_000;

    /// <summary>How many items follow. The worker may have been taken over, so its word is not enough.</summary>
    public static int ReadCount(this BinaryReader reader)
    {
        int count = reader.ReadInt32();
        return count is >= 0 and <= MostItems ? count : throw new IOException("A worker sent a count that cannot be right.");
    }

    public static T[] ReadList<T>(this BinaryReader reader, Func<T> read)
    {
        var items = new T[reader.ReadCount()];
        for (int i = 0; i < items.Length; i++) items[i] = read();
        return items;
    }
}
