namespace PoeRegex.Core.Compilation;

/// <summary>
/// Non-mod item-property searches shared by the compiler and import paths.
/// The Quality property line is <c>Quality: +N%</c>; <c>lity:</c> is the
/// shortest property-specific literal that does not match Rarity, Quantity,
/// or mod text mentioning Quality.
/// </summary>
public static class ItemPropertyTerms
{
    public const string Quality = "lity:";
    public const string QualityAlias = "Quality:";

    public static bool IsQualityFragment(string fragment)
    {
        var value = fragment.Trim();
        return string.Equals(value, Quality, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(value, QualityAlias, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Adds the Quality property as another OR alternative in a positive
    /// block so a query can express <c>normal matches OR any quality item</c>.
    /// </summary>
    public static string AddQualityAlternative(string phrase)
    {
        if (phrase.Length == 0) return Quality;
        if (HasQualityAlternative(phrase)) return phrase;
        return phrase + "|" + Quality;
    }

    public static bool HasQualityAlternative(string phrase)
    {
        foreach (var part in SplitTopLevel(phrase))
            if (IsQualityFragment(part))
                return true;
        return false;
    }

    /// <summary>True when the phrase is only the Quality property (no other branch).</summary>
    public static bool IsQualityOnly(string phrase)
    {
        var parts = SplitTopLevel(phrase);
        return parts.Count == 1 && IsQualityFragment(parts[0]);
    }

    /// <summary>Rewrites the long <c>Quality:</c> alias to the canonical <c>lity:</c>.</summary>
    public static string NormalizeQualityAlias(string phrase)
    {
        var parts = SplitTopLevel(phrase);
        for (var i = 0; i < parts.Count; i++)
            if (IsQualityFragment(parts[i]))
                parts[i] = Quality;
        return string.Join("|", parts);
    }

    /// <summary>
    /// Removes a Quality alternative from a phrase, leaving the other
    /// alternatives in their original order. Returns false when none exists.
    /// </summary>
    public static bool TryRemoveQualityAlternative(string phrase, out string remaining)
    {
        var parts = SplitTopLevel(phrase);
        var removed = false;
        var kept = new List<string>(parts.Count);
        foreach (var part in parts)
        {
            if (IsQualityFragment(part))
            {
                removed = true;
                continue;
            }
            kept.Add(part);
        }
        remaining = string.Join("|", kept);
        return removed;
    }

    private static List<string> SplitTopLevel(string phrase)
    {
        var result = new List<string>();
        var start = 0;
        var depth = 0;
        var inClass = false;
        for (var i = 0; i < phrase.Length; i++)
        {
            var ch = phrase[i];
            if (ch == '\\') { i++; continue; }
            if (inClass)
            {
                if (ch == ']') inClass = false;
                continue;
            }
            switch (ch)
            {
                case '[': inClass = true; break;
                case '(': depth++; break;
                case ')': if (depth > 0) depth--; break;
                case '|' when depth == 0:
                    result.Add(phrase[start..i]);
                    start = i + 1;
                    break;
            }
        }
        result.Add(phrase[start..]);
        return result;
    }
}
