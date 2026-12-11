using PoeRegex.Core.Data;

namespace web.Components;

/// <summary>Shared item-class grouping for the All gear scope and per-slot class menu.</summary>
internal static class ItemClassGroups
{
    public sealed record Group(string Label, IReadOnlyList<ItemClassEntry> Classes);

    private static readonly HashSet<string> Weapons = new(StringComparer.Ordinal)
    {
        "Claw", "Dagger", "Wand", "One Hand Sword", "Thrusting One Hand Sword",
        "One Hand Axe", "One Hand Mace", "Bow", "Staff", "Two Hand Sword",
        "Two Hand Axe", "Two Hand Mace", "Quiver", "Sceptre", "Warstaff",
        "Spear", "Crossbow", "Focus", "Trap", "Traps", "TrapTool", "Flail",
    };

    private static readonly HashSet<string> Armour = new(StringComparer.Ordinal)
    {
        "Helmet", "Body Armour", "Gloves", "Boots", "Shield",
        "TowerShield", "Tower Shield", "Tower Shields",
        "CrestShield", "Crest Shield", "Crest Shields",
        "Targe", "Targes",
    };

    private static readonly HashSet<string> Accessories = new(StringComparer.Ordinal)
    {
        "Belt", "Amulet", "Ring", "Talisman",
    };

    public static IReadOnlyList<Group> Of(IEnumerable<ItemClassEntry> classes)
    {
        var list = classes.ToList();
        var groups = new List<Group>
        {
            new("Weapons", list.Where(c => Weapons.Contains(c.Id)).ToList()),
            new("Armour", list.Where(c => Armour.Contains(c.Id)).ToList()),
            new("Accessories", list.Where(c => Accessories.Contains(c.Id)).ToList()),
        };
        var known = new HashSet<string>(
            groups.SelectMany(g => g.Classes.Select(c => c.Id)), StringComparer.Ordinal);
        var other = list.Where(c => !known.Contains(c.Id)).ToList();
        if (other.Count > 0) groups.Add(new("Other", other));
        return groups.Where(g => g.Classes.Count > 0).ToList();
    }
}
