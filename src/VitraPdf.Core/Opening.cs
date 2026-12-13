namespace VitraPdf.Core;

public static class LaunchArguments
{
    /// <summary>The PDF files named on a command line, as full paths. Anything else is ignored.</summary>
    public static string[] PdfFiles(IEnumerable<string> arguments, string workingFolder) =>
        arguments
            .Where(a => a.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            .Select(a => Path.GetFullPath(a, workingFolder))
            .Where(File.Exists)
            .ToArray();
}

/// <summary>The documents that have a tab, in tab order. One tab per file.</summary>
public sealed class OpenDocuments
{
    private readonly List<string> _paths = [];

    public IReadOnlyList<string> Paths => _paths;

    /// <returns>The tab for this file, and whether it had to be added.</returns>
    public (int Index, bool Added) Open(string path)
    {
        var full = Path.GetFullPath(path);
        int index = _paths.FindIndex(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) return (index, false);
        _paths.Add(full);
        return (_paths.Count - 1, true);
    }

    public void Close(int index) => _paths.RemoveAt(index);

    /// <summary>The tab's file was saved under another name.</summary>
    public void Rename(int index, string path) => _paths[index] = Path.GetFullPath(path);

    public void Move(int from, int to)
    {
        var path = _paths[from];
        _paths.RemoveAt(from);
        _paths.Insert(to, path);
    }
}
