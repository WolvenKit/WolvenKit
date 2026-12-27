using System.IO;
using WolvenKit.App.Helpers.PosePacks;
using WolvenKit.RED4.Archive.IO;
using JsonResource = WolvenKit.RED4.Types.JsonResource;
using localizationPersistenceOnScreenEntries = WolvenKit.RED4.Types.localizationPersistenceOnScreenEntries;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace WolvenKit.UnitTests.App.Helpers;

public class PosePackTests
{
    [Fact]
    public void ApplyPropIncludesUncheckedClipsAndPreservesSlotsAndSelection()
    {
        var source = Source();
        source.Clips[1].Hand = "Left";
        source.ApplyPropToAll("Items.phone");
        Assert.All(source.Clips, clip => Assert.True(clip.IsCustomItem));
        source.ApplyPropToAll("POSE_WEAPON_KATANA");
        Assert.Throws<System.ArgumentException>(() => source.ApplyPropToAll("bad"));
        Assert.All(source.Clips, clip => Assert.Equal("POSE_WEAPON_KATANA", clip.Prop));
        Assert.Equal("Left", source.Clips[1].Hand);
        Assert.False(source.Clips[1].Include);
        Assert.Contains("acceptedWeaponConfig: POSE_WEAPON_KATANA", Pack(source).PhotoMode());
    }

