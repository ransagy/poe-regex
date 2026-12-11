using PoeRegex.Core;
using PoeRegex.Web.Core;
using web.Components;

namespace PoeRegex.Web.Tests;

public class ClassScopeTests
{
    private static readonly EngineService Engine = new();

    [Fact]
    public void Toggle_GlobalClassScope_CyclesNeutralIncludeExclude()
    {
        var state = new WorkbenchState();
        state.Global.ClassScope.IsEmpty.Should().BeTrue();

        state.ToggleGlobalClassScope("Bow");
        state.Global.ClassScope.IsIncluded("Bow").Should().BeTrue();

        state.ToggleGlobalClassScope("Bow");
        state.Global.ClassScope.IsExcluded("Bow").Should().BeTrue();

        state.ToggleGlobalClassScope("Bow");
        state.Global.ClassScope.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void CompilePicks_UsesIncludeAndExcludeClassBlocks()
    {
        var include = Engine.CompilePicks(
            [], [], false, null, classScope: new ClassScope { Included = ["Bow", "Crossbow"] });
        include.Query.Should().StartWith("\": .*Bow\"");

        var exclude = Engine.CompilePicks(
            [], [], false, null, classScope: new ClassScope { Excluded = ["Bow", "Crossbow"] });
        exclude.Query.Should().Be("\"!: .*Bow\"");
    }

    [Fact]
    public void SearchModel_LabelsTheClassScopeBlockAsAnAnchor()
    {
        var state = new WorkbenchState();
        state.Global.ClassScope.Excluded.Add("Bow");
        var result = Engine.CompilePicks(
            [], [], false, null, classScope: state.Global.ClassScope);
        var model = new SearchModel(Engine, state);
        model.Update(result, null);

        model.Anchor.Should().NotBeNull();
        model.Anchor!.Label.Should().Be("Excluded item classes");
        model.Blocks.Should().Contain(b => b.Role == "anchor");
    }

    [Fact]
    public void Snapshot_RoundTrips_GlobalClassScope()
    {
        var state = new WorkbenchState();
        state.ToggleGlobalClassScope("Bow");
        state.ToggleGlobalClassScope("Crossbow");
        state.ToggleGlobalClassScope("Crossbow"); // exclude Crossbow

        var json = System.Text.Json.JsonSerializer.Serialize(
            WorkbenchSnapshot.Capture(state), WebJsonContext.Default.WorkbenchSnapshot);
        var back = System.Text.Json.JsonSerializer.Deserialize(
            json, WebJsonContext.Default.WorkbenchSnapshot)!;

        var restored = new WorkbenchState();
        WorkbenchSnapshot.Restore(restored, back);

        restored.Global.ClassScope.Included.Should().Equal(["Bow"]);
        restored.Global.ClassScope.Excluded.Should().Equal(["Crossbow"]);
    }

    [Fact]
    public void SnapshotValidator_RejectsOverlappingClassScope()
    {
        var snap = WorkbenchSnapshot.Capture(new WorkbenchState());
        snap.Global.ClassScope.Included.Add("Bow");
        snap.Global.ClassScope.Excluded.Add("Bow");

        SnapshotValidator.IsValid(snap).Should().BeFalse();
    }
}
