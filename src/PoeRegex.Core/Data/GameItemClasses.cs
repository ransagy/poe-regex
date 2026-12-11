namespace PoeRegex.Core.Data;

/// <summary>
/// Item classes with no released bases in PoE2. They stay in the catalog (the
/// raw export still carries them), but they must not create matrix scopes,
/// shipped table entries, pickers, or global safety lines.
/// </summary>
public static class GameItemClasses
{
    public static readonly HashSet<string> NotInGame = new(StringComparer.OrdinalIgnoreCase)
    {
        "Dagger", "Claw", "Flail",
        "One Hand Sword", "One Hand Axe", "Two Hand Sword", "Two Hand Axe",
        "FishingRod", "TrapTool", "HiddenItem",
    };

    /// <summary>
    /// The pre-1.0 Shield class plus the three classes it splits into. Singular
    /// and plural spellings are included while the upstream export settles.
    /// </summary>
    public static readonly HashSet<string> ShieldClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shield",
        "Tower Shield", "Tower Shields",
        "Crest Shield", "Crest Shields",
        "Targe", "Targes",
    };

    public static bool IsInGame(string? classId) =>
        classId is not null && !NotInGame.Contains(classId);

    public static bool IsShield(string? classId) =>
        classId is not null && ShieldClasses.Contains(classId);

    public static IReadOnlyList<ItemClassEntry> InGame(Catalog catalog) =>
        string.Equals(catalog.Game, "poe1", StringComparison.OrdinalIgnoreCase)
            ? catalog.ItemClasses.ToList()
            : catalog.ItemClasses.Where(c => IsInGame(c.Id)).ToList();
}