    [Theory]
    [InlineData("POSE_WEAPON_KATANA", true)]
    [InlineData("POSE_HIDE_WEAPON", true)]
    [InlineData("Items.cigarette_i_stick", true)]
    [InlineData("", false)]
    [InlineData("Items.", false)]
    [InlineData("POSE_", false)]
    [InlineData("POSE_PHONE extra", false)]
    public void BulkPropAcceptsOnlyConfigOrItemIds(string value, bool valid) =>
        Assert.Equal(valid, PoseClip.IsValidProp(value));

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
        Assert.Contains("PhotoModePoses.author_my_pack_man_base_kerry_guitar1", yaml);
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
    public void UncheckedSetsKeepEditsButAreExcludedFromAllOutputs()
    {
        var first = Source();
        first.Included = false;
        first.Clips[0].Label = "Edited";
        var second = Source();
        second.DepotPath = "other/second.anims";
        var draft = new PosePackDraft("A", "B", "C", [first, second], true, true, true);
        var sources = PosePackDraft.Parse(draft.Serialize()).Sources;
        var pack = Pack(sources.ToArray());
        Assert.DoesNotContain("Edited", pack.PhotoMode());
        Assert.DoesNotContain("Edited", pack.WorldBuilder());
        Assert.DoesNotContain("sample.anims", pack.ArchiveXL());
        Assert.Equal(@"other\localization.json", pack.LocalizationPath(""));
        sources[0].Included = true;
        sources[1].Included = false;
        Assert.Contains("Edited", pack.PhotoMode());
        Assert.Contains("Edited", pack.WorldBuilder());
        Assert.Contains("sample.anims", pack.ArchiveXL());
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

    [Fact]
    public void LocalizationLinksCategoryAndOptionalClipsAndUpdatesOnlyMatchingKeys()
    {
        var source = Source();
        var pack = new PosePack("Chase81", "KatanaTestPose", "Katana", [source]);
        const string key = "UI-Photomode-chase81katanatestpose";
        var labels = new PoseLocalization(true);
        var yaml = pack.PhotoMode(labels);
        Assert.Contains($"displayName: \"{key}\"", yaml);
        Assert.Contains($"displayName: \"{key}-man_base-lean\"", yaml);
        var original = labels.Merge(null, out var first);
        Assert.Empty(first);

        var categoryOnly = new PoseLocalization(false);
        var updated = new PosePack("Chase81", "KatanaTestPose", "Обновлено", [source]);
        Assert.Contains("displayName: \"Lean\"", updated.PhotoMode(categoryOnly));
        var bytes = categoryOnly.Merge(original, out var changed);
        Assert.Equal(key, Assert.Single(changed));
        using var reader = new CR2WReader(new MemoryStream(bytes));
        Assert.Equal(EFileReadErrorCodes.NoError, reader.ReadFile(out var file));
        var root = Assert.IsType<JsonResource>(file!.RootChunk);
        var data = Assert.IsType<localizationPersistenceOnScreenEntries>(root.Root.Chunk);
        Assert.Equal(2, data.Entries.Count);
        Assert.Equal("Обновлено", data.Entries[0].FemaleVariant.ToString());
        Assert.Equal("Lean", data.Entries[1].FemaleVariant.ToString());
    }

    [Fact]
    public void LocalizationPathAndLegacyRegistrationsFollowSelectedSet()
    {
        var source = Source();
        var pack = Pack(source);
        Assert.Equal(@"mod\localization.json", pack.LocalizationPath(""));
        Assert.Throws<InvalidDataException>(() => pack.LocalizationPath(@"..\file.json"));
        Assert.Throws<InvalidDataException>(() => pack.LocalizationPath(@"C:\file.json"));
        var yaml = new YamlStream();
        yaml.Load(new StringReader(pack.ArchiveXL("custom/en.json", true)));
        var root = yaml.Documents[0].RootNode;
        Assert.Equal(@"custom\en.json", root["localization"]["onscreens"]["en-us"].ToString());
        Assert.Equal(4, ((YamlSequenceNode)root["animations"]).Children.Count);
        Assert.DoesNotContain("photomode_replacer", pack.ArchiveXL());
        var draft = new PosePackDraft("A", "B", "C", [source], true, false, true)
        {
            Localization = true, LocalizationPath = "custom/en.json", PoseNames = true, LegacyNpc = true
        };
        Assert.Equal(draft.Serialize(), PosePackDraft.Parse(draft.Serialize()).Serialize());
    }

    [Theory]
    [InlineData("idle_stand_w_katana", "Idle Stand with Katana")]
    [InlineData("Kerry_Guitar1", "Kerry Guitar 1")]
    [InlineData("Johnny_LeanCouchPullCig1", "Johnny Lean Couch Pull Cig 1")]
    [InlineData("action__smg_01", "Action SMG 01")]
    public void DisplayNamesPreserveClipIdsAndCustomLabels(string name, string expected)
    {
        var source = Source();
        var clip = source.Clips[0] = new PoseClip(name, 1);
        var yaml = Pack(source).PhotoMode();
        Assert.Contains($"animationName: \"{name}\"", yaml);
        Assert.Contains($"displayName: \"{expected}\"", yaml);
        clip.Label = name;
        clip.FormatOriginalLabel();
        Assert.Equal(expected, clip.Label);
        clip.Label = "My_Pose";
        clip.FormatOriginalLabel();
        Assert.Equal("My_Pose", clip.Label);
    }

    [Fact]
    public void SuggestedPathTracksFirstIncludedSetWithoutChangingOverrides()
    {
        var first = Source();
        var second = Source();
        second.DepotPath = "other/second.anims";
        var pack = Pack(first, second);
        Assert.Equal(@"mod\localization.json", pack.LocalizationPath(""));
        first.Clips[0].Include = false;
        Assert.Equal(@"other\localization.json", PosePack.DefaultLocalizationPath([first, second]));
        Assert.Equal(@"other\localization.json", pack.LocalizationPath(""));
        Assert.Equal(@"custom\en.json", pack.LocalizationPath("custom/en.json"));
    }

    [Fact]
    public void PickerUsesOnlyAnimationFilesInsideTheArchive()
    {
        var root = Path.GetFullPath("archive");
        Assert.Equal(@"houndtest\animations\pma.anims",
            PoseSource.ArchiveAnimationPath(root, Path.Combine(root, "houndtest", "animations", "pma.anims")));
        Assert.Equal("pma.ANIMS", PoseSource.ArchiveAnimationPath(root, Path.Combine(root, "pma.ANIMS")));
        Assert.Empty(PoseSource.ArchiveAnimationPath(root, Path.Combine(root, "pma.glb")));
        Assert.Empty(PoseSource.ArchiveAnimationPath(root, Path.Combine(root, "..", "archive2", "pma.anims")));
    }

    [Fact]
    public void PreviewMatchesGeneratedIdAfterGroupChange()
    {
        var source = Source();
        var pack = Pack(source);
        foreach (var group in new[] { "man_base", "Test group" })
        {
            source.Group = group;
            var preview = PosePack.PoseId("Author", "My Pack", group, "lean");
            var yaml = pack.PhotoMode();
            Assert.Contains(preview + ":", yaml);
            Assert.Contains("!append-once " + preview, yaml);
            Assert.Contains("animationName: \"lean\"", yaml);
        }
    }

    [Fact]
    public void PreviewOnlyEntersDraftWhenEditedOrIncluded()
    {
        var source = Source();
        source.BeginPreview();
        Assert.False(source.Included);
        Assert.False(source.ShouldSaveInDraft());
        Assert.Throws<InvalidDataException>(() => Pack(source).PhotoMode());
        source.Included = true;
        Assert.True(source.ShouldSaveInDraft());
        source.Included = false;
        Assert.False(source.ShouldSaveInDraft());
        source.Clips[0].Label = "Custom";
        Assert.True(source.ShouldSaveInDraft());
        source.Included = true;
        Assert.Contains("Custom", Pack(source).PhotoMode());
    }

    [Fact]
    public void SharedCategoryUsesIndependentRigListsAndOriginalAnimationNames()
    {
        var source = Source();
        source.WomanAverage = true;
        var clip = source.Clips[0] = new PoseClip("Floating_Chase_B_Baked", 1);
        var pack = new PosePack("Hound", "hound_kissy_poses", " Kissy Poses ", [source]);
        Assert.Equal("hound_kissy_poses", pack.FileStem);
        Assert.Equal("hound_houndstooth", new PosePack("Hound", "Houndstooth", "Test", [source]).Id);
        Assert.Equal("Floating Chase B", clip.Label);
        var yaml = pack.PhotoMode();
        Assert.Contains("# Female poses", yaml);
        Assert.Contains("# Male poses", yaml);
        Assert.Contains("judyPoses: *hound_kissy_poses_femaleNPCs", yaml);
        Assert.Contains("kerryPoses: *hound_kissy_poses_maleNPCs", yaml);
        Assert.Contains("animationName: \"Floating_Chase_B_Baked\"", yaml);
        Assert.Contains("displayName: \"Kissy Poses\"", yaml);
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        var root = stream.Documents[0].RootNode;
        var male = (YamlSequenceNode)root["photo_mode.character.malePoses"];
        var female = (YamlSequenceNode)root["photo_mode.character.femalePoses"];
        Assert.NotSame(male, female);
        Assert.Equal(male[0].ToString(), female[0].ToString());
        Assert.Single(((YamlSequenceNode)root["photo_mode.character.poseCategories"]).Children);
        clip.Label = "  Custom  Baked  ";
        Assert.Contains("displayName: \"Custom  Baked\"", pack.PhotoMode());
        Assert.Contains("= \"Custom  Baked\"", pack.WorldBuilder());
        Assert.DoesNotContain("houndhound", pack.PhotoMode(new PoseLocalization(true)));
    }

    [Fact]
    public void ReplacerPathsFollowTheirOwnAnimationSet()
    {
        var male = Source();
        male.DepotPath = "poses/pma.anims";
        var female = new PoseSource("pwa.anims", "woman_base.rig", [new PoseClip("Table_B_Baked", 1)])
        {
            DepotPath = "poses/pwa.anims", Group = "Woman_Base"
        };
        var pack = Pack(female, male);
        var xl = new YamlStream();
        xl.Load(new StringReader(pack.ArchiveXL(null, true)));
        var rows = (YamlSequenceNode)xl.Documents[0].RootNode["animations"];
        Assert.Equal(8, rows.Children.Count);
        foreach (var row in rows.Children)
        {
            var entity = row["entity"].ToString();
            var isFemale = entity == "photomode_wa.ent" || entity.Contains("_woman_") || entity.Contains("_fem");
            Assert.Equal(isFemale ? @"poses\pwa.anims" : @"poses\pma.anims", row["set"].ToString());
        }
        Assert.Contains("photomode_npc_npv_fem2.ent", Pack(female).ArchiveXL(null, true));
        Assert.DoesNotContain("npv_masc", Pack(female).ArchiveXL(null, true));
        Assert.DoesNotContain("npv_fem", Pack(male).ArchiveXL(null, true));
        Assert.DoesNotContain("photomode_replacer", pack.ArchiveXL());
        var yaml = pack.PhotoMode();
        Assert.Contains("PhotoModePoses.author_my_pack_woman_base_table_b_baked:", yaml);
        Assert.Contains("animationName: \"Table_B_Baked\"", yaml);
        Assert.Contains("displayName: \"Table B\"", yaml);
        var sections = new[] { "# Pose categories", "# Pose definitions", "# Male poses", "# Female poses", "# Male NPCs", "# Female NPCs" };
        var previous = -1;
        foreach (var heading in sections)
        {
            var index = yaml.IndexOf(heading, System.StringComparison.Ordinal);
            Assert.True(index > previous);
            previous = index;
        }
    }

    [Fact]
    public void SplitRigsHaveDistinctRecordsAndFilterNpcLists()
    {
        var source = Source();
        source.WomanAverage = true;
        source.Clips[1].Include = true;
        source.Clips[1].ForNpcs = false;
        var stream = new YamlStream();
        stream.Load(new StringReader(Pack(source).PhotoMode(splitCategories: true)));
        var root = stream.Documents[0].RootNode;
        Assert.Equal(2, ((YamlSequenceNode)root["photo_mode.character.poseCategories"]).Children.Count);
        foreach (var (rig, npc) in new[] { ("male", "kerry"), ("female", "judy") })
        {
            var id = $"PhotoModePoses.author_my_pack_man_base_lean_{rig}";
            Assert.Equal($"PhotoModePoseCategories.author_my_pack_{rig}", root[id]["category"].ToString());
            Assert.Equal("lean", root[id]["animationName"].ToString());
            Assert.Equal(2, ((YamlSequenceNode)root[$"photo_mode.character.{rig}Poses"]).Children.Count);
            Assert.Equal(id, Assert.Single(((YamlSequenceNode)root[$"photo_mode.character.{npc}Poses"]).Children).ToString());
        }
    }

    [Fact]
    public void ExcludingNpcsRequiresAPlayerRig()
    {
        var source = Source();
        source.Clips[0].ForNpcs = false;
        Assert.DoesNotContain("kerryPoses", Pack(source).PhotoMode());
        source.ManAverage = false;
        source.ManBig = true;
        Assert.Throws<InvalidDataException>(() => Pack(source).PhotoMode());
    }

    [Fact]
    public void CategoryKeyAndNpcOptionsRoundTrip()
    {
        var source = Source();
        source.Clips[0].ForNpcs = false;
        var key = PosePack.DefaultCategoryKey("Hound", "hound_heres_johnny");
        Assert.Equal("UI-Photomode-hound-heres-johnny", key);
        var draft = new PosePackDraft("A", "B", "C", [source], true, false, true)
            { CategoryKey = key, SplitCategories = true };
        var saved = PosePackDraft.Parse(draft.Serialize());
        Assert.True(saved.SplitCategories);
        Assert.Equal(key, saved.CategoryKey);
        Assert.False(saved.Sources[0].Clips[0].ForNpcs);
        var loc = new PoseLocalization(false);
        Assert.Contains(key, Pack(source).PhotoMode(loc, true, key));
        Assert.Contains(key, System.Text.Encoding.ASCII.GetString(loc.Merge(null, out _)));
        Assert.Throws<InvalidDataException>(() => Pack(source).PhotoMode(loc, true, "two words"));
    }
}
