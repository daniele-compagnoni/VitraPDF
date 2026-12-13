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

public sealed record DocumentInfo(OpenStatus Status, IReadOnlyList<PageSize> Pages);

internal enum Command : byte
{
    Info,
    Render,
    Close,
    Crash, // for tests: stands in for a native crash inside PDFium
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
}
