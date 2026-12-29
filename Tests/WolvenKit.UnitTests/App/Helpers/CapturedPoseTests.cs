using System.IO;
using WolvenKit.App.Helpers;
using WolvenKit.App.Helpers.PosePacks;
using WolvenKit.RED4.Archive.IO;
using WolvenKit.RED4.Types;
using Xunit;
using M = System.Numerics.Matrix4x4;
using Q = System.Numerics.Quaternion;
using V = System.Numerics.Vector3;
using Joint = WolvenKit.App.Helpers.PoseRetarget.Joint;

namespace WolvenKit.UnitTests.App.Helpers;

public class CapturedPoseTests
{
    [Theory]
    [InlineData("Right", 1)]
    [InlineData("Left", 2)]
    public void BakedAttachmentRoundTripsWithThePreviewTransform(string hand, int joint)
    {
        string[] bones = ["Root", "WeaponRight", "WeaponLeft"];
        var offset = new PhotoPropTransform(new(0.01f, -0.04f, 0.06f), new(12, 24, -35)).Matrix;
        var local = M.CreateRotationY(0.6f) * M.CreateTranslation(0.11f, 0.2f, -0.23f);
        var source = new CapturedPose("Adjusted", [M.Identity, local, local], new("Items.test", hand));
        var pose = source.BakeAttachment(bones, offset);
        Assert.Equal(local, source.Locals[joint]);
        Assert.Equal(local, pose.Locals[3 - joint]);
        Assert.Equal(M.Identity, pose.Locals[0]);
        Assert.Throws<InvalidDataException>(() => pose.BakeAttachment(bones, offset));
        Assert.Throws<InvalidDataException>(() => source.BakeAttachment(["Root", "A", "B"], offset));

        var bytes = CapturedPose.Encode(new("base\\man_base.rig"), [pose]);
        using var reader = new CR2WReader(new MemoryStream(bytes));
        reader.ReadFile(out var file, false);
        var set = Assert.IsType<animAnimSet>(file!.RootChunk);
        var buffer = Assert.IsType<animAnimationBufferCompressed>(set.Animations[0].Chunk!.Animation.Chunk!.AnimBuffer.Chunk);
        buffer.TempBuffer = set.AnimationDataChunks[0].Buffer;
        buffer.ReadBuffer();
        var p = Assert.IsType<animKeyPosition>(buffer.ConstAnimKeys[joint * 2]).Position;
        var q = Assert.IsType<animKeyRotation>(buffer.ConstAnimKeys[joint * 2 + 1]).Rotation;
        var decoded = M.CreateFromQuaternion(new(q.I, q.K, -(float)q.J, q.R)) *
                      M.CreateTranslation(p.X, p.Z, -(float)p.Y);
        var parent = M.CreateRotationX(0.8f);
        var expected = offset * local * parent;
        var actual = decoded * parent;
        Assert.True(System.Numerics.Vector3.Distance(expected.Translation, actual.Translation) < 0.00001f);
        Assert.Equal(expected.M11, actual.M11, 5);
        Assert.Equal(expected.M23, actual.M23, 5);
        Assert.Equal(expected.M32, actual.M32, 5);
    }

    [Fact]
    public void IncrementSkipsExistingNamesAndReusesGaps()
    {
        CapturedPose[] poses = [new("Guitar_01", [M.Identity]), new("guitar_03", [M.Identity])];
        Assert.Equal("Guitar_02", CapturedPose.NextName("Guitar", poses));
        Assert.Equal("Test_01", CapturedPose.NextName("Test", poses));
    }

