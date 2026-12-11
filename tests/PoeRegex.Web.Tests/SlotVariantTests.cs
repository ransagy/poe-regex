using PoeRegex.Web.Core;

namespace PoeRegex.Web.Tests;

public class SlotVariantTests
{
    [Fact]
    public void WeaponVariants_KeepSeparatePicksAndActiveState()
    {
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SetSlotClass("weapon", "Crossbow");
        state.AddInclude("weapon", "IncreasedLife6");
        state.AddSlotVariant("weapon", "Dagger");
        state.AddInclude("weapon", "Strength1");

        state.VariantsFor("weapon").Should().HaveCount(2);
        state.ActiveVariantIndex("weapon").Should().Be(1);
        state.ActiveVariants().Should().HaveCount(2);
        state.SlotPickCount("weapon").Should().Be(2);

        state.SetActiveVariant("weapon", 0);
        state.SlotClassOrDefault("weapon").Should().Be("Crossbow");
        state.CriteriaFor("weapon").Included.Should().ContainSingle(m => m.ModId == "IncreasedLife6");

        state.SetActiveVariant("weapon", 1);
        state.SlotClassOrDefault("weapon").Should().Be("Dagger");
        state.CriteriaFor("weapon").Included.Should().ContainSingle(m => m.ModId == "Strength1");
    }

    [Fact]
    public void AddVariant_ExistingClassJustSwitches()
    {
        var state = new WorkbenchState();
        state.SetSlotClass("weapon", "Crossbow");
        state.AddSlotVariant("weapon", "Dagger");
        state.AddSlotVariant("weapon", "Dagger");
        state.VariantsFor("weapon").Should().HaveCount(2);
        state.ActiveVariantIndex("weapon").Should().Be(1);
    }

    [Fact]
    public void VariantScopedMutations_OnlyTouchTheRequestedClass()
    {
        var state = new WorkbenchState();
        state.SetSlotClass("weapon", "Crossbow");
        state.AddSlotVariant("weapon", "Bow");
        state.AddInclude("weapon", "IncreasedLife6", 0);
        state.AddInclude("weapon", "Strength1", 1);
        state.SetMatchAll("weapon", true, 0);

        state.RemoveInclude("weapon", new WantedMod("IncreasedLife6"), 0);
        state.VariantsFor("weapon")[0].Included.Should().BeEmpty();
        state.VariantsFor("weapon")[1].Included.Should().ContainSingle(m => m.ModId == "Strength1");

        state.ClearChips("weapon", 1);
        state.VariantsFor("weapon")[1].Included.Should().BeEmpty();
    }

    [Fact]
    public void EmptyWeaponAndOffhand_RoundTripEmpty()
    {
        var state = new WorkbenchState();
        var json = System.Text.Json.JsonSerializer.Serialize(
            WorkbenchSnapshot.Capture(state), WebJsonContext.Default.WorkbenchSnapshot);
        var back = System.Text.Json.JsonSerializer.Deserialize(
            json, WebJsonContext.Default.WorkbenchSnapshot)!;
        SnapshotValidator.IsValid(back).Should().BeTrue();

        var restored = new WorkbenchState();
        WorkbenchSnapshot.Restore(restored, back);

        restored.VariantsFor("weapon").Should().BeEmpty();
        restored.VariantsFor("offhand").Should().BeEmpty();
        restored.ActiveVariantIndex("weapon").Should().Be(-1);
        restored.SlotClassOrDefault("weapon").Should().BeEmpty();
        restored.SlotClassOrDefault("offhand").Should().BeEmpty();
    }

    [Fact]
    public void Snapshot_RoundTrips_Variants()
    {
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SetSlotClass("weapon", "Crossbow");
        state.AddInclude("weapon", "IncreasedLife6");
        state.AddSlotVariant("weapon", "Dagger");
        state.AddInclude("weapon", "Strength1");
        state.AddInclude("weapon", "Dexterity1");
        state.SetMatchAll("weapon", true);
        state.AddSlotVariant("offhand", "Sceptre");
        state.AddInclude("offhand", "IncreasedLife6");

        var json = System.Text.Json.JsonSerializer.Serialize(
            WorkbenchSnapshot.Capture(state), WebJsonContext.Default.WorkbenchSnapshot);
        var back = System.Text.Json.JsonSerializer.Deserialize(
            json, WebJsonContext.Default.WorkbenchSnapshot)!;
        SnapshotValidator.IsValid(back).Should().BeTrue();

        var restored = new WorkbenchState();
        WorkbenchSnapshot.Restore(restored, back);

        restored.VariantsFor("weapon").Should().HaveCount(2);
        restored.ActiveVariantIndex("weapon").Should().Be(1);
        restored.SlotClassOrDefault("weapon").Should().Be("Dagger");
        restored.CriteriaFor("weapon").Included.Should().HaveCount(2);
        restored.CriteriaFor("weapon").Included.Should().Contain(m => m.ModId == "Strength1");
        restored.CriteriaFor("weapon").MatchAll.Should().BeTrue();
        restored.VariantsFor("offhand").Should().HaveCount(1);
        restored.SlotClassOrDefault("offhand").Should().Be("Sceptre");
    }

