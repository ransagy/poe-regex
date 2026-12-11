using PoeRegex.Core.Data;
using PoeRegex.Web.Core;

namespace PoeRegex.Web.Tests;

public class LegacyShieldMigrationTests
{
    private static WorkbenchSnapshot ShieldSnapshot(bool secondVariant = false)
    {
        var state = new WorkbenchState();
        state.SetSlotClass("offhand", "Shield");
        state.AddInclude("offhand", "IncreasedLife6");
        state.Global.ClassScope.Cycle("Shield");
        if (secondVariant)
        {
            state.AddSlotVariant("offhand", "Buckler");
            state.AddInclude("offhand", "Strength1");
        }
        return WorkbenchSnapshot.Capture(state);
    }

    [Fact]
    public void Restore_ExpandsLegacyShieldVariantAndClassScope()
    {
        var snap = ShieldSnapshot();
        var restored = new WorkbenchState();

        WorkbenchSnapshot.Restore(restored, snap, knownClass: id => id != "Shield");

        var variants = restored.VariantsFor("offhand");
        variants.Select(v => v.ClassId)
            .Should().Equal(GameItemClasses.SplitShieldIds);
        variants.Should().OnlyContain(v =>
            v.Included.Any(m => m.ModId == "IncreasedLife6"));
        restored.ActiveVariantIndex("offhand").Should().Be(0);
        restored.SlotClassOrDefault("offhand").Should().Be("TowerShield");
        restored.Global.ClassScope.Included
            .Should().BeEquivalentTo(GameItemClasses.SplitShieldIds);
    }

    [Fact]
    public void Restore_KeepsShieldWhenTheCatalogStillHasIt()
    {
        var snap = ShieldSnapshot();
        var restored = new WorkbenchState();

        WorkbenchSnapshot.Restore(restored, snap, knownClass: _ => true);

        restored.VariantsFor("offhand").Should().ContainSingle()
            .Which.ClassId.Should().Be("Shield");
        restored.Global.ClassScope.Included.Should().Contain("Shield");
    }

    [Fact]
    public void Restore_KeepsTheSameActiveVariantAfterExpansion()
    {
        var snap = ShieldSnapshot(secondVariant: true);
        var restored = new WorkbenchState();

        WorkbenchSnapshot.Restore(restored, snap, knownClass: id => id != "Shield");

        restored.VariantsFor("offhand").Select(v => v.ClassId).Should().Equal(
            [.. GameItemClasses.SplitShieldIds, "Buckler"]);
        restored.ActiveVariantIndex("offhand").Should().Be(3);
        restored.SlotClassOrDefault("offhand").Should().Be("Buckler");
        restored.CriteriaFor("offhand").Included.Should()
            .Contain(m => m.ModId == "Strength1");
    }
}
