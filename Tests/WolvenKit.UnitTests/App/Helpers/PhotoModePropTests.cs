using WolvenKit.App.Helpers;
using Xunit;

namespace WolvenKit.UnitTests.App.Helpers;

public class PhotoModePropTests
{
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