    [Fact]
    public void MultiClassPaste_ReconstructsBothSlots()
    {
        var engine = new EngineService();
        var paste = engine.Combine(
        [
            ("weapon (Bow)", "Bow", new[] { new WantedMod("LocalIncreasedPhysicalDamagePercent1") }, false),
            ("weapon (Crossbow)", "Crossbow", new[] { new WantedMod("LocalIncreasedPhysicalDamagePercent1") }, false),
        ], []);

        var rebuilt = new QueryReconstructionService(engine).ReconstructWorkbench(paste.Query);
        rebuilt.Ok.Should().BeTrue(string.Join("; ", rebuilt.Diagnostics));
        rebuilt.Slots.Should().HaveCount(2);
        rebuilt.Slots.Select(s => s.ClassId).Should().BeEquivalentTo(["Bow", "Crossbow"]);

        var state = new WorkbenchState();
        rebuilt.ApplyTo(state);
        state.VariantsFor("weapon").Select(v => v.ClassId).Should().Equal(["Bow"]);
        state.VariantsFor("offhand").Select(v => v.ClassId).Should().Equal(["Crossbow"]);
    }

    [Fact]
    public void VariantSnapshot_Encoding_IsStableAcrossRestore()
    {
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.SetSlotClass("weapon", "Crossbow");
        state.AddInclude("weapon", "IncreasedLife6");
        state.AddSlotVariant("weapon", "Dagger");
        state.AddInclude("weapon", "Strength1");
        state.AddSlotVariant("offhand", "Sceptre");
        state.AddInclude("offhand", "IncreasedLife6");

        var token = SnapshotCodec.Encode(WorkbenchSnapshot.Capture(state));
        var shared = SnapshotCodec.Decode(token)!;
        shared.Should().NotBeNull();

        var restored = new WorkbenchState();
        WorkbenchSnapshot.Restore(restored, shared);
        SnapshotCodec.Encode(WorkbenchSnapshot.Capture(restored)).Should().Be(token);
    }

    [Fact]
    public void CanonicalEncode_TreatsV7AndSingleVariantV8AsEqual()
    {
        var state = new WorkbenchState();
        state.SetMode("advanced");
        state.AddInclude("helmet", "IncreasedLife6");
        var v8 = WorkbenchSnapshot.Capture(state);
        var v7 = v8 with
        {
            Version = 7,
            SlotVariants = null,
            ActiveVariants = null,
        };
        SnapshotCodec.CanonicalEncode(v8).Should().Be(SnapshotCodec.CanonicalEncode(v7));

        state.AddSlotVariant("weapon", "Dagger");
        var withExtra = WorkbenchSnapshot.Capture(state);
        SnapshotCodec.CanonicalEncode(withExtra).Should()
            .NotBe(SnapshotCodec.CanonicalEncode(v7));
    }

    [Fact]
    public void RemoveEarlierVariant_KeepsTheSameActiveClass()
    {
        var state = new WorkbenchState();
        state.SetSlotClass("weapon", "Crossbow");
        state.AddSlotVariant("weapon", "Bow");
        state.AddSlotVariant("weapon", "Dagger");
        state.SetActiveVariant("weapon", 1);

        state.RemoveSlotVariant("weapon", 0);

        state.VariantsFor("weapon").Select(v => v.ClassId).Should().Equal(["Bow", "Dagger"]);
        state.ActiveVariantIndex("weapon").Should().Be(0);
        state.SlotClassOrDefault("weapon").Should().Be("Bow");
    }

    [Fact]
    public void RemoveLastVariant_ReturnsSlotToEmpty()
    {
        var state = new WorkbenchState();
        state.SetSlotClass("weapon", "Crossbow");
        state.AddInclude("weapon", "IncreasedLife6");
        state.RemoveSlotVariant("weapon", 0);
        state.VariantsFor("weapon").Should().BeEmpty();
        state.ActiveVariantIndex("weapon").Should().Be(-1);
        state.SlotClassOrDefault("weapon").Should().BeEmpty();
        Assert.Throws<InvalidOperationException>(() => state.CriteriaFor("weapon"));
    }
}
