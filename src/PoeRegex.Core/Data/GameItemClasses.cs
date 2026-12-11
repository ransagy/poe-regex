namespace PoeRegex.Core.Data;

/// <summary>
/// Item classes with no in-game bases in PoE2. The raw export can carry
/// legacy or unreleased records and may even mark them released, so this
/// maintainer-confirmed list is the authority for pickers, matrix scopes,
/// shipped table entries, and global safety lines.
/// </summary>
public static class GameItemClasses
{
    public static readonly HashSet<string> NotInGame = new(StringComparer.OrdinalIgnoreCase)
    {
        "Claw", "Flail", "One Hand Axe", "Two Hand Axe",
        "Dagger", "One Hand Sword", "Two Hand Sword", "TrapTool",
        "FishingRod", "HiddenItem",
    };

    /// <summary>The three 1.0 shield classes, keyed by their raw catalog ids.</summary>
    public static readonly IReadOnlyList<string> SplitShieldIds =
        ["TowerShield", "CrestShield", "Targe"];

    /// <summary>
    /// The pre-1.0 Shield class plus the three classes it splits into. Singular,
    /// plural, and raw-id spellings are included while the upstream export
    /// settles.
    /// </summary>
    public static readonly HashSet<string> ShieldClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shield",
        "Tower Shield", "Tower Shields", "TowerShield",
        "Crest Shield", "Crest Shields", "CrestShield",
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
