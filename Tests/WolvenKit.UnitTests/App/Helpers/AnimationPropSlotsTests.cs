using System.Linq;
using WolvenKit.App.Helpers;
using Xunit;

namespace WolvenKit.UnitTests.App.Helpers;

public class AnimationPropSlotsTests
{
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
}
