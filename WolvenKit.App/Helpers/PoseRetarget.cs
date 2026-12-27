using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WolvenKit.RED4.Types;
using M = System.Numerics.Matrix4x4;
using Q = System.Numerics.Quaternion;
using V = System.Numerics.Vector3;

namespace WolvenKit.App.Helpers;

public static class PoseRetarget
{
    public const string Man = @"base\characters\base_entities\man_base\man_base.rig";
    public const string Woman = @"base\characters\base_entities\woman_base\woman_base.rig";

    public static bool IsAverage(string? path) =>
        Man.Equals(path, StringComparison.OrdinalIgnoreCase) || Woman.Equals(path, StringComparison.OrdinalIgnoreCase);

    public sealed record Joint(string Name, int Parent, V Position, Q Rotation);

    public static Joint[] Read(animRig rig)
    {
        var count = rig.BoneNames.Count;
        if (count == 0 || rig.BoneTransforms.Count != count || rig.BoneParentIndexes.Count != count)
            throw new InvalidDataException("Incomplete rig reference pose.");
        var joints = new Joint[count];
        for (var i = 0; i < count; i++)
        {
            var t = rig.BoneTransforms[i];
            var q = new Q(t.Rotation.I, t.Rotation.K, -t.Rotation.J, t.Rotation.R);
            var p = new V(t.Translation.X, t.Translation.Z, -t.Translation.Y);
            if (q.LengthSquared() < 1e-8f || !float.IsFinite(q.LengthSquared() + p.LengthSquared()))
                throw new InvalidDataException($"Invalid reference transform at joint {i}.");
            joints[i] = new(rig.BoneNames[i].GetResolvedText() ?? "", (int)rig.BoneParentIndexes[i], p, Q.Normalize(q));
        }
        return joints;
    }

    private static Dictionary<string, int> Index(Joint[] rig)
    {
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rig.Length; i++)
        {
            var bone = rig[i];
            if (string.IsNullOrEmpty(bone.Name) || !names.TryAdd(bone.Name, i))
                throw new InvalidDataException($"Missing or duplicate joint name at {i}.");
            if (bone.Parent < -1 || bone.Parent >= i)
                throw new InvalidDataException($"Invalid parent for {bone.Name}.");
        }
        return names;
    }

    public static CapturedPose[] Convert(IReadOnlyList<CapturedPose> poses, Joint[] source, Joint[] target,
        bool preserveLengths, bool preserveAttachments)
    {
        var names = Index(source);
        Index(target);
        if (source.Length != target.Length || poses.Any(p => p.Locals.Length != source.Length))
            throw new InvalidDataException("Incompatible skeleton sizes. No poses were converted.");

        var result = poses.Select(p => p with { Locals = new M[target.Length],
            AttachmentBaked = preserveAttachments && p.AttachmentBaked }).ToArray();
        for (var i = 0; i < target.Length; i++)
        {
            var dst = target[i];
            if (!names.TryGetValue(dst.Name, out var j))
                throw new InvalidDataException($"Source rig lacks {dst.Name}.");
            var src = source[j];
            if (src.Parent != (dst.Parent < 0 ? -1 : names[target[dst.Parent].Name]))
                throw new InvalidDataException($"Different parent for {dst.Name}.");

            var attachment = dst.Name is "WeaponLeft" or "WeaponRight";
            var rest = M.CreateFromQuaternion(dst.Rotation);
            var correction = M.Transpose(M.CreateFromQuaternion(src.Rotation)) * rest;
            for (var k = 0; k < poses.Count; k++)
            {
                var local = poses[k].Locals[j];
                if (attachment)
                {
                    result[k].Locals[i] = preserveAttachments ? local : rest * M.CreateTranslation(dst.Position);
                    continue;
                }
                if (!M.Decompose(local, out _, out var rotation, out var position))
                    throw new InvalidDataException($"Cannot decompose {dst.Name} in {poses[k].Name}.");

                // Row vectors: keep the animated local rotation relative to the source bind pose.
                // Pelvis translation includes authored crouching/sitting, even when limb lengths are fixed.
                var translation = !preserveLengths ? position :
                    dst.Name == "Hips" ? dst.Position + (position - src.Position) : dst.Position;
                result[k].Locals[i] = M.CreateFromQuaternion(rotation) * correction * M.CreateTranslation(translation);
            }
        }
        return result;
    }
}
