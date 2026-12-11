using PoeRegex.Data.Build.RePoE;

namespace PoeRegex.Data.Build.Tests;

public class AugmentCatalogTests
{
    [Fact]
    public void EveryExportedTargetResolvesToClasses()
    {
        if (!RawAvailable(out var raw)) return;
        var targets = AugmentCatalogBuilder.BuildTargetMap(
            RePoEJson.LoadBaseItems(Path.Combine(raw, "base_items.min.json")),
            RePoEJson.LoadItemClasses(Path.Combine(raw, "item_classes.min.json")));
        var augments = RePoEJson.LoadAugments(Path.Combine(raw, "augments.min.json"));

        var exported = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var augment in augments.Values)
        foreach (var category in augment.Categories.Values)
        {
            var target = AugmentCatalogBuilder.TargetText(category.Target);
            if (target.Length > 0) exported.Add(target);
        }

        exported.Should().NotBeEmpty();
        foreach (var target in exported)
            AugmentCatalogBuilder.ResolveTarget(targets, target).Should().NotBeEmpty(
                $"target '{target}' must map to at least one in-game class");
    }

    [Fact]
    public void WeaponAndAllEquipmentIncludeCasterWeapons()
    {
        if (!RawAvailable(out var raw)) return;
        var targets = AugmentCatalogBuilder.BuildTargetMap(
            RePoEJson.LoadBaseItems(Path.Combine(raw, "base_items.min.json")),
            RePoEJson.LoadItemClasses(Path.Combine(raw, "item_classes.min.json")));

        targets["Weapon"].Should().Contain(["Wand", "Staff", "Sceptre", "Bow", "One Hand Mace"]);
        targets["All Equipment"].Should().Contain([
            "Wand", "Staff", "Sceptre", "Body Armour", "Helmet", "Gloves", "Boots",
            "TowerShield", "CrestShield", "Targe",
        ]);
        targets["All Equipment"].Should().NotContain(["Belt", "Amulet", "Ring", "Quiver"]);
        targets["Martial Weapon"].Should().NotContain(["Wand", "Staff", "Sceptre"]);
    }

    [Fact]
    public void CompoundTargetsResolveToTheirAlternatives()
    {
        if (!RawAvailable(out var raw)) return;
        var targets = AugmentCatalogBuilder.BuildTargetMap(
            RePoEJson.LoadBaseItems(Path.Combine(raw, "base_items.min.json")),
            RePoEJson.LoadItemClasses(Path.Combine(raw, "item_classes.min.json")));

        AugmentCatalogBuilder.ResolveTarget(targets, "One Hand Mace or Quarterstaff")
            .Should().BeEquivalentTo(["One Hand Mace", "Warstaff"]);
        AugmentCatalogBuilder.ResolveTarget(targets, "Crossbow, Bow or Spear")
            .Should().BeEquivalentTo(["Crossbow", "Bow", "Spear"]);
        AugmentCatalogBuilder.ResolveTarget(targets, "Shields and Bucklers")
            .Should().BeEquivalentTo(["TowerShield", "CrestShield", "Targe", "Buckler"]);
        AugmentCatalogBuilder.ResolveTarget(targets, "Martial Weapon, Wand or Staff")
            .Should().Contain(["One Hand Mace", "Wand", "Staff"]);
        Assert.Throws<InvalidOperationException>(
            () => AugmentCatalogBuilder.ResolveTarget(targets, "Not a real target"));
    }

    [Fact]
    public void OnePointZeroShieldAndSwordTargetsUseTheSplitClasses()
    {
        static RePoESchema.ItemClass Cls(string name) => new() { Name = name };
        var classes = new Dictionary<string, RePoESchema.ItemClass>(StringComparer.Ordinal)
        {
            ["TowerShield"] = Cls("Tower Shields"),
            ["CrestShield"] = Cls("Crest Shields"),
            ["Targe"] = Cls("Targes"),
            ["Buckler"] = Cls("Bucklers"),
            ["One Hand Sword"] = Cls("One Hand Swords"),
            ["Two Hand Sword"] = Cls("Two Hand Swords"),
            ["Dagger"] = Cls("Daggers"),
            ["TrapTool"] = Cls("Traps"),
            ["Claw"] = Cls("Claws"),
            ["Flail"] = Cls("Flails"),
            ["One Hand Axe"] = Cls("One Hand Axes"),
            ["Two Hand Axe"] = Cls("Two Hand Axes"),
        };
        static RePoESchema.BaseItem Base(string cls, params string[] tags) => new()
        {
            ItemClass = cls,
            Name = cls + " base",
            ReleaseState = "released",
            Tags = [.. tags],
            Domain = "item",
        };
        var bases = new Dictionary<string, RePoESchema.BaseItem>(StringComparer.Ordinal)
        {
            ["tower"] = Base("TowerShield", "str_armour", "shield", "armour"),
            ["crest"] = Base("CrestShield", "str_int_armour", "shield", "armour"),
            ["targe"] = Base("Targe", "str_dex_armour", "shield", "armour"),
            ["buckler"] = Base("Buckler", "dex_armour", "buckler", "shield", "armour"),
            ["one_sword"] = Base("One Hand Sword", "sword", "one_hand_weapon", "weapon"),
            ["two_sword"] = Base("Two Hand Sword", "sword", "two_hand_weapon", "weapon"),
            ["dagger"] = Base("Dagger", "dagger", "one_hand_weapon", "weapon"),
            ["trap"] = Base("TrapTool", "trap", "two_hand_weapon", "weapon"),
            ["claw"] = Base("Claw", "claw", "one_hand_weapon", "weapon"),
            ["flail"] = Base("Flail", "flail", "one_hand_weapon", "weapon"),
            ["one_axe"] = Base("One Hand Axe", "axe", "one_hand_weapon", "weapon"),
            ["two_axe"] = Base("Two Hand Axe", "axe", "two_hand_weapon", "weapon"),
        };

        bool InGame(string id) =>
            id is not ("Claw" or "Flail" or "One Hand Axe" or "Two Hand Axe");
        var targets = AugmentCatalogBuilder.BuildTargetMap(bases, classes, InGame);

        var armoured = new[] { "TowerShield", "CrestShield", "Targe" };
        targets["Shields"].Should().BeEquivalentTo(armoured);
        targets["Other Shields"].Should().BeEquivalentTo(armoured);
        targets["Parrying Shields"].Should().BeEquivalentTo(["Buckler"]);
        targets["Shields and Bucklers"].Should().BeEquivalentTo(
            armoured.Concat(["Buckler"]));
        targets["Sword"].Should().BeEquivalentTo(["One Hand Sword", "Two Hand Sword"]);
        targets["Weapon"].Should().Contain([
            "One Hand Sword", "Two Hand Sword", "Dagger", "TrapTool"]);
        targets["Weapon"].Should().NotContain([
            "TowerShield", "CrestShield", "Targe", "Buckler",
            "Claw", "Flail", "One Hand Axe", "Two Hand Axe"]);
        targets["Armour"].Should().Contain(armoured.Concat(["Buckler"]));
    }

    [Fact]
    public void Build_EmitsOnlyEnabledTypesAndBondedRows()
    {
        if (!RawAvailable(out var raw)) return;
        var result = AugmentCatalogBuilder.Build(raw);

        result.UnmappedTargets.Should().BeEmpty();
        result.Mods.Should().NotBeEmpty();
        result.Mods.Select(m => m.TypeName).Distinct(StringComparer.Ordinal)
            .Should().BeEquivalentTo(["Rune", "Soul Core", "Idol", "Abyssal Eye"]);
        result.Mods.Should().Contain(m => m.Bonded);
        result.Mods.Should().Contain(m => !m.Bonded);
        result.Mods.Select(m => m.Id).Should().OnlyHaveUniqueItems();
        result.Mods.Should().OnlyContain(m =>
            m.Classes.Count > 0 &&
            m.Lines.Count > 0 &&
            m.Family.Length > 0);
    }

    private static bool RawAvailable(out string raw)
    {
        raw = Path.Combine(RepoRoot(), "data", "raw", "poe2");
        return File.Exists(Path.Combine(raw, "augments.min.json")) &&
               File.Exists(Path.Combine(raw, "base_items.min.json")) &&
               File.Exists(Path.Combine(raw, "item_classes.min.json"));
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(
                    directory.FullName, "data", "catalogs", "poe2.catalog.json")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("repository root not found");
    }
}