    [Fact]
    public void ReorderedAndRenamedCapturesKeepFrameDetailsInYaml()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(dir.FullName, "test.anims");
            var path = CaptureItems.MetadataPath(dir.FullName, "test.anims");
            var original = new CapturedPose("A", [M.Identity])
            {
                SourceFrame = new("guitar", 127, 127.0 / 30), CdprClip = "guitar"
            };
            CapturedPose[] poses = [original with { Name = "Z" }, original];
            var metadata = new CaptureItems("", new());
            foreach (var pose in poses) metadata.Set(pose.Name, pose);
            var bytes = CapturedPose.Encode(new("man_base.rig"), poses);
            CaptureItems.Save(file, bytes, false, path, metadata);
            using var reader = new CR2WReader(new MemoryStream(bytes));
            reader.ReadFile(out var red, false);
            var source = PoseSource.FromSet(file, Assert.IsType<animAnimSet>(red!.RootChunk));
            CaptureItems.Apply(path, file, source);
            Assert.Equal("Z", source.Clips[0].Name);
            Assert.Equal("A", source.Clips[1].Name);
            Assert.Equal(original.SourceFrame, source.Clips[0].SourceFrame);
            var yaml = new PosePack("author", "test", "Guitar", [source]).PhotoMode();
            Assert.Contains("animation: guitar" + System.Environment.NewLine + "# Captured frame: 127 (4.23 s)", yaml);
            Assert.Contains("animationTime: 0", yaml);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void CreditSurvivesWithoutPropsAndDoesNotChangeYamlRecords()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "poses.anims");
            var path = CaptureItems.MetadataPath(directory.FullName, "poses.anims");
            var pose = new CapturedPose("Renamed", [M.Identity]) { CdprClip = "original_clip" };
            var bytes = CapturedPose.Encode(new("man_base.rig"), [pose, new("Custom", [M.Identity])]);
            var metadata = new CaptureItems("", new());
            metadata.Set(pose.Name, pose);
            CaptureItems.Save(file, bytes, false, path, metadata);
            using var reader = new CR2WReader(new MemoryStream(bytes));
            reader.ReadFile(out var red, false);
            var source = PoseSource.FromSet(file, Assert.IsType<animAnimSet>(red!.RootChunk));
            var pack = new PosePack("author", "test", "Test", [source]);
            var before = pack.PhotoMode();
            CaptureItems.Apply(path, file, source);
            var yaml = pack.PhotoMode();
            const string credit = "# Captured from an original CD PROJEKT RED (CDPR) animation: original_clip";
            Assert.Contains(credit + System.Environment.NewLine + "PhotoModePoses.", yaml);
            Assert.Equal(before, yaml.Replace(credit + System.Environment.NewLine, ""));
            Assert.Null(source.Clips[1].CdprClip);
            source.Clips[0].CdprClip = "clip\nInjected: true";
            Assert.DoesNotContain("\nInjected:", pack.PhotoMode());
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public void KnownGuitarRecordDoesNotNeedAReverseFactoryMatch()
    {
        const string id = "Items.sq017_electric_guitar_kerry";
        var expected = new CaptureItem(id, "Right");
        Assert.Equal(expected, CaptureItem.FromRecord(id, "WeaponRight", null));
        Assert.Equal(expected, CaptureItem.FromRecord(id, "WeaponRight", []));
        Assert.Equal(expected, CaptureItem.FromRecord(id, "WeaponRight",
            ["AttachmentSlots.WeaponLeft", "AttachmentSlots.WeaponRight"]));
        Assert.Null(CaptureItem.FromRecord(id, "WeaponRight", ["AttachmentSlots.WeaponLeft"]));
        Assert.Null(CaptureItem.FromRecord("Props.guitar", "WeaponRight", null));
        Assert.Null(CaptureItem.FromRecord(id, "Head", null));
    }

    [Fact]
    public void OnlyCompatibleWeaponSlotsMatch()
    {
        TweakDBID[] slots = ["AttachmentSlots.WeaponLeft"];
        Assert.Null(CaptureItem.Match("Items.test", "WeaponRight", slots));
        Assert.Null(CaptureItem.Match("Props.test", "WeaponLeft", slots));
        Assert.Null(CaptureItem.Match("Items.test", "WeaponLeft", []));
        Assert.Equal("Left", CaptureItem.Match("Items.test", "WeaponLeft", slots)!.Hand);
    }

    [Fact]
    public void SavedBindingReachesPhotoModeAndStaleBindingsAreIgnored()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "poses.anims");
            var path = CaptureItems.MetadataPath(directory.FullName, "poses.anims");
            var bytes = CapturedPose.Encode(new("base\\man_base.rig"), [new("Smoke", [M.Identity])]);
            CaptureItems.Save(file, bytes, false, path, new("", new() { ["Smoke"] = new("Items.cigarette_i_stick", "Left") }));
            using var reader = new CR2WReader(new MemoryStream(bytes));
            reader.ReadFile(out var red, false);
            var set = Assert.IsType<animAnimSet>(red!.RootChunk);
            var source = PoseSource.FromSet(file, set);
            CaptureItems.Apply(path, file, source);
            var yaml = new PosePack("author", "test", "Smoking", [source]).PhotoMode();
            Assert.Contains("AddItemId=Items.cigarette_i_stick,AttachmentSlots.WeaponLeft", yaml);
            Assert.Throws<IOException>(() => CaptureItems.Save(file, bytes, false, path, new("", new())));
            Assert.Equal("Left", CaptureItems.Read(path, bytes).Bindings["Smoke"].Hand);
            Assert.Empty(CaptureItems.Read(path, [1, 2]).Bindings);
            CaptureItems.Save(file, bytes, true, path, new("", new()));
            Assert.Empty(CaptureItems.Read(path, bytes).Bindings);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public void FactoryIndexResolvesSameEntityAcrossRecordsAndFiltersUnsupportedSlots()
    {
        const string entity = @"base\items\interactive\recreation\int_recreation_001__cigarette_i_stick.ent";
        var factories = new System.Collections.Generic.Dictionary<string, string> { ["cigarette_i_stick"] = entity };
        var index = CaptureItem.Index(["Items.cigarette_i_stick", "Items.misc"], factories, key => key switch
        {
            "Items.cigarette_i_stick.placementSlots" => new CArray<TweakDBID> { "AttachmentSlots.WeaponRight" },
            "Items.misc.placementSlots" => new CArray<TweakDBID> { "AttachmentSlots.Head" },
            _ => (CName)"cigarette_i_stick"
        });
        Assert.Equal("Items.cigarette_i_stick", Assert.Single(index[entity]));
    }

    [Fact]
    public void MergeMovesRenamedBindingAndClearsReplacedBinding()
    {
        var original = CapturedPose.Encode(new("man_base.rig"), [new("A", [M.Identity]), new("B", [M.Identity])]);
        var left = new CaptureItem("Items.one", "Left");
        var right = new CaptureItem("Items.two", "Right");
        CapturedPose[] poses = [new("A", [M.Identity], right), new("B", [M.Identity])];
        var incoming = CapturedPose.Encode(new("man_base.rig"), poses);
        var bindings = new System.Collections.Generic.Dictionary<string, CaptureItem> { ["A"] = left, ["B"] = left };
        var metadata = new CaptureItems("", bindings);
        metadata.CdprClips["B"] = "previous";
        metadata.Frames["B"] = new("old", 0, 0);
        poses[0] = poses[0] with { CdprClip = "original", SourceFrame = new("original", 127, 127.0 / 30) };
        CaptureItems.Merge(original, incoming, poses, metadata, (name, _) =>
            name == "A" ? CapturedPose.Conflict.Rename : CapturedPose.Conflict.Replace);
        Assert.Equal("original", Assert.Single(metadata.CdprClips).Value);
        Assert.Equal("original", metadata.CdprClips["A_2"]);
        Assert.Equal(poses[0].SourceFrame, metadata.Frames["A_2"]);
        Assert.False(metadata.Frames.ContainsKey("B"));
        Assert.Equal(left, bindings["A"]);
        Assert.Equal(right, bindings["A_2"]);
        Assert.False(bindings.ContainsKey("B"));
    }

    [Theory]
    [InlineData(CapturedPose.Conflict.Skip, 3, 0)]
    [InlineData(CapturedPose.Conflict.Replace, 3, 2)]
    [InlineData(CapturedPose.Conflict.Rename, 4, 0)]
    public void MergePreservesExistingClipsAndResolvesDuplicates(CapturedPose.Conflict action, int count, int index)
    {
        var original = CapturedPose.Encode(new("man_base.rig"), [new("A", [M.Identity]), new("B", [M.Identity])]);
        var incoming = CapturedPose.Encode(new("man_base.rig"),
            [new("A", [M.CreateTranslation(1, 2, 3)]), new("C", [M.Identity])]);
        var merged = CapturedPose.Merge(original, incoming, (_, _) => action);
        using var reader = new CR2WReader(new MemoryStream(merged!));
        reader.ReadFile(out var file, false);
        var set = Assert.IsType<animAnimSet>(file!.RootChunk);
        var clips = PoseSource.FromSet("poses.anims", set).Clips;
        Assert.Equal(count, clips.Count);
        Assert.Equal("B", clips[1].Name);
        Assert.Equal("C", clips[^1].Name);
        if (count == 4) Assert.Equal("A_2", clips[2].Name);
        var first = Assert.IsType<animAnimationBufferCompressed>(set.Animations[0].Chunk!.Animation.Chunk!.AnimBuffer.Chunk);
        Assert.Equal((uint)index, (uint)first.DataAddress.UnkIndex);
    }

    [Fact]
    public void MergeRejectsWrongRigAndAllowsCancellation()
    {
        var original = CapturedPose.Encode(new("man_base.rig"), [new("A", [M.Identity])]);
        var other = CapturedPose.Encode(new("woman_base.rig"), [new("B", [M.Identity])]);
        Assert.Throws<InvalidDataException>(() => CapturedPose.Merge(original, other, (_, _) => CapturedPose.Conflict.Skip));
        Assert.Throws<System.OperationCanceledException>(() =>
            CapturedPose.Merge(original, original, (_, _) => CapturedPose.Conflict.Cancel));
        Assert.Null(CapturedPose.Merge(original, original, (_, _) => CapturedPose.Conflict.Skip));
    }

    [Fact]
    public void SaveOnlyReplacesExistingSetWhenConfirmed()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "poses.anims");
            var first = CapturedPose.Encode(new("man_base.rig"), [new("A", [M.Identity]), new("B", [M.Identity])]);
            var second = CapturedPose.Encode(new("man_base.rig"), [new("B", [M.Identity])]);
            CapturedPose.Save(path, first, false);
            Assert.Throws<IOException>(() => CapturedPose.Save(path, second, false));
            Assert.Equal(first, File.ReadAllBytes(path));
            CapturedPose.Save(path, second, true);
            Assert.Equal(second, File.ReadAllBytes(path));
            Assert.Single(directory.GetFiles());
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public void StaticSetRoundTripsThroughPoseGenerator()
    {
        var bytes = CapturedPose.Encode(new("base\\man_base.rig"),
            [new("First", [M.Identity]), new("Second", [M.CreateRotationY(1) * M.CreateTranslation(1, 2, 3)])]);
        using var reader = new CR2WReader(new MemoryStream(bytes));
        reader.ReadFile(out var file, false);
        var set = Assert.IsType<animAnimSet>(file!.RootChunk);
        var source = PoseSource.FromSet("poses.anims", set);
        Assert.Equal(2, source.Clips.Count);
        Assert.Equal("Second", source.Clips[1].Name);
        var clip = set.Animations[1].Chunk!.Animation.Chunk!;
        var buffer = Assert.IsType<animAnimationBufferCompressed>(clip.AnimBuffer.Chunk);
        Assert.Equal(1u, (uint)buffer.DataAddress.UnkIndex);
        buffer.TempBuffer = set.AnimationDataChunks[1].Buffer;
        buffer.ReadBuffer();
        var position = Assert.IsType<animKeyPosition>(buffer.ConstAnimKeys[0]).Position;
        Assert.Equal(-3f, (float)position.Y);
        Assert.Equal(2f, (float)position.Z);
        Assert.Equal(0.47943f, (float)Assert.IsType<animKeyRotation>(buffer.ConstAnimKeys[1]).Rotation.K, 4);
    }

    [Fact]
    public void DuplicateNamesAreRejected() =>
        Assert.Throws<InvalidDataException>(() => CapturedPose.Encode(new("man_base.rig"),
            [new("Pose", [M.Identity]), new("pose", [M.Identity])]));

    [Fact]
    public void RetargetMapsByNameAndEncodesTargetWithoutChangingCapture()
    {
        Joint[] src = [new("Root", -1, default, Q.Identity), new("Hips", 0, V.UnitY, Q.Identity),
            new("Arm", 1, V.UnitX, Q.CreateFromAxisAngle(V.UnitX, .5f)), new("WeaponRight", 0, default, Q.Identity)];
        Joint[] dst = [src[0], src[1] with { Position = 2 * V.UnitY }, src[3],
            new("Arm", 1, V.UnitZ, Q.CreateFromAxisAngle(V.UnitY, .3f))];
        var arm = M.CreateRotationX(.5f) * M.CreateTranslation(V.UnitX);
        var prop = M.CreateTranslation(V.One);
        var pose = new CapturedPose("Test", [M.Identity, M.CreateTranslation(.75f * V.UnitY), arm, prop]);
        var result = PoseRetarget.Convert([pose], src, dst, true, true);
        var bones = result[0].Locals;
        Assert.Equal(1.75f * V.UnitY, bones[1].Translation);
        Assert.Equal(prop, bones[2]);
        Assert.Equal(V.UnitZ, bones[3].Translation);
        Assert.True(V.Distance(V.TransformNormal(V.UnitX, bones[3]), V.Transform(V.UnitX, dst[3].Rotation)) < .0001f);
        Assert.Equal(arm, pose.Locals[2]);
        var reset = PoseRetarget.Convert([pose], src, dst, false, false)[0];
        Assert.Equal(M.Identity, reset.Locals[2]);
        Assert.Equal(V.UnitX, reset.Locals[3].Translation);
        using var reader = new CR2WReader(new MemoryStream(CapturedPose.Encode(new(PoseRetarget.Woman), result)));
        reader.ReadFile(out var file, false);
        Assert.Equal(PoseRetarget.Woman, Assert.IsType<animAnimSet>(file!.RootChunk).Rig.DepotPath.GetResolvedText());
    }

    [Fact]
    public void RetargetRejectsIncompatibleBones()
    {
        Joint[] src = [new("Root", -1, default, Q.Identity), new("Arm", 0, default, Q.Identity)];
        var pose = new CapturedPose("Test", [M.Identity, M.Identity]);
        foreach (var joint in new[] { src[1] with { Parent = -1 }, src[1] with { Name = "Leg" }, src[0] })
            Assert.Throws<InvalidDataException>(() => PoseRetarget.Convert([pose], src, [src[0], joint], true, true));
    }

    [Theory]
    [InlineData("POSE_WEAPON_KATANA")]
    [InlineData("POSE_CIGARETTE")]
    [InlineData("POSE_PHONE")]
    [InlineData("POSE_MICROPHONE")]
    public void NamedConfigSurvivesSaveAndOverridesPreviewModelOnlyForItsPose(string config)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(directory.FullName, "poses.anims");
            var path = CaptureItems.MetadataPath(directory.FullName, "poses.anims");
            CapturedPose[] poses =
            [
                new("Named", [M.Identity], new("Items.preview", "Right")) { WeaponConfig = config },
                new("Smoke", [M.Identity], new("Items.cigarette_i_stick", "Left")),
                new("Empty", [M.Identity])
            ];
            var bytes = CapturedPose.Encode(new(PoseRetarget.Man), poses);
            var metadata = new CaptureItems("", new());
            foreach (var pose in poses) metadata.Set(pose.Name, pose);
            CaptureItems.Save(file, bytes, false, path, metadata);
            using var reader = new CR2WReader(new MemoryStream(bytes));
            reader.ReadFile(out var red, false);
            var source = PoseSource.FromSet(file, Assert.IsType<animAnimSet>(red!.RootChunk));
            CaptureItems.Apply(path, file, source);
            var yaml = new PosePack("author", "test", "Mixed", [source]).PhotoMode();
            Assert.Contains($"acceptedWeaponConfig: {config}", yaml);
            Assert.DoesNotContain("Items.preview", yaml);
            Assert.Contains("AddItemId=Items.cigarette_i_stick,AttachmentSlots.WeaponLeft", yaml);
            Assert.Contains("acceptedWeaponConfig: POSE_HIDE_WEAPON", yaml);
            metadata.Set("Named", poses[1]);
            Assert.Empty(metadata.WeaponConfigs);
            Assert.Equal("Left", metadata.Bindings["Named"].Hand);
            metadata.Set("Named", poses[2]);
            Assert.False(metadata.Bindings.ContainsKey("Named"));
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
