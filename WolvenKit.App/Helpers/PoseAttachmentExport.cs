using System;
using System.IO;
using System.Linq;
using System.Text;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.Archive.IO;
using WolvenKit.RED4.Types;
using V = System.Numerics.Vector3;
using Q = System.Numerics.Quaternion;

namespace WolvenKit.App.Helpers;

public static class PoseAttachmentExport
{
    public static byte[] Export(animAnimSet original, string clip, int joint, V translation, Q rotation)
    {
        // Round-trip first so neither the open document nor its shared buffers can be changed.
        var file = Read(Write(new CR2WFile { RootChunk = original }));
        var set = (animAnimSet)file.RootChunk;
        var buffer = Find(set, clip);
        var address = buffer.DataAddress;
        var data = Slice(set, buffer);
        Patch(buffer, data, joint, translation, rotation);
        // Other animations can reference the same chunk or range.
        address.UnkIndex = (uint)set.AnimationDataChunks.Count;
        address.FsetInBytes = 0;
        set.AnimationDataChunks.Add(new animAnimDataChunk { Buffer = new SerializationDeferredDataBuffer(data) });
        var result = Write(file);
        var check = (animAnimSet)Read(result).RootChunk;
        if (check.Animations.Count != original.Animations.Count || !Slice(check, Find(check, clip)).SequenceEqual(data))
        {
            throw new InvalidDataException("Could not verify the exported animation.");
        }
        return result;
    }

    private static animAnimationBufferCompressed Find(animAnimSet set, string name)
    {
        var anim = set.Animations.Select(a => a.Chunk?.Animation.Chunk)
            .SingleOrDefault(a => a?.Name.GetResolvedText() == name);
        if (anim?.AnimationType != Enums.animAnimationType.Normal ||
            anim.AnimBuffer.Chunk is not animAnimationBufferCompressed b ||
            b.InplaceCompressedBuffer != null || b.DefferedBuffer != null)
        {
            throw new InvalidDataException("Export needs a normal, chunk-backed compressed pose.");
        }
        return b;
    }

    private static byte[] Slice(animAnimSet set, animAnimationBufferCompressed buffer)
    {
        var a = buffer.DataAddress;
        return set.AnimationDataChunks[checked((int)(uint)a.UnkIndex)].Buffer.Buffer.GetBytes()
            .AsSpan(checked((int)(uint)a.FsetInBytes), checked((int)(uint)a.ZeInBytes)).ToArray();
    }

    private static byte[] Write(CR2WFile file)
    {
        using var stream = new MemoryStream();
        using var writer = new CR2WWriter(stream, Encoding.UTF8, true);
        writer.WriteFile(file);
        return stream.ToArray();
    }

    private static CR2WFile Read(byte[] bytes)
    {
        using var reader = new CR2WReader(new MemoryStream(bytes));
        if (reader.ReadFile(out var file, false) != EFileReadErrorCodes.NoError || file?.RootChunk is not animAnimSet)
        {
            throw new InvalidDataException("Could not read the animation set.");
        }
        return file;
    }

    // Edit only the attachment channels. Preserve unrelated quantized keys, times and tracks byte for byte.
    public static void Patch(animAnimationBufferCompressed b, byte[] data, int joint, V translation, Q rotation)
    {
        b.TempBuffer = new SerializationDeferredDataBuffer(data);
        b.ReadBuffer();
        var keys = b.AnimKeys.Concat(b.AnimKeysRaw).Concat(b.ConstAnimKeys).Where(k => k.Idx == joint).ToArray();
        var positions = keys.OfType<animKeyPosition>().Select(k => new V(k.Position.X, k.Position.Y, k.Position.Z)).ToArray();
        var rotations = keys.OfType<animKeyRotation>().Select(k => Q.Normalize(new Q(k.Rotation.I, k.Rotation.J, k.Rotation.K, k.Rotation.R))).ToArray();
        if (positions.Length == 0 || rotations.Length == 0 ||
            positions.Any(p => !(V.Distance(p, positions[0]) < 0.00001f)) ||
            rotations.Any(q => !(Math.Abs(Q.Dot(q, rotations[0])) > 0.999999f)) ||
            keys.OfType<animKeyScale>().Any(k => V.Distance(new V(k.Scale.X, k.Scale.Y, k.Scale.Z), V.One) > 0.00001f))
        {
            throw new InvalidDataException("Export requires a static attachment with position, rotation and unit scale.");
        }

        var position = positions[0] + V.Transform(translation, rotations[0]);
        var turn = Q.Normalize(rotations[0] * rotation);
        var divisor = MathF.Sqrt(1 + MathF.Abs(turn.W));
        var xyz = new V(turn.X, turn.Y, turn.Z) / divisor;
        if (!float.IsFinite(position.LengthSquared() + xyz.LengthSquared()))
        {
            throw new InvalidDataException("Invalid attachment transform.");
        }

        using var writer = new BinaryWriter(new MemoryStream(data));
        var start = 0;
        void Replace(animKey key, bool packed, bool constant)
        {
            var offset = start;
            start += packed ? 10 : 16;
            if (key.Idx != joint || key is not (animKeyPosition or animKeyRotation))
            {
                return;
            }
            var value = position;
            if (key is animKeyRotation)
            {
                writer.BaseStream.Position = offset + (constant ? 0 : 2);
                writer.Write((ushort)(joint | 0x2000 | (turn.W < 0 ? 0x8000 : 0)));
                value = xyz;
            }
            writer.BaseStream.Position = offset + 4;
            foreach (var component in new[] { value.X, value.Y, value.Z })
            {
                if (packed)
                {
                    writer.Write(Convert.ToUInt16((component + 1) * 32767.5f));
                }
                else
                {
                    writer.Write(component);
                }
            }
        }
        foreach (var key in b.AnimKeys) Replace(key, true, false);
        foreach (var key in b.AnimKeysRaw) Replace(key, false, false);
        foreach (var key in b.ConstAnimKeys) Replace(key, false, true);
    }
}
