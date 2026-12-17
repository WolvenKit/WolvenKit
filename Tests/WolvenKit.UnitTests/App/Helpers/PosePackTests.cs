using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;
using WolvenKit.App.Helpers.PosePacks;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace WolvenKit.UnitTests.App.Helpers;

public class PosePackTests
{
    [Fact]
    public void DefinitionsAndCustomItemsUseDifferentSlotRules()
    {
        var options = PosePack.ConfigurationNames(["POSE_WEAPON_X:AcceptItemType=Example",
            "POSE_PHONE:AddItemId=Items.phone,AttachmentSlots.WeaponRight", "POSE_PHONE:Other", "invalid"]);
        Assert.Equal(new[] { "POSE_HIDE_WEAPON", "POSE_PHONE", "POSE_WEAPON_X" }, options);
        var source = Source();
        var clip = source.Clips[0];
        clip.Prop = "POSE_WEAPON_X";
        Assert.False(clip.IsCustomItem);
        var yaml = Pack(source).PhotoMode();
        Assert.Contains("acceptedWeaponConfig: POSE_WEAPON_X", yaml);
        Assert.DoesNotContain("AddItemId", yaml);
        clip.Prop = "Items.myProp";
        clip.Hand = "Left";
        Assert.True(clip.IsCustomItem);
        Assert.Contains("AddItemId=Items.myProp,AttachmentSlots.WeaponLeft", Pack(source).PhotoMode());
    }

    private static PoseSource Source() => new("sample.anims", @"base\man_base.rig",
        [new PoseClip("lean", 1), new PoseClip("skip", 1) { Include = false }])
    {
        DepotPath = @"mod\sample.anims"
    };

    private static PosePack Pack(params PoseSource[] sources) => new("Author", "My Pack", "Test: #1", sources);

    [Fact]
    public void AutoSelectsWomanAverageAndAddsJesseOnlyWithManBig()
    {
        var source = new PoseSource("poses.anims", "woman_base.rig", []);
        Assert.True(source.WomanAverage);
        Assert.False(source.ManBig);
        Assert.False(source.ManAverage);
        Assert.DoesNotContain("jesse", source.Targets);
        source.ManBig = true;
        Assert.Contains("judy", source.Targets);
        Assert.Contains("river", source.Targets);
        Assert.Single(source.Targets, t => t == "jesse");
    }

    [Fact]
    public void UsesVanillaPoseListsForHumanRigs()
    {
        var source = Source();
        Assert.Contains("oda", source.Targets);
        Assert.DoesNotContain("jesse", source.Targets);
        source.WomanAverage = true;
        source.ManBig = true;
        var yaml = Pack(source).PhotoMode();
        foreach (var target in new[] { "oda", "jesse", "rogueold", "rogueyoung", "songbird" })
        {
            Assert.Contains($"photo_mode.character.{target}Poses:", yaml);
        }
        foreach (var target in new[] { "maleBig", "placide", "rogue", "soMi" })
        {
            Assert.DoesNotContain($"photo_mode.character.{target}Poses:", yaml);
        }
    }

    [Fact]
    public void LowercasesPackPrefixAndPreservesDisplayAndResourceNames()
    {
        var source = Source();
        source.Clips[0] = new PoseClip("Kerry_Guitar1", 1) { Prop = "Items.MyGuitar" };
        var pack = Pack(source);
        Assert.Equal("author_my_pack", pack.FileStem);
        Assert.Contains("modder = \"Author\"", pack.WorldBuilder());
        var yaml = pack.PhotoMode();
        Assert.DoesNotContain("Author_My_Pack", yaml);
        Assert.Contains("PhotoModePoseCategories.author_my_pack", yaml);
        Assert.Contains("PhotoModePoses.author_my_pack_man_base_Kerry_Guitar1", yaml);
        Assert.Contains("POSE_PROP_author_my_pack_MyGuitar_Right:AddItemId=Items.MyGuitar", yaml);
        Assert.Contains("&author_my_pack_maleNPCs", yaml);
        Assert.Contains("*author_my_pack_maleNPCs", yaml);
    }

    [Theory]
    [InlineData("man_massive", "adamSmasher")]
    [InlineData("adam_smasher_skeleton", "adamSmasher")]
    [InlineData("amb_004__cyber_cat_skeleton", "quadruped")]
    public void AssignsSpecialRigs(string rig, string target)
    {
        var source = new PoseSource("a.anims", rig + ".rig", [new PoseClip("sit", 1)]);
        Assert.Equal(target, Assert.Single(source.Targets));
        Assert.Contains($"photo_mode.character.{target}Poses:", Pack(source).PhotoMode());
    }

    [Fact]
    public void ReadsNamedNormalClipsFromGlb()
    {
        var model = ModelRoot.CreateModel();
        var node = model.UseScene(0).CreateNode("test");
        foreach (var type in new[] { "Normal", "Additive" })
        {
            var animation = model.CreateAnimation(type);
            animation.Extras = new JsonObject { ["animationType"] = type };
            animation.CreateTranslationChannel(node, new Dictionary<float, Vector3>
            {
                [0] = Vector3.Zero, [1] = Vector3.One
            }, true);
        }
        using var input = new MemoryStream(model.WriteGLB().ToArray());
        var source = PoseSource.ReadGlb("test.glb", input);
        Assert.Empty(source.Targets);
        var clip = Assert.Single(source.Clips);
        Assert.Equal("Normal", clip.Name);
        Assert.Equal(1f, clip.Duration);
    }

