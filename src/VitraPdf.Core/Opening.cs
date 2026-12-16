namespace VitraPdf.Core;

public enum LaunchVerb { Open, Desk, Merge }

/// <summary>What the app was asked to do with some files, from a command line or another copy of the app.</summary>
public sealed record LaunchRequest(LaunchVerb Verb, IReadOnlyList<string> Files)
{
    private const string DeskArgument = "--desk", MergeArgument = "--merge";

    public static LaunchRequest Parse(IReadOnlyList<string> arguments, string workingFolder)
    {
        var verb = arguments.FirstOrDefault() switch
        {
            DeskArgument => LaunchVerb.Desk,
            MergeArgument => LaunchVerb.Merge,
            _ => LaunchVerb.Open,
        };
        return new LaunchRequest(verb, LaunchArguments.PdfFiles(arguments, workingFolder));
    }

    /// <summary>The same request as arguments, with full paths, to hand to the copy that is running.</summary>
    public string[] ToArguments() => Verb switch
    {
        LaunchVerb.Desk => [DeskArgument, .. Files],
        LaunchVerb.Merge => [MergeArgument, .. Files],
        _ => [.. Files],
    };
}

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
