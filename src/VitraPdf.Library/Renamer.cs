using VitraPdf.Core;

namespace VitraPdf.Library;

/// <summary>Renames files of the library, and puts the names back.</summary>
public static class Renamer
{
    /// <summary>Does what it can of a plan; a file that cannot be moved stays as it was.</summary>
    /// <returns>What was renamed. Kept, so it can be undone.</returns>
    public static IReadOnlyList<Rename> Apply(LibraryStore store, IReadOnlyList<Rename> plan)
    {
        var done = new List<Rename>();
        foreach (var rename in plan)
            if (!string.Equals(rename.From, rename.To, StringComparison.Ordinal) && Move(store, rename.From, rename.To))
            {
                done.Add(rename);
                store.KeepRenames(done); // after each, so a stop half way can still be undone
            }
        return done;
    }

    /// <returns>What was put back.</returns>
    public static IReadOnlyList<Rename> Undo(LibraryStore store)
    {
        var undone = new List<Rename>();
        var left = new List<Rename>();
        foreach (var rename in store.LastRenames())
            if (Move(store, rename.To, rename.From)) undone.Add(rename);
            else left.Add(rename);
        left.Reverse(); // kept oldest first
        store.KeepRenames(left);
        return undone;
    }

    private static bool Move(LibraryStore store, string from, string to)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to); // never over another file
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
        store.Renamed(from, to);
        return true;
    }
}
