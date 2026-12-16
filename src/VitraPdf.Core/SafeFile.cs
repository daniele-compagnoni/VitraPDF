namespace VitraPdf.Core;

/// <summary>
/// Writing where a file may already be. The new content is made beside the target and swapped in,
/// so a full disk or a crash half way leaves what was there, and never part of each.
/// </summary>
public static class SafeFile
{
    public static void Copy(string source, string target)
    {
        using var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Write(target, from.CopyTo);
    }

    public static void Write(string target, ReadOnlyMemory<byte> content) => Write(target, to => to.Write(content.Span));

    public static void Write(string target, Action<Stream> write)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target))!, $".{Guid.NewGuid():N}.vitrapdf-tmp");
        try
        {
            using (var to = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                write(to);
                to.Flush(flushToDisk: true);
            }
            File.Move(temporary, target, overwrite: true);
        }
        catch
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Waits until a file another program or process wrote is really on the disk.</summary>
    public static void Flush(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        file.Flush(flushToDisk: true);
    }
}