    [Fact]
    public void CombinesOverlappingTargetsAndReusesIdenticalLists()
    {
        var first = Source();
        var second = Source();
        second.ManAverage = false;
        second.ManBig = true;
        first.ManBig = true;
        second.Group = "other";
        first.Clips[0].Prop = second.Clips[0].Prop = "Items.MyProp";
        first.Clips[0].Hand = second.Clips[0].Hand = "Left";
        second.Clips[0].Time = "0.25";
        var yaml = Pack(first, second).PhotoMode();
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        var root = stream.Documents[0].RootNode;
        Assert.Equal(2, ((YamlSequenceNode)root["photo_mode.character.jessePoses"]).Children.Count);
        Assert.Same(root["photo_mode.character.jessePoses"], root["photo_mode.character.jackiePoses"]);
        Assert.Single(((YamlSequenceNode)root["photo_mode.character.goroPoses"]).Children);
        Assert.Single(((YamlSequenceNode)root["photo_mode.poseItems.poseItemsDefinitions"]).Children);
        Assert.Contains("AddItemId=Items.MyProp,AttachmentSlots.WeaponLeft", yaml);
        Assert.Contains("animationTime: 0.25", yaml);
        Assert.DoesNotContain("skip", yaml);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("-1")]
    [InlineData("1.2")]
    public void ChecksTimeOnlyForPhotoMode(string value)
    {
        var source = Source();
        source.Clips[0].Time = value;
        Assert.Throws<InvalidDataException>(() => Pack(source).PhotoMode());
        Assert.Contains("lean", Pack(source).WorldBuilder());
    }

    [Fact]
    public void DoesNotEmitDuplicateRecordsOrPaths()
    {
        Assert.Throws<InvalidDataException>(() => Pack(Source(), Source()).PhotoMode());
        Assert.Throws<InvalidDataException>(() => Pack(Source(), Source()).WorldBuilder());
    }

    [Theory]
    [InlineData("../bad.anims")]
    [InlineData("C:/mod/a.anims")]
    [InlineData("raw/test.glb")]
    [InlineData("")]
    public void RequiresDepotPathForLuaAndArchiveXL(string path)
    {
        var source = Source();
        source.DepotPath = path;
        Assert.Throws<InvalidDataException>(() => Pack(source).ArchiveXL());
        Assert.Throws<InvalidDataException>(() => Pack(source).WorldBuilder());
        Assert.Contains("animationTime: 0", Pack(source).PhotoMode());
    }

    [Fact]
    public void EscapesLuaAndDoesNotRequireKnownRig()
    {
        var source = Source();
        source.ManAverage = false;
        source.Clips[0].Label = "A \"quote\"";
        var lua = Pack(source).WorldBuilder();
        Assert.Contains(@"mod\\sample.anims", lua);
        Assert.Contains("[\"lean\"] = \"A \\\"quote\\\"\"", lua);
        Assert.DoesNotContain("skip", lua);
        Assert.Throws<InvalidDataException>(() => Pack(source).PhotoMode());
    }

    [Fact]
    public void DraftPreservesEditsAndExcludedClips()
    {
        var source = Source();
        source.Group = "custom";
        source.Cat = true;
        var clip = source.Clips[0];
        clip.Prop = "Items.test";
        clip.Hand = "Left";
        clip.Label = "Поза";
        clip.Time = "0.25";
        var draft = new PosePackDraft("A", "B", "C", [source, Source()], true, false, true);
        var json = draft.Serialize();
        var loaded = PosePackDraft.Parse(json);
        Assert.Equal(json, loaded.Serialize());
        Assert.False(loaded.Sources[0].Clips[1].Include);
        Assert.Equal(Pack(source).PhotoMode(), Pack(loaded.Sources[0]).PhotoMode());
        Assert.Throws<InvalidDataException>(() => PosePackDraft.Parse(json.Replace("\"Version\": 1", "\"Version\": 2")));
    }

    [Fact]
    public void ArchiveRegistersEachSelectedRigAndSetOnce()
    {
        var source = Source();
        source.WomanAverage = source.ManBig = source.Massive = source.Cat = true;
        var skipped = Source();
        skipped.DepotPath = "";
        skipped.Clips[0].Include = false;
        var yaml = new YamlStream();
        yaml.Load(new StringReader(Pack(source, source, skipped).ArchiveXL()));
        var rows = (YamlSequenceNode)yaml.Documents[0].RootNode["animations"];
        Assert.Equal(5, rows.Children.Count);
        Assert.Equal("photomode_ma.ent", rows[1]["entity"].ToString());
        Assert.Equal(source.DepotPath, rows[1]["set"].ToString());
        var unknown = Source();
        unknown.ManAverage = false;
        Assert.Throws<InvalidDataException>(() => Pack(unknown).ArchiveXL());
    }
}
