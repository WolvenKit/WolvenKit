using System;
using System.IO;
using WolvenKit.App.Helpers;
using WolvenKit.RED4.Types;
using Xunit;
using M = System.Numerics.Matrix4x4;
using Q = System.Numerics.Quaternion;
using V = System.Numerics.Vector3;

namespace WolvenKit.UnitTests.App.Helpers;

public class PoseAttachmentExportTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void PastePreservesVisibleChannelsWithDifferentOffsets(bool position, bool rotation)
    {
        var sourceOffset = M.CreateRotationX(0.7f) * M.CreateTranslation(0.01f, -0.02f, 0.03f);
        var targetOffset = M.CreateRotationY(-0.3f) * M.CreateTranslation(-0.04f, 0.02f, 0.01f);
        var sourceRotation = Q.CreateFromAxisAngle(V.UnitZ, 1.2f);
        var targetRotation = Q.CreateFromAxisAngle(V.UnitX, -0.8f);
        var source = PoseAttachmentExport.VisibleAttachment(V.UnitX, sourceRotation, sourceOffset);
        var edit = PoseAttachmentExport.TransferAttachment(
            new(position ? source.Position : null, rotation ? source.Rotation : null),
            V.UnitY, targetRotation, targetOffset);
        var expected = sourceOffset * M.CreateFromQuaternion(sourceRotation) * M.CreateTranslation(V.UnitX);
        var original = targetOffset * M.CreateFromQuaternion(targetRotation) * M.CreateTranslation(V.UnitY);
        var actual = targetOffset * M.CreateFromQuaternion(edit.Rotation ?? targetRotation) *
                     M.CreateTranslation(edit.Position ?? V.UnitY);
        Assert.True(V.Distance(actual.Translation, (position ? expected : original).Translation) < 0.00001f);
        foreach (var axis in new[] { V.UnitX, V.UnitY, V.UnitZ })
            Assert.True(V.Distance(V.TransformNormal(axis, actual),
                V.TransformNormal(axis, rotation ? expected : original)) < 0.00001f);
    }

    [Fact]
    public void ApplyingTwoPosesPreservesBothAndReusesPrivateBuffers()
    {
        var set = new animAnimSet();
        foreach (var name in new[] { "first", "second" })
        {
            var data = new byte[32];
            data[0] = data[16] = 2;
            data[17] = 0x20;
            var buffer = new animAnimationBufferCompressed { NumConstAnimKeys = 2, Duration = 1 };
            buffer.TempBuffer = new SerializationDeferredDataBuffer(data);
            buffer.DataAddress.UnkIndex = (uint)set.AnimationDataChunks.Count;
            buffer.DataAddress.FsetInBytes = 0;
            buffer.DataAddress.ZeInBytes = (uint)data.Length;
            set.AnimationDataChunks.Add(new animAnimDataChunk { Buffer = new SerializationDeferredDataBuffer(data) });
            set.Animations.Add(new animAnimSetEntry
            {
                Animation = new animAnimation { Name = name, AnimationType = Enums.animAnimationType.Normal, AnimBuffer = buffer }
            });
        }

        var first = PoseAttachmentExport.Export(set, "first", 2, V.UnitX, Q.Identity);
        Assert.True(PoseAttachmentExport.ApplyVerified(set, "first", first));
        // Animation Preview calls ReadBuffer on the open document without a disk round trip.
        var preview = Assert.IsType<animAnimationBufferCompressed>(
            set.Animations[0].Chunk!.Animation.Chunk!.AnimBuffer.Chunk);
        preview.ReadBuffer();
        Assert.Equal(1f, (float)Assert.IsType<animKeyPosition>(preview.ConstAnimKeys[0]).Position.X);
        var second = PoseAttachmentExport.Export(set, "second", 2, V.UnitY, Q.Identity);
        Assert.True(PoseAttachmentExport.ApplyVerified(set, "second", second));
        preview.TempBuffer = new SerializationDeferredDataBuffer(new byte[32]);
        Assert.False(PoseAttachmentExport.ApplyVerified(set, "first", first));
        preview.ReadBuffer();
        Assert.Equal(1f, (float)Assert.IsType<animKeyPosition>(preview.ConstAnimKeys[0]).Position.X);
        Assert.Equal(2, set.AnimationDataChunks.Count);
        Assert.Equal(1f, BitConverter.ToSingle(set.AnimationDataChunks[0].Buffer.Buffer.GetBytes(), 4));
        Assert.Equal(1f, BitConverter.ToSingle(set.AnimationDataChunks[1].Buffer.Buffer.GetBytes(), 8));
    }

    [Fact]
    public void LocalOffsetRotatesWithSlotAndPreservesOtherJoint()
    {
        var data = new byte[48];
        using var writer = new BinaryWriter(new MemoryStream(data));
        writer.Write((ushort)2);
        writer.BaseStream.Position = 16;
        writer.Write((ushort)0x2002);
        writer.BaseStream.Position = 28;
        writer.Write(MathF.Sqrt(1 - MathF.Sqrt(0.5f)));
        writer.BaseStream.Position = 32;
        writer.Write((ushort)3);
        var buffer = new animAnimationBufferCompressed { NumConstAnimKeys = 3, Duration = 1 };
        var untouched = data[32..];
        PoseAttachmentExport.Patch(buffer, data, 2, V.UnitX, Q.CreateFromAxisAngle(V.UnitZ, -MathF.PI / 2));
        Assert.Equal(untouched, data[32..]);
        Assert.Equal(1f, BitConverter.ToSingle(data, 8), 5);
        Assert.Equal(0f, BitConverter.ToSingle(data, 28), 5);
    }

    [Fact]
    public void FingerAndSlotTransferLeavesUnselectedChannelsAlone()
    {
        var bytes = new byte[64];
        using var writer = new BinaryWriter(new MemoryStream(bytes));
        for (int i = 0; i < 4; i++)
        {
            writer.BaseStream.Position = i * 16;
            writer.Write((ushort)((i < 2 ? 48 : 26) | ((i % 2) << 13)));
        }
        var b = new animAnimationBufferCompressed { NumConstAnimKeys = 4, Duration = 1 };
        var turn = Q.CreateFromAxisAngle(V.UnitY, 1);
        PoseAttachmentExport.ReplaceChannels(b, bytes, new System.Collections.Generic.Dictionary<int, PoseAttachmentExport.Channels>
        {
            [48] = new(null, turn),
            [26] = new(V.UnitX, null)
        });
        Assert.Equal(0f, BitConverter.ToSingle(bytes, 4));
        Assert.Equal(1f, BitConverter.ToSingle(bytes, 36));
        Assert.Equal(0f, BitConverter.ToSingle(bytes, 56));
        b.TempBuffer = new SerializationDeferredDataBuffer(bytes);
        b.ReadBuffer();
        Assert.Equal(turn.Y, (float)((animKeyRotation)b.ConstAnimKeys[1]).Rotation.J, 5);
    }

    [Fact]
    public void RefusesMissingChannels()
    {
        var buffer = new animAnimationBufferCompressed { NumConstAnimKeys = 1, Duration = 1 };
        Assert.Throws<InvalidDataException>(() => PoseAttachmentExport.Patch(buffer, new byte[16], 0, V.One, Q.Identity));
    }
}
