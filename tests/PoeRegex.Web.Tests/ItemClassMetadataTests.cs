using PoeRegex.Core.Data;
using PoeRegex.Web.Core;

namespace PoeRegex.Web.Tests;

public class ItemClassMetadataTests
{
    [Theory]
    [InlineData("Shield")]
    [InlineData("tower shield")]
    [InlineData("Tower Shields")]
    [InlineData("Crest Shield")]
    [InlineData("Crest Shields")]
    [InlineData("Targe")]
    [InlineData("Targes")]
    public void ShieldClasses_AreRecognized(string classId) =>
        GameItemClasses.IsShield(classId).Should().BeTrue();

    [Theory]
    [InlineData("Buckler")]
    [InlineData("Focus")]
    [InlineData("One Hand Mace")]
    public void NonShieldClasses_AreNotShields(string classId) =>
        GameItemClasses.IsShield(classId).Should().BeFalse();

    [Fact]
    public void Poe1WeaponAndOffhandTreatTheShieldSplitAsShields()
    {
        string[] classes =
        [
            "Tower Shield", "Crest Shield", "Targe", "Shield",
            "One Hand Mace", "Quiver", "Crossbow",
        ];

        SlotClasses.AllowedFor("weapon", classes, "poe1")
            .Should().Equal(["One Hand Mace"]);
        SlotClasses.AllowedFor("offhand", classes, "poe1")
            .Should().Contain(["Tower Shield", "Crest Shield", "Targe", "Shield"]);
    }
}
