using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.Archive.IO;
using WolvenKit.RED4.Types;
using Matrix = System.Numerics.Matrix4x4;
using Q = System.Numerics.Quaternion;
using V = System.Numerics.Vector3;

namespace WolvenKit.App.Helpers;

public sealed record CaptureFrame(string Clip, int Frame, double Seconds)
{
    public override string ToString() => FormattableString.Invariant($"{Clip} · frame {Frame} ({Seconds:0.00} s)");
}

public sealed record CapturedPose(string Name, Matrix[] Locals, CaptureItem? HeldItem = null)
{
    public string? WeaponConfig { get; init; }
    public CaptureFrame? SourceFrame { get; init; }

    public static string NextName(string prefix, IEnumerable<CapturedPose> poses)
    {
        var used = poses.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; ; i++)
        {
            var candidate = FormattableString.Invariant($"{prefix}_{i:00}");
            if (!used.Contains(candidate)) return candidate;
        }
    }

    public string? CdprClip { get; init; }
    public bool AttachmentBaked { get; init; }
    public string Label => (WeaponConfig ?? HeldItem?.Label) is { } prop
        ? $"{Name}  ·  {prop}" + (AttachmentBaked ? "  ·  baked" : "")
        : Name;

    public CapturedPose BakeAttachment(IReadOnlyList<string> bones, Matrix offset)
    {
        if (AttachmentBaked || HeldItem?.Hand is not ("Left" or "Right") || bones.Count != Locals.Length)
            throw new InvalidDataException("Select a matching hand item before baking.");
        var bone = "Weapon" + HeldItem.Hand;
        var joint = Enumerable.Range(0, bones.Count).FirstOrDefault(i => bones[i] == bone, -1);
        if (joint < 0) throw new InvalidDataException($"Missing attachment bone {bone}.");

        // Preview uses row vectors: mesh * offset * jointLocal * parentWorld.
        var baked = (Matrix[])Locals.Clone();
        baked[joint] = offset * baked[joint];
        if (!Matrix.Decompose(baked[joint], out _, out _, out _))
            throw new InvalidDataException($"Cannot bake the transform on {bone}.");
        return this with { Locals = baked, AttachmentBaked = true };
    }

    // Two identical samples on the 30 fps grid, stored as constant channels.
    private const float Duration = 1f / 30;

    public enum Conflict { Cancel, Skip, Rename, Replace }

    internal static CR2WFile ReadSet(byte[] data)
    {
        using var reader = new CR2WReader(new MemoryStream(data));
        if (reader.ReadFile(out var file, false) != EFileReadErrorCodes.NoError || file?.RootChunk is not animAnimSet)
            throw new InvalidDataException("Could not read animation set.");
        return file;
    }

    public static byte[]? Merge(byte[] original, byte[] captures, Func<string, string, Conflict> resolve,
        Action<string, string>? onMerged = null)
    {
        var file = ReadSet(original);
        var target = (animAnimSet)file.RootChunk;
        var incoming = (animAnimSet)ReadSet(captures).RootChunk;
        if (target.Rig.DepotPath.GetResolvedText() is not { Length: > 0 } rig ||
            !rig.Equals(incoming.Rig.DepotPath.GetResolvedText(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The selected file uses a different or unknown rig.");

        static string Name(CHandle<animAnimSetEntry> entry) =>
            entry.Chunk?.Animation.Chunk?.Name.GetResolvedText() ?? throw new InvalidDataException("Unknown clip name.");

        var names = target.Animations.Select(Name).ToList();
        var reserved = names.Concat(incoming.Animations.Select(Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changed = new List<int>();
        var oldCount = target.AnimationDataChunks.Count;
        foreach (var entry in incoming.Animations)
        {
            var originalName = Name(entry);
            var name = originalName;
            var index = names.FindIndex(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
            var clip = entry.Chunk!.Animation.Chunk!;
            if (index >= 0)
            {
                var suffix = 2;
                while (reserved.Contains($"{name}_{suffix}")) suffix++;
                var suggestion = $"{name}_{suffix}";
                switch (resolve(name, suggestion))
                {
                    case Conflict.Skip: continue;
                    case Conflict.Rename:
                        clip.Name = name = suggestion;
                        reserved.Add(name);
                        index = -1;
                        break;
                    case Conflict.Replace:
                        clip.Name = name = names[index];
                        break;
                    default: throw new OperationCanceledException();
                }
            }

            var buffer = (animAnimationBufferCompressed)clip.AnimBuffer.Chunk!;
            var chunk = incoming.AnimationDataChunks[(int)(uint)buffer.DataAddress.UnkIndex];
            // Existing clips may share a chunk. Never overwrite their byte ranges.
            buffer.DataAddress.UnkIndex = (uint)target.AnimationDataChunks.Count;
            target.AnimationDataChunks.Add(chunk);
            if (index < 0)
            {
                index = names.Count;
                target.Animations.Add(entry);
                names.Add(name);
            }
            else
                target.Animations[index] = entry;
            changed.Add(index);
            onMerged?.Invoke(originalName, name);
        }
        if (changed.Count == 0) return null;

        using var stream = new MemoryStream();
        using (var writer = new CR2WWriter(stream, Encoding.UTF8, true))
            writer.WriteFile(file);
        var bytes = stream.ToArray();
        var check = (animAnimSet)ReadSet(bytes).RootChunk;
        if (!check.Animations.Select(Name).SequenceEqual(names) ||
            check.AnimationDataChunks.Count != target.AnimationDataChunks.Count)
            throw new InvalidDataException("Animation set verification failed.");
        for (var i = 0; i < check.AnimationDataChunks.Count; i++)
        {
            if (!check.AnimationDataChunks[i].Buffer.Buffer.GetBytes().AsSpan()
                    .SequenceEqual(target.AnimationDataChunks[i].Buffer.Buffer.GetBytes()))
                throw new InvalidDataException("Animation data verification failed.");
        }
        for (var i = 0; i < changed.Count; i++)
        {
            if (check.Animations[changed[i]].Chunk?.Animation.Chunk?.AnimBuffer.Chunk
                is not animAnimationBufferCompressed b || (uint)b.DataAddress.UnkIndex != oldCount + i)
                throw new InvalidDataException("Pose buffer verification failed.");
        }
        return bytes;
    }

    public static void Save(string path, byte[] bytes, bool replace)
    {
        // Finish writing on the same volume before replacing an existing set.
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: replace);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static byte[] Encode(CResourceReference<animRig> rig, IReadOnlyList<CapturedPose> poses)
    {
        if (poses.Count == 0)
            throw new InvalidDataException("Capture a pose first.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var set = new animAnimSet { Rig = rig };
        foreach (var pose in poses)
        {
            if (!names.Add(pose.Name) || string.IsNullOrWhiteSpace(pose.Name) ||
                pose.Name.Equals("None", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Use a unique name for each pose.");
            if (pose.Locals.Length != poses[0].Locals.Length || pose.Locals.Length is 0 or > 8192)
                throw new InvalidDataException("Invalid joint count.");

            var buffer = new animAnimationBufferCompressed
            {
                Duration = Duration, NumFrames = 2, NumJoints = (ushort)pose.Locals.Length,
                DataAddress = new() { UnkIndex = (uint)set.AnimationDataChunks.Count, FsetInBytes = 0 },
                ConstAnimKeys = new(), AnimKeys = new(), AnimKeysRaw = new(),
                TrackKeys = new(), ConstTrackKeys = new(), TempBuffer = new(),
                IsScaleConstant = true
            };
            for (ushort i = 0; i < pose.Locals.Length; i++)
            {
                if (!Matrix.Decompose(pose.Locals[i], out var s, out var r, out var p) ||
                    !float.IsFinite(s.LengthSquared() + r.LengthSquared() + p.LengthSquared()))
                    throw new InvalidDataException($"Invalid transform for joint {i}.");

                r = Q.Normalize(r);
                buffer.ConstAnimKeys.Add(new animKeyPosition { Idx = i, Position = new V(p.X, -p.Z, p.Y) });
                buffer.ConstAnimKeys.Add(new animKeyRotation { Idx = i, Rotation = new Q(r.X, -r.Z, r.Y, r.W) });
                if (V.DistanceSquared(s, V.One) > 1e-10f)
                {
                    buffer.IsScaleConstant = false;
                    buffer.ConstAnimKeys.Add(new animKeyScale { Idx = i, Scale = new V(s.X, s.Z, s.Y) });
                }
            }
            buffer.NumConstAnimKeys = (uint)buffer.ConstAnimKeys.Count;
            buffer.WriteBuffer();
            buffer.DataAddress.ZeInBytes = buffer.TempBuffer.Buffer.MemSize;
            set.AnimationDataChunks.Add(new animAnimDataChunk
            {
                Buffer = new SerializationDeferredDataBuffer(buffer.TempBuffer.Buffer.GetBytes())
            });
            var clip = new animAnimation
            {
                Name = pose.Name, AnimationType = Enums.animAnimationType.Normal,
                Duration = Duration, AnimBuffer = new(buffer)
            };
            set.Animations.Add(new animAnimSetEntry { Animation = new(clip) });
        }

        using var stream = new MemoryStream();
        using var writer = new CR2WWriter(stream, Encoding.UTF8, true);
        writer.WriteFile(new CR2WFile { RootChunk = set });
        return stream.ToArray();
    }
}
