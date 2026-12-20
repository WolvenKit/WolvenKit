using System.Linq;
using WolvenKit.App.Helpers;
using Xunit;

namespace WolvenKit.UnitTests.App.Helpers;

public class AnimationPropSlotsTests
{
    [Theory]
    [InlineData("stand__rh_cigarette_lh_crossed__01", "WeaponLeft", false)]
    [InlineData("stand__rh_cigarette_lh_crossed__01", "WeaponRight", true)]
    [InlineData("stand__lh_phone_rh_crossed", "WeaponRight", false)]
    [InlineData("stand__rh_on_wheel_lh_phone", "WeaponRight", false)]
    [InlineData("stand__lh_phone_rh_glass", "WeaponRight", true)]
    [InlineData("stand__lh_crossed__01", "WeaponLeft", null)]
    public void HandPostureDoesNotSuggestAnInheritedItem(string clip, string slot, bool? expected) =>
        Assert.Equal(expected, AnimationPropSlots.HandFits(clip, slot));

    [Fact]
    public void AnInheritedItemExcludesEveryExternalCandidateOnItsSlotOnly()
    {
        var slots = new AnimationPropSlots("WeaponRight");
        slots.Claim("idle__variation", "WeaponRight");
        string[] played = ["idle__variation", "other"];
        Assert.Equal(new[] { "other" }, slots.Unclaimed(played, "weaponright").ToArray());
        Assert.Equal(new[] { "other" }, slots.Unclaimed(played, null).ToArray());
        Assert.Equal(played, slots.Unclaimed(played, "WeaponLeft").ToArray());
    }

    [Fact]
    public void SeparateSlotsAndClipsRemainIndependent()
    {
        var slots = new AnimationPropSlots("default");
        slots.Claim("one", "custom");
        slots.Claim("two", null);
        Assert.Empty(slots.Unclaimed(["ONE"], "custom"));
        Assert.Single(slots.Unclaimed(["one"], null));
        Assert.Single(slots.Unclaimed(["two"], "custom"));
        Assert.Empty(slots.Unclaimed(["two"], "default"));
    }

    [Fact]
    public void OnlyDisjointWindowsWithinOnePlaybackCanShareASlot()
    {
        var a = new AnimationPropCandidate("a", "first", "scene/1", [(0, 1)]);
        var b = new AnimationPropCandidate("b", "second", "scene/1", [(1, 2)]);
        Assert.False(AnimationPropCandidate.Ambiguous([a, b]));
        Assert.True(AnimationPropCandidate.Ambiguous([a, b with { Context = "scene/2" }]));
        Assert.True(AnimationPropCandidate.Ambiguous([a, b with { Windows = [(0.5, 2)] }]));
        Assert.True(AnimationPropCandidate.Ambiguous([a, b with { Windows = null }]));
        Assert.False(AnimationPropCandidate.Ambiguous([a, a]));
    }
}
