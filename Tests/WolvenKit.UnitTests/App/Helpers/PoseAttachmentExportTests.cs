using System;
using System.IO;
using WolvenKit.App.Helpers;
using WolvenKit.RED4.Types;
using Xunit;
using Q = System.Numerics.Quaternion;
using V = System.Numerics.Vector3;

namespace WolvenKit.UnitTests.App.Helpers;

public class PoseAttachmentExportTests
{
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
