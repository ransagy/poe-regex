namespace PoeRegex.Core;

/// <summary>
/// Item-class filter for a classless query (the All gear scope). The picker
/// uses a tri-state per class: neutral, included, or excluded. An empty scope
/// means every item class, so no class block is emitted.
/// </summary>
public sealed class ClassScope
{
    /// <summary>Classes that must match. When this list is non-empty it is the scope; excludes are redundant.</summary>
    public List<string> Included { get; set; } = [];

    /// <summary>Classes to reject when no class is explicitly included.</summary>
    public List<string> Excluded { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Included.Count == 0 && Excluded.Count == 0;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasIncluded => Included.Count > 0;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasExcluded => Excluded.Count > 0;

    public bool IsIncluded(string classId) => Included.Contains(classId, StringComparer.Ordinal);

    public bool IsExcluded(string classId) => Excluded.Contains(classId, StringComparer.Ordinal);

    /// <summary>
    /// Cycles one class neutral → included → excluded → neutral. Moving a
    /// class between states removes it from the other list, so a class is
    /// never both at once.
    /// </summary>
    public void Cycle(string classId)
    {
        if (string.IsNullOrWhiteSpace(classId)) return;
        if (Included.Remove(classId))
        {
            Excluded.Add(classId);
        }
        else if (Excluded.Remove(classId))
        {
            // back to neutral
        }
        else
        {
            Included.Add(classId);
        }
        Normalize();
    }

    public void Clear()
    {
        Included.Clear();
        Excluded.Clear();
    }

    /// <summary>Drops duplicates and keeps the lists disjoint. Includes win on overlap.</summary>
    public void Normalize()
    {
        var included = Included
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var excluded = Excluded
            .Where(x => !string.IsNullOrWhiteSpace(x) && !included.Contains(x, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Included.Clear();
        Included.AddRange(included);
        Excluded.Clear();
        Excluded.AddRange(excluded);
    }

    public ClassScope Clone() => new()
    {
        Included = [.. Included],
        Excluded = [.. Excluded],
    };

    public void CopyFrom(ClassScope? other)
    {
        Included.Clear();
        Excluded.Clear();
        if (other is null) return;
        if (other.Included is { } included) Included.AddRange(included);
        if (other.Excluded is { } excluded) Excluded.AddRange(excluded);
        Normalize();
    }
}
