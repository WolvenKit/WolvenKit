using System.Collections.Generic;
using System.Linq;
using WolvenKit.App.Helpers;
using Xunit;

namespace WolvenKit.UnitTests.App.Helpers;

public class AnimationDrinkPropTests
{
    [Theory]
    [InlineData("WeaponLeft", "WeaponRight")]
    [InlineData("WeaponRight", "WeaponLeft")]
    [InlineData("WeaponRight", "WeaponRight")]
    public void AssignedDrinkPreventsAnExtraEstimatedBottle(string assigned, string estimated)
    {
        // A scene may attach a beer to the left hand while audio suggests a right-hand bottle.
        var hint = new AnimationDrinkProp(estimated, "Items.bottle_m_whiskey_no_cap", [(0, 19.2)]);
        Assert.Empty(AnimationDrinkProp.Unclaimed([hint], bone => bone == assigned));
        Assert.Single(AnimationDrinkProp.Unclaimed([hint], _ => false));
    }

    [Fact]
    public void TwoAssignedHandsSuppressEstimatesWithoutChangingTheAssignments()
    {
        var hands = new HashSet<string> { "WeaponLeft", "WeaponRight" };
        var hints = AnimationDrinkProp.Infer("sit__rh_glass__01", 3, []).ToArray();
        Assert.Single(hints);
        Assert.Empty(AnimationDrinkProp.Unclaimed(hints, hands.Contains));
        Assert.Equal(2, hands.Count);
    }

    [Fact]
    public void OnlyCarriedWeaponsInTheInferredSlotConflict()
    {
        var hint = Assert.Single(AnimationDrinkProp.Infer("sit__rh_glass__01", 3, []));
        const string kerry = "Items.Preset_Overture_Kerry";
        Assert.True(hint.ConflictsWithCarriedItem("WeaponRight", kerry, "Wea_Revolver"));
        Assert.True(hint.ConflictsWithCarriedItem("WeaponRight", kerry, null));
        Assert.False(hint.ConflictsWithCarriedItem("WeaponLeft", kerry, "Wea_Revolver"));
        Assert.False(hint.ConflictsWithCarriedItem("WeaponRight", "Items.glass_c_empty", null));
    }

    [Fact]
    public void OverlappingKerryPourUsesBothHandsAndOrdersSounds()
    {
        var props = AnimationDrinkProp.Infer("kerry__sit_chair__rh_glass__01__pour_drink__01", 23.13,
        [
            ("g_sc_npc_work_grab_bottle", 261d / 30),
            ("g_sc_npc_work_put_bottle_down", 589d / 30),
            ("g_sc_npc_work_grab_drink", 440d / 30),
            ("g_sc_npc_work_put_drink", 503d / 30)
        ]).ToDictionary(p => p.Bone);
        Assert.Equal((440d / 30, 503d / 30), Assert.Single(props["WeaponRight"].Windows));
        Assert.Equal((261d / 30, 589d / 30), Assert.Single(props["WeaponLeft"].Windows));
    }

    [Fact]
    public void SyncedPourReleasesInitialGlassThenUsesSameHandForBottle()
    {
        var props = AnimationDrinkProp.Infer("synced__kerry_pours_v_a_drink__01__male_average", 18.67,
        [
            ("g_sc_npc_work_put_drink", 56d / 30),
            ("g_sc_npc_work_grab_drink", 131d / 30),
            ("g_sc_npc_work_put_drink", 240d / 30),
            ("g_sc_npc_work_grab_bottle", 273d / 30),
            ("g_sc_npc_work_put_glass_bottle_down", 406d / 30),
            ("sq011_sc_01_kerry_slide_glass", 458d / 30)
        ]).ToArray();
        var found = new List<AnimationDrinkProp>();
        bool Claimed(string bone) => found.Any(p => p.Bone == bone);
        foreach (var hint in AnimationDrinkProp.Unclaimed(props, Claimed))
        {
            found.Add(hint);
        }
        Assert.Empty(AnimationDrinkProp.Unclaimed(props, Claimed));
        Assert.Equal(2, found.Count);
        Assert.Equal("Items.bottle_m_whiskey_no_cap", Assert.Single(found, p =>
            p.Windows.Any(w => w.From <= 273d / 30 && 273d / 30 < w.To)).Record);
        Assert.DoesNotContain(found, p => p.Windows.Any(w => w.From <= 406d / 30 && 406d / 30 < w.To));
        Assert.Equal(2, props.Length);
        Assert.All(props, p => Assert.Equal("WeaponRight", p.Bone));
        Assert.Equal(new[] { (0d, 56d / 30), (131d / 30, 240d / 30) }, props[0].Windows);
        Assert.Equal((273d / 30, 406d / 30), Assert.Single(props[1].Windows));
    }

    [Fact]
    public void RequiresSpecificEvidenceAndBoundsWindows()
    {
        Assert.Empty(AnimationDrinkProp.Infer("rh_gun_aim", 2, [("cmn_generic_pour_drink_loop", 1)]));
        Assert.Empty(AnimationDrinkProp.Infer("idle", 2, [("g_sc_npc_work_grab_bottle", 3)]));
        var glass = Assert.Single(AnimationDrinkProp.Infer("sit__lh_glass__01", 3, []));
        Assert.Equal("WeaponLeft", glass.Bone);
        Assert.Equal((0d, 3d), Assert.Single(glass.Windows));
        var bottle = Assert.Single(AnimationDrinkProp.Infer("idle", 2, [("g_sc_npc_work_grab_bottle", 1)]));
        Assert.Equal((1d, 2d), Assert.Single(bottle.Windows));
    }
}
