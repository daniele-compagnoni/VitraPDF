using System.Globalization;

namespace VitraPdf.Core;

/// <summary>Finds things by name as they are typed, for the command palette and the library.</summary>
public static class Matching
{
    private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;

    public static bool Contains(string text, string part) => Compare.IndexOf(text, part, Loose) >= 0;

    /// <summary>
    /// How well a name answers what was typed: higher is better, null is not at all. Every word must
    /// be there: at the start of a word is best, then anywhere, then as letters in order.
    /// </summary>
    public static int? Score(string typed, string name)
    {
        int score = 0;
        foreach (var word in typed.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int at = Compare.IndexOf(name, word, Loose);
            if (at == 0) score += 100;
            else if (at > 0 && StartsWord(name, word)) score += 70;
            else if (at > 0) score += 40;
            else if (word.Length > 1 && InOrder(word, name)) score += 10;
            else return null;
        }
        return score * 1000 - name.Length; // of two that match as well, the shorter is nearer
    }

    private static bool StartsWord(string name, string word)
    {
        for (int i = 1; i < name.Length; i++)
            if (!char.IsLetterOrDigit(name[i - 1]) && Compare.IsPrefix(name.AsSpan(i), word, Loose)) return true;
        return false;
    }

    private static bool InOrder(string word, string name)
    {
        int next = 0;
        foreach (var c in name)
            if (next < word.Length && char.ToUpperInvariant(c) == char.ToUpperInvariant(word[next])) next++;
        return next == word.Length;
    }
}
