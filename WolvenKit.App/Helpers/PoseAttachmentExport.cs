using System;
using System.IO;
using System.Collections.Generic;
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
    public readonly record struct Channels(V? Position, Q? Rotation);

    // Preview renders offset * joint (row vectors). Copy the visible attachment and
    // solve for the target joint so its own pending offset is applied exactly once.
    public static Channels VisibleAttachment(V position, Q rotation, System.Numerics.Matrix4x4 offset)
    {
        var turn = Q.CreateFromRotationMatrix(offset);
        return new(position + V.Transform(offset.Translation, rotation), Q.Normalize(rotation * turn));
    }

    public static Channels TransferAttachment(Channels source, V position, Q rotation, System.Numerics.Matrix4x4 offset)
    {
        if (offset == System.Numerics.Matrix4x4.Identity) return source;
        var target = VisibleAttachment(position, rotation, offset);
        var turn = source.Rotation is Q desired
            ? Q.Normalize(desired * Q.Inverse(Q.CreateFromRotationMatrix(offset))) : rotation;
        var move = source.Position != null || (source.Rotation != null && offset.Translation != V.Zero);
        return new(move ? (source.Position ?? target.Position!.Value) - V.Transform(offset.Translation, turn) : null,
            source.Rotation != null ? turn : null);
    }

    public static byte[] Export(animAnimSet original, string clip, int joint, V translation, Q rotation,
        IReadOnlyDictionary<int, Channels>? replacements = null)
    {
        // Round-trip first so neither the open document nor its shared buffers can be changed.
        var file = Read(Write(new CR2WFile { RootChunk = original }));
        var set = (animAnimSet)file.RootChunk;
        var buffer = Find(set, clip);
        var address = buffer.DataAddress;
        var data = Slice(set, buffer);
        if (replacements != null)
        {
            ReplaceChannels(buffer, data, replacements);
        }
        if (joint >= 0)
        {
            Patch(buffer, data, joint, translation, rotation);
        }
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

    // Commit only the verified clip. Other clips may share the original byte range.
    public static bool ApplyVerified(animAnimSet set, string clip, byte[] exported)
    {
        var edited = (animAnimSet)Read(exported).RootChunk;
        var target = Find(set, clip);
        var data = Slice(edited, Find(edited, clip));
        var original = Slice(set, target);
        if (data.Length != original.Length)
        {
            throw new InvalidDataException("Unexpected animation buffer length.");
        }
        // AnimationReader initializes a separate slice for ReadBuffer. Refresh it even
        // on repeated Apply, when the serialized chunk may already have the requested bytes.
        if (data.AsSpan().SequenceEqual(original))
        {
            target.TempBuffer = new SerializationDeferredDataBuffer(data);
            return false;
        }

        var address = target.DataAddress;
        var chunk = set.AnimationDataChunks[checked((int)(uint)address.UnkIndex)];
        var buffer = new SerializationDeferredDataBuffer(data);
        if (chunk.Buffer.Buffer.GetBytes().Length == data.Length &&
            set.Animations.All(a => a.Chunk?.Animation.Chunk?.AnimBuffer.Chunk is animAnimationBufferCompressed b &&
                (ReferenceEquals(b, target) || b.DataAddress.UnkIndex != address.UnkIndex)))
        {
            chunk.Buffer = buffer;
        }
        else
        {
            var index = (uint)set.AnimationDataChunks.Count;
            set.AnimationDataChunks.Add(new animAnimDataChunk { Buffer = buffer });
            address.UnkIndex = index;
            address.FsetInBytes = 0;
        }
        target.TempBuffer = new SerializationDeferredDataBuffer(data);
        return true;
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
        ReplaceChannels(b, data, new Dictionary<int, Channels> { [joint] = new(position, turn) });
    }

    public static void ReplaceChannels(animAnimationBufferCompressed b, byte[] data,
        IReadOnlyDictionary<int, Channels> replacements)
    {
        b.TempBuffer = new SerializationDeferredDataBuffer(data);
        b.ReadBuffer();
        var all = b.AnimKeys.Concat(b.AnimKeysRaw).Concat(b.ConstAnimKeys).ToLookup(k => (int)(ushort)k.Idx);
        foreach (var (idx, edit) in replacements)
        {
            var keys = all[idx];
            if (edit.Position != null)
            {
                var values = keys.OfType<animKeyPosition>().Select(k => new V(k.Position.X, k.Position.Y, k.Position.Z)).ToArray();
                if (values.Length == 0 || values.Any(v => !(V.Distance(v, values[0]) < 0.00001f)))
                    throw new InvalidDataException($"Joint {idx} needs a static position channel.");
            }
            if (edit.Rotation != null)
            {
                var values = keys.OfType<animKeyRotation>().Select(k => Q.Normalize(new Q(k.Rotation.I, k.Rotation.J, k.Rotation.K, k.Rotation.R))).ToArray();
                if (values.Length == 0 || values.Any(v => !(Math.Abs(Q.Dot(v, values[0])) > 0.999999f)))
                    throw new InvalidDataException($"Joint {idx} needs a static rotation channel.");
            }
        }

        using var writer = new BinaryWriter(new MemoryStream(data));
        var start = 0;
        void Replace(animKey key, bool packed, bool constant)
        {
            var offset = start;
            start += packed ? 10 : 16;
            int joint = key.Idx;
            if (!replacements.TryGetValue(joint, out var edit)) return;
            V value;
            if (key is animKeyPosition && edit.Position is V position)
            {
                value = position;
            }
            else if (key is animKeyRotation && edit.Rotation is Q rotation)
            {
                var turn = Q.Normalize(rotation);
                var divisor = MathF.Sqrt(1 + MathF.Abs(turn.W));
                value = new V(turn.X, turn.Y, turn.Z) / divisor;
                writer.BaseStream.Position = offset + (constant ? 0 : 2);
                writer.Write((ushort)(joint | 0x2000 | (turn.W < 0 ? 0x8000 : 0)));
            }
            else
            {
                return;
            }
            if (!float.IsFinite(value.LengthSquared())) throw new InvalidDataException("Invalid pose transform.");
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
