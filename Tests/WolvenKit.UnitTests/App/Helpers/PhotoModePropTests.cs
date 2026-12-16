using WolvenKit.App.Helpers;
using Xunit;

namespace WolvenKit.UnitTests.App.Helpers;

public class PhotoModePropTests
{
    [Theory]
    [InlineData("darra_pulsar", "Items.Preset_Pulsar_Default", "w_submachinegun_darra_pulsar", 5)]
    [InlineData("rostovic_testera", "Items.Preset_Testera_Default", "w_shotgun_dual_rostovic_testera", 5)]
    [InlineData("rostovic_satara", "Items.Preset_Satara_Default", "w_2020_shotgun_blunderbuss", 3)]
    [InlineData("senkoh_lx", "Items.Example", "w_submachinegun_arasaka_senkoh", 2)]
    [InlineData("militech_mk31hmg", "Items.Example", "w_militech_hmg", 1)]
    [InlineData("darra_pulsar", "Items.Example", "w_submachinegun_arasaka_shingen", 0)]
    [InlineData("darra_pulsar", "Items.Example", "w_submachinegun_darra_pulsar__base1", 0)]
    public void RanksVariantNames(string suffix, string item, string model, int expected) =>
        Assert.Equal(expected, PhotoModeProp.VariantScore(suffix, item, model));

    [Theory]
    [InlineData("POSE_CIGARETTE", "Items.cigarette_i_stick", "WeaponRight")]
    [InlineData("POSE_MICROPHONE_LEFT", "Items.crowd_int_misc_001__microphone_b", "WeaponLeft")]
    [InlineData("POSE_MyCustomProp", "Items.myProp", "CustomSlot")]
    public void PreservesConfigItemAndSlot(string config, string item, string slot)
    {
        Assert.Equal(new PhotoModeProp(config, item, slot),
            PhotoModeProp.Parse($"{config}:AddItemId={item},AttachmentSlots.{slot}"));
    }

    [Theory]
    [InlineData("POSE_HIDE_WEAPON")]
    [InlineData("POSE_X:AcceptItemType=Example")]
    [InlineData("POSE_X:AddItemId=Items.test")]
    [InlineData("POSE_X:AddItemId=Items.test,AttachmentSlots.")]
    [InlineData("POSE_X:AddItemId=Items.test,AttachmentSlots.A,AttachmentSlots.B")]
    public void NoGuessWithoutExplicitItemAndSlot(string definition) =>
        Assert.Null(PhotoModeProp.Parse(definition));
}
