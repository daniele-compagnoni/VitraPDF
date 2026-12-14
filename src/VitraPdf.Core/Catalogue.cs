using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VitraPdf.Core;

public enum ReadingStatus
{
    None,
    ToRead,
    Reading,
    Done,
}

/// <summary>How far the library has got with reading a file.</summary>
public enum IndexStatus
{
    Pending,
    Done,
    /// <summary>It needs a password, so its text is not searched.</summary>
    Locked,
    Failed,
    /// <summary>Kept in the cloud only; reading it would download it.</summary>
    OnlineOnly,
}

/// <summary>A small picture of a first page, as BGRA rows.</summary>
public sealed record Cover(int Width, int Height, byte[] Pixels);

/// <summary>What was read from a document for the library.</summary>
public sealed record ExtractedDocument(IndexStatus Status, IReadOnlyList<string> Pages, int PageCount = 0,
    string Title = "", string Author = "", string Subject = "", string Keywords = "", int Year = 0, Cover? Cover = null)
{
    public static ExtractedDocument Unreadable(IndexStatus status) => new(status, []);
}

/// <summary>What to show of the library. A smart collection is one of these, kept under a name.</summary>
/// <param name="Text">Words to find in names, details and pages.</param>
/// <param name="Collection">A collection picked by hand, or 0.</param>
/// <param name="Missing">Only documents whose file cannot be found.</param>
public sealed record LibraryQuery(string Text = "", string Tag = "", ReadingStatus? Status = null,
    bool Favourite = false, long Collection = 0, bool Missing = false)
{
    public static LibraryQuery All { get; } = new();

    public string ToJson() => JsonSerializer.Serialize(this, CatalogueJson.Default.LibraryQuery);

    public static LibraryQuery FromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, CatalogueJson.Default.LibraryQuery) ?? All;
        }
        catch (JsonException)
        {
            return All;
        }
    }
}

[JsonSerializable(typeof(LibraryQuery))]
internal sealed partial class CatalogueJson : JsonSerializerContext;

/// <summary>Turns what someone typed into words and phrases, and those into a full-text query.</summary>
public static class SearchText
{
    /// <summary>Words, and phrases given in quotation marks, in the order typed.</summary>
    public static IReadOnlyList<(string Text, bool Quoted)> Terms(string typed)
    {
        var terms = new List<(string, bool)>();
        var term = new StringBuilder();
        bool quoted = false;
        foreach (var c in typed)
        {
            bool quote = c is '"' or '“' or '”';
            if (quote || (!quoted && char.IsWhiteSpace(c)))
            {
                Take();
                if (quote) quoted = !quoted;
            }
            else term.Append(c);
        }
        Take();
        return terms;

        void Take()
        {
            var text = term.ToString().Trim();
            term.Clear();
            if (text.Any(char.IsLetterOrDigit)) terms.Add((text, quoted));
        }
    }

    /// <summary>
    /// The queries to try on the page text, best first: the words as one phrase, then all of them
    /// anywhere on a page. The last word typed may be unfinished.
    /// </summary>
    public static IReadOnlyList<string> Queries(string typed)
    {
        var terms = Terms(typed);
        if (terms.Count == 0) return [];

        static string Quote(string text) => $"\"{text.Replace("\"", "\"\"")}\"";
        var each = terms.Select((t, i) => Quote(t.Text) + (i == terms.Count - 1 && !t.Quoted && t.Text.Length > 1 ? "*" : ""));
        var all = string.Join(" AND ", each);
        if (terms.Count < 2 || terms.Any(t => t.Quoted)) return [all];
        return [Quote(string.Join(' ', terms.Select(t => t.Text))) + "*", all];
    }
}

/// <summary>Makes page text fit for searching.</summary>
public static class PageWords
{
    /// <summary>
    /// Joins words broken across lines, spells out ligatures and keeps one space between words.
    /// </summary>
    public static string Clean(IEnumerable<int> codes)
    {
        var text = new StringBuilder();
        bool space = false, broken = false;
        foreach (var code in codes)
        {
            // What PDFium puts where a word was split at the end of a line.
            if (code is 0x02 or 0xFFFE or 0xAD)
            {
                broken = true;
                continue;
            }
            // Code points that are not characters would stop the normalising below.
            if (!Rune.IsValid(code) || code == 0 || (code & 0xFFFE) == 0xFFFE || code is >= 0xFDD0 and <= 0xFDEF) continue;
            var rune = new Rune(code);
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
            {
                space = !broken;
                continue;
            }
            if (space && text.Length > 0) text.Append(' ');
            space = broken = false;
            text.Append(rune.ToString());
        }
        return text.ToString().Normalize(NormalizationForm.FormKC);
    }

    /// <summary>
    /// A fingerprint of the words themselves: texts that differ a little give numbers that differ in
    /// few bits. 0 when there is too little text to tell documents apart.
    /// </summary>
    public static long Likeness(IEnumerable<string> pages)
    {
        const int Least = 40;
        var weights = new int[64];
        ulong first = 0, second = 0;
        int words = 0;
        foreach (var page in pages)
        {
            ulong word = 14695981039346656037;
            bool inWord = false;
            foreach (var c in page)
            {
                if (char.IsLetterOrDigit(c))
                {
                    word = (word ^ char.ToLowerInvariant(c)) * 1099511628211;
                    inWord = true;
                }
                else if (inWord) Take();
            }
            if (inWord) Take();

            void Take()
            {
                // Each run of three words votes on every bit.
                if (++words >= 3)
                {
                    ulong run = Mix(Mix(first) * 31 + Mix(second) * 17 + word);
                    for (int bit = 0; bit < 64; bit++) weights[bit] += (run >> bit & 1) != 0 ? 1 : -1;
                }
                (first, second) = (second, word);
                word = 14695981039346656037;
                inWord = false;
            }
        }
        if (words < Least) return 0;
        long likeness = 0;
        for (int bit = 0; bit < 64; bit++)
            if (weights[bit] > 0) likeness |= 1L << bit;
        return likeness;
    }

    private static ulong Mix(ulong value)
    {
        value ^= value >> 30;
        value *= 0xBF58476D1CE4E5B9;
        value ^= value >> 27;
        value *= 0x94D049BB133111EB;
        return value ^ (value >> 31);
    }
}
