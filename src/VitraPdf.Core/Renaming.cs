using System.Text;
using System.Text.RegularExpressions;

namespace VitraPdf.Core;

/// <summary>What a name pattern can draw on.</summary>
public sealed record NameParts(string Path, string Title, string Author, string Subject, int Year, int Pages);

/// <summary>One file and the name it would get.</summary>
public sealed record Rename(string From, string To);

/// <summary>Names made from a pattern such as <c>{author} - {title} ({year})</c>.</summary>
public static partial class RenamePattern
{
    private const int Longest = 150;

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Token();

    [GeneratedRegex(@"\(\s*\)|\[\s*\]")]
    private static partial Regex EmptyBrackets();

    [GeneratedRegex(@"(\s+[-–—_,]){2,}(?=\s|$)")]
    private static partial Regex RepeatedSeparators();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceName();

    /// <summary>
    /// The path the pattern gives, without any clash resolved. A slash in the pattern makes a folder;
    /// one inside a title does not. A part that comes out empty is left out, and when nothing is left
    /// the file keeps its name.
    /// </summary>
    /// <param name="folder">Where the new names start, or null for the folder the file is in.</param>
    public static string Target(string pattern, NameParts parts, string? folder = null)
    {
        var name = Path.GetFileNameWithoutExtension(parts.Path);
        var pieces = new List<string>();
        foreach (var segment in pattern.Split('/', '\\'))
        {
            var filled = Token().Replace(segment, match => Safe(match.Groups[1].Value.ToLowerInvariant() switch
            {
                "name" => name,
                "title" => parts.Title,
                "author" => parts.Author,
                "subject" => parts.Subject,
                "year" => parts.Year > 0 ? parts.Year.ToString() : "",
                "pages" => parts.Pages > 0 ? parts.Pages.ToString() : "",
                _ => match.Value,
            }));
            var clean = Tidy(filled);
            if (clean.Length > 0) pieces.Add(clean);
        }

        // Only separators and no value, such as " - ", is not a name.
        if (pieces.Count == 0 || !pieces[^1].Any(char.IsLetterOrDigit)) return parts.Path;
        var file = pieces[^1];
        if (file.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) file = file[..^4];
        pieces[^1] = file + ".pdf";
        return Path.Combine([folder ?? Path.GetDirectoryName(parts.Path) ?? "", .. pieces]);
    }

    /// <summary>
    /// The new names for several files. Where two would get the same name, or one is already taken,
    /// a number is added; a file is never put over another.
    /// </summary>
    public static IReadOnlyList<Rename> Plan(string pattern, IEnumerable<NameParts> files, Func<string, bool> exists, string? folder = null)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plan = new List<Rename>();
        foreach (var file in files)
        {
            var wanted = Target(pattern, file, folder);
            var target = wanted;
            for (int number = 2; !Free(target); number++)
                target = Path.Combine(Path.GetDirectoryName(wanted)!, $"{Path.GetFileNameWithoutExtension(wanted)} ({number}).pdf");
            taken.Add(target);
            plan.Add(new Rename(file.Path, target));

            // A file's own name is free to it, so it may also change only the capitals.
            bool Free(string path) => !taken.Contains(path) && (path.Equals(file.Path, StringComparison.OrdinalIgnoreCase) || !exists(path));
        }
        return plan;
    }

    /// <summary>A value made safe to stand inside a file name.</summary>
    private static string Safe(string value)
    {
        var safe = new StringBuilder(value.Length);
        foreach (var c in value)
            safe.Append(c switch
            {
                ':' => " -",
                '"' => "'",
                '<' or '>' or '|' or '?' or '*' or '/' or '\\' => "-",
                _ when char.IsControl(c) => " ",
                _ => c.ToString(),
            });
        return safe.ToString().Trim();
    }

    private static string Tidy(string segment)
    {
        var text = Safe(segment.Replace(": ", " - "));
        text = EmptyBrackets().Replace(text, "");
        text = RepeatedSeparators().Replace(text, "$1");
        text = Spaces().Replace(text, " ").Trim(' ', '-', '–', '—', '_', ',', '.');
        if (text.Length > Longest) text = text[..Longest].TrimEnd(' ', '.', '-');
        return DeviceName().IsMatch(text) ? "_" + text : text;
    }
}
