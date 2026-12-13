using System.Globalization;
using System.Text.RegularExpressions;

namespace VitraPdf.Core;

/// <summary>One entry of a document's information dictionary. Keys are written without the slash.</summary>
public sealed record InfoEntry(string Key, string Value);

/// <summary>What a document says about itself. An edit replaces the whole of it.</summary>
/// <param name="Info">The information dictionary's text entries, standard and custom.</param>
/// <param name="Xmp">The XMP metadata packet, or null for none.</param>
/// <param name="PageLayout">How a viewer is asked to arrange pages when opening, such as TwoPageLeft.</param>
/// <param name="PageMode">What a viewer is asked to show when opening, such as UseOutlines.</param>
/// <param name="RemoveHidden">Also drop metadata kept on single pages and by the programs that made them.</param>
public sealed record DocumentProperties(IReadOnlyList<InfoEntry> Info, string? Xmp = null, string Language = "",
    string PageLayout = "", string PageMode = "", bool RemoveHidden = false)
{
    public static DocumentProperties Empty { get; } = new([]);

    public static readonly string[] StandardKeys =
        ["Title", "Author", "Subject", "Keywords", "Creator", "Producer", "CreationDate", "ModDate"];

    public string this[string key] => Info.FirstOrDefault(e => e.Key == key)?.Value ?? "";

    /// <summary>Sets an entry, keeping its place; an empty value takes it out.</summary>
    public DocumentProperties With(string key, string value)
    {
        var entries = Info.ToList();
        int at = entries.FindIndex(e => e.Key == key);
        if (value.Length == 0)
        {
            if (at >= 0) entries.RemoveAt(at);
        }
        else if (at < 0) entries.Add(new InfoEntry(key, value));
        else entries[at] = new InfoEntry(key, value);
        return this with { Info = entries };
    }

    public bool Equals(DocumentProperties? other) => other is not null && Info.SequenceEqual(other.Info) && Xmp == other.Xmp
        && Language == other.Language && PageLayout == other.PageLayout && PageMode == other.PageMode && RemoveHidden == other.RemoveHidden;

    public override int GetHashCode() => HashCode.Combine(Info.Count, Xmp, Language, PageLayout, PageMode, RemoveHidden);
}

/// <summary>PDF writes dates as D:YYYYMMDDHHmmSS+HH'mm', with any tail left off.</summary>
public static partial class PdfDate
{
    [GeneratedRegex(@"^(?:D:)?(\d{4})(\d\d)?(\d\d)?(\d\d)?(\d\d)?(\d\d)?(?:(Z)|([+-])(\d\d)'?(\d\d)?'?)?")]
    private static partial Regex Pattern();

    public static DateTimeOffset? Parse(string text)
    {
        var match = Pattern().Match(text.Trim());
        if (!match.Success) return null;
        int Part(int group, int otherwise) => match.Groups[group].Success ? int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture) : otherwise;
        try
        {
            var offset = match.Groups[8].Success
                ? new TimeSpan(Part(9, 0), Part(10, 0), 0) * (match.Groups[8].Value == "-" ? -1 : 1)
                : TimeSpan.Zero;
            return new DateTimeOffset(Part(1, 0), Part(2, 1), Part(3, 1), Part(4, 0), Part(5, 0), Part(6, 0), offset);
        }
        catch (ArgumentException)
        {
            return null; // a month of 13 and the like
        }
    }

    public static string Format(DateTimeOffset date)
    {
        var offset = date.Offset;
        var zone = offset == TimeSpan.Zero ? "Z"
            : $"{(offset < TimeSpan.Zero ? '-' : '+')}{Math.Abs(offset.Hours):00}'{Math.Abs(offset.Minutes):00}'";
        return "D:" + date.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + zone;
    }
}

/// <summary>A change of password protection.</summary>
/// <param name="Remove">Take protection off; the rest is then ignored.</param>
/// <param name="UserPassword">Needed to open the document; may be empty.</param>
/// <param name="OwnerPassword">Lifts the restrictions.</param>
public sealed record SecurityChange(bool Remove, string UserPassword = "", string OwnerPassword = "",
    bool Print = true, bool Copy = true, bool Modify = true, bool Assemble = true, bool Comment = true, bool FillForms = true)
{
    public static SecurityChange None { get; } = new(true);
}
