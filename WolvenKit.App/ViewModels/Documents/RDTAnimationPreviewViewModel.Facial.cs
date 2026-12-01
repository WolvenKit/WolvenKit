using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using WolvenKit.RED4.Archive.Buffer;
using NMatrix = System.Numerics.Matrix4x4;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;
using Types = WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// The face of a facial animation: its float tracks (pose weights) through the head's .facialsetup ("Sermo": envelopes,
/// limits, influences, inbetweens, correctives), as the game and the Blender add-on's facial solver do, give the face
/// bones' local transforms: the bone's reference transform with the poses' rotations and translations added.
/// </summary>
public partial class RDTAnimationPreviewViewModel
{
    private FacialSolver? _facial;

    /// <summary>The face bones' local transforms for the current frame (null: the animation's own).</summary>
    private NMatrix?[]? _facialLocals;

    /// <summary>A .facialsetup was found for the head: the Face option.</summary>
    [ObservableProperty] private bool _hasFacialSetup;

    [ObservableProperty] private bool _showFace = true;

    [ObservableProperty] private string? _facialDetails;

    partial void OnShowFaceChanged(bool value) => UpdatePose();

    /// <summary>The head's .facialsetup, once the skeleton is set up; none for other rigs.</summary>
    private void LoadFacialSetup(string? rigPath, Types.animRig rig)
    {
        _facial = null;
        _facialLocals = null;
        HasFacialSetup = false;
        FacialDetails = null;
        if (rigPath is null || !IsHeadRig(rigPath) || _joints.Length == 0)
        {
            return;
        }

        try
        {
            var setupPath = FacialSetupPathOf(rigPath);
            if (setupPath is null || Parent.GetFileFromDepotPathOrCache(setupPath)?.RootChunk is not Types.animFacialSetup setup)
            {
                FacialDetails = "No .facialsetup found for this head";
                return;
            }

            // the setup's bone and track indices are its own rig's: matched to this rig by name
            var setupRig = Parent.GetFileFromDepotPathOrCache(setup.Rig.DepotPath)?.RootChunk as Types.animRig ?? rig;
            var jointIndices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < _joints.Length; i++)
            {
                if (_joints[i].Name is { } name)
                {
                    jointIndices.TryAdd(name, i);
                }
            }

            var trackIndices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < _trackNames.Length; i++)
            {
                trackIndices.TryAdd(_trackNames[i], i);
            }

            _facial = FacialSolver.Create(setup, setupRig, jointIndices, trackIndices, _joints.Length);
            HasFacialSetup = _facial is not null;
            FacialDetails = _facial is null
                ? $"{Path.GetFileName(setupPath)} could not be read"
                : $"Move the face with the head's facial setup ({Path.GetFileName(setupPath)}): the animation's pose tracks " +
                  $"as weights of its {_facial.MainPoseCount} main and {_facial.CorrectiveCount} corrective poses, on " +
                  $"{_facial.BoneCount} face bones.";
        }
        catch (Exception ex)
        {
            _facial = null;
            HasFacialSetup = false;
            _loggerService.Error(ex);
        }
    }

    /// <summary>
    /// &lt;head&gt;_rigsetup.facialsetup beside the head's rig, else another head of its body type
    /// (h0_001_ma_c__basehead -> ma\h0_000_ma_c__basehead\h0_000_ma_c__basehead_rigsetup.facialsetup); not the _lc ones.
    /// </summary>
    private string? FacialSetupPathOf(string rigPath)
    {
        var folder = Path.GetDirectoryName(rigPath);
        if (folder is null)
        {
            return null;
        }

        var own = Path.Combine(folder, Path.GetFileName(folder) + "_rigsetup.facialsetup");
        if (Parent.GetFileFromDepotPathOrCache(own)?.RootChunk is Types.animFacialSetup)
        {
            return own;
        }

        var bodyType = Path.GetDirectoryName(folder);
        if (bodyType is null)
        {
            return null;
        }

        var prefix = bodyType + @"\";
        return _archiveManager.Search(prefix.ToLowerInvariant(), WolvenKit.Common.ArchiveManagerScope.Everywhere)
            .Select(f => f.FileName)
            .Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                        n.EndsWith("_rigsetup.facialsetup", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.StartsWith(folder + @"\", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>The face bones' local transforms at the time, for World (none without the setup or with Face off).</summary>
    private void UpdateFacial(float time)
    {
        _facialLocals = null;
        if (_facial is null || !ShowFace || _clipTracks.Count == 0)
        {
            return;
        }

        try
        {
            var additive = SelectedClip?.Kind.StartsWith("Additive", StringComparison.Ordinal) == true;
            _facialLocals = _facial.Solve(index => _clipTracks.TryGetValue(index, out var keys) ? ValueAt(keys, time) : null,
                additive, _joints.Select(j => j.LocalMatrix).ToArray(), additive ? BaseTrackValue(time) : null);
        }
        catch (Exception ex)
        {
            // once: without the face from here on
            _facial = null;
            HasFacialSetup = false;
            _loggerService.Error(ex);
        }
    }

    /// <summary>
    /// The facial solver: a port of the Blender add-on's (animation\domain\facial\solver.py), at the highest level of
    /// detail, poses blended one after the other in the setup's order (tongue, eyes, face).
    /// </summary>
    private sealed class FacialSolver
    {
        private const float WeightThreshold = 0.001f;

        // envelope tracks
        private const int UpperFace = 1;
        private const int LowerFace = 2;
        private const int Lipsync = 4;
        private const int JaliJaw = 7;
        private const int JaliLips = 8;
        private const int MuzzleLips = 9;
        private const int MuzzleEyes = 10;
        private const int MuzzleBrows = 11;
        private const int MuzzleEyeDirections = 12;

        private readonly Part[] _parts;
        private readonly int[] _lipsyncOverrideTargets;
        private readonly int _lipsyncOverrideStart;
        private readonly int[] _trackOfSetupTrack;
        private readonly float[] _referenceTracks;
        private readonly int[] _usedJoints;
        private readonly float[] _input;
        private readonly float[] _output;
        private readonly NQuaternion[] _rotations;
        private readonly NVector3[] _translations;

        public int MainPoseCount => _parts.Sum(p => p.MainTracks.Length);
        public int CorrectiveCount => _parts.Sum(p => p.Correctives.Length);
        public int BoneCount => _usedJoints.Length;

        private FacialSolver(Part[] parts, int[] lipsyncOverrideTargets, int lipsyncOverrideStart, int[] trackOfSetupTrack,
            float[] referenceTracks, int[] usedJoints, int jointCount)
        {
            _parts = parts;
            _lipsyncOverrideTargets = lipsyncOverrideTargets;
            _lipsyncOverrideStart = lipsyncOverrideStart;
            _trackOfSetupTrack = trackOfSetupTrack;
            _referenceTracks = referenceTracks;
            _usedJoints = usedJoints;
            _input = new float[trackOfSetupTrack.Length];
            _output = new float[trackOfSetupTrack.Length];
            _rotations = new NQuaternion[jointCount];
            _translations = new NVector3[jointCount];
        }

        public static FacialSolver? Create(Types.animFacialSetup setup, Types.animRig setupRig,
            IReadOnlyDictionary<string, int> jointIndices, IReadOnlyDictionary<string, int> trackIndices, int jointCount)
        {
            if (setup.BakedData.Data is not AnimFacialSetupBakedDataBuffer baked ||
                setup.MainPosesData.Data is not AnimFacialSetupMainPosesDataBuffer main ||
                setup.CorrectivePosesData.Data is not AnimFacialSetupCorrectivePosesDataBuffer corrective)
            {
                return null;
            }

            // the setup rig's bones and tracks -> this rig's
            var boneNames = setupRig.BoneNames.Select(n => n.GetResolvedText() ?? "").ToArray();
            var jointOfBone = boneNames.Select(n => jointIndices.TryGetValue(n, out var j) ? j : -1).ToArray();
            var trackOfSetupTrack = setupRig.TrackNames
                .Select(n => trackIndices.TryGetValue(n.GetResolvedText() ?? "", out var t) ? t : -1)
                .ToArray();
            var referenceTracks = new float[trackOfSetupTrack.Length];
            for (var i = 0; i < Math.Min(referenceTracks.Length, setupRig.ReferenceTracks.Count); i++)
            {
                referenceTracks[i] = setupRig.ReferenceTracks[i];
            }

            var mapping = setup.Info.TracksMapping;
            var envelopeEnd = (int)(ushort)mapping.NumEnvelopes;
            var mainStart = envelopeEnd;
            var lipsyncOverrideStart = mainStart + (ushort)mapping.NumMainPoses;
            var lipsyncOutputStart = lipsyncOverrideStart + (ushort)mapping.NumLipsyncOverrides;

            var parts = new[]
            {
                Part.Read(baked.Tongue, main.Tongue, corrective.Tongue, jointOfBone, envelopeEnd, lipsyncOutputStart),
                Part.Read(baked.Eyes, main.Eyes, corrective.Eyes, jointOfBone, envelopeEnd, lipsyncOutputStart),
                Part.Read(baked.Face, main.Face, corrective.Face, jointOfBone, envelopeEnd, lipsyncOutputStart),
            };

            var usedJoints = setup.UsedTransformIndices
                .Select(i => (int)(ushort)i < jointOfBone.Length ? jointOfBone[(ushort)i] : -1)
                .Where(j => j >= 0)
                .Distinct()
                .ToArray();

            return new FacialSolver(parts, baked.LipsyncOverridesIndexMapping.Select(i => (int)(ushort)i).ToArray(),
                lipsyncOverrideStart, trackOfSetupTrack, referenceTracks, usedJoints, jointCount);
        }

        /// <summary>
        /// The used face bones' local transforms (reference with the poses' deltas), from the animation's track values
        /// (an additive animation's are deltas over the rig's reference tracks).
        /// </summary>
        public NMatrix?[] Solve(Func<int, float?> trackValue, bool additive, NMatrix[] referenceLocals,
            Func<int, float?>? baseValue = null)
        {
            for (var t = 0; t < _input.Length; t++)
            {
                var animTrack = _trackOfSetupTrack[t];
                var value = animTrack >= 0 ? trackValue(animTrack) : null;
                // an additive animation's deltas go over the base animation's values, or the rig's reference ones
                var under = (animTrack >= 0 ? baseValue?.Invoke(animTrack) : null) ?? _referenceTracks[t];
                _input[t] = value is { } v ? (additive ? under + v : v) : under;
            }

            Array.Copy(_input, _output, _input.Length);
            Array.Fill(_rotations, NQuaternion.Identity);
            Array.Fill(_translations, NVector3.Zero);

            var blends = new List<(Poses Poses, float[] Weights)>();
            foreach (var part in _parts)
            {
                SolvePart(part, blends);
            }

            foreach (var (poses, weights) in blends)
            {
                Blend(poses, weights);
            }

            var locals = new NMatrix?[referenceLocals.Length];
            foreach (var joint in _usedJoints)
            {
                if (joint >= referenceLocals.Length ||
                    !NMatrix.Decompose(referenceLocals[joint], out var scale, out var rotation, out var translation))
                {
                    continue;
                }

                var rotated = NQuaternion.Normalize(Multiply(rotation, _rotations[joint]));
                locals[joint] = NMatrix.CreateScale(scale) * NMatrix.CreateFromQuaternion(rotated) *
                                NMatrix.CreateTranslation(translation + _translations[joint]);
            }

            return locals;
        }

        private void SolvePart(Part part, List<(Poses Poses, float[] Weights)> blends)
        {
            var output = _output;
            var upperFace = Math.Clamp(output[UpperFace], 0f, 2f);
            var lowerFace = Math.Clamp(output[LowerFace], 0f, 2f);
            var lipsync = Math.Clamp(output[Lipsync], 0f, 1f);
            var jaliJaw = Math.Clamp(output[JaliJaw], 0f, 2f);
            var jaliLips = Math.Clamp(output[JaliLips], 0f, 2f);
            var muzzleLips = Math.Clamp(output[MuzzleLips], 0f, 1f);
            var muzzleEyes = Math.Clamp(output[MuzzleEyes], 0f, 1f);
            var muzzleBrows = Math.Clamp(output[MuzzleBrows], 0f, 1f);
            var muzzleEyeDirections = Math.Clamp(output[MuzzleEyeDirections], 0f, 1f);

            // envelopes: the clamped input, by its envelope's muzzle
            Span<float> muzzle = [1f, 1f, 1f - muzzleEyes, 1f - muzzleBrows, 1f - muzzleEyeDirections, 1f];
            for (var i = 0; i < part.EnvTracks.Length; i++)
            {
                var track = part.EnvTracks[i];
                var weight = Math.Clamp(_input[track], 0f, 1f);
                if (weight <= WeightThreshold)
                {
                    weight = 0f;
                }

                var type = part.EnvTypes[i];
                output[track] = weight * (type < muzzle.Length ? muzzle[type] : 1f);
            }

            // limits (with lipsync)
            if (lipsync != 0f)
            {
                for (var i = 0; i < part.LimitTracks.Length; i++)
                {
                    var slider = part.LimitEnvelopes[i] switch
                    {
                        0 => jaliJaw,
                        1 => jaliLips,
                        _ => 1f,
                    };
                    var limit = LimitWeight(slider, part.LimitMin[i], part.LimitMid[i], part.LimitMax[i]);
                    var track = part.LimitTracks[i];
                    var current = output[track];
                    if (current > limit)
                    {
                        output[track] = current + (muzzleLips * (limit - current));
                    }
                }
            }

            Influences(part, output);

            // upper / lower face
            for (var i = 0; i < part.UlfTracks.Length; i++)
            {
                var multiplier = part.UlfParts[i] switch
                {
                    1 => upperFace,
                    2 => lowerFace,
                    _ => 1f,
                };
                var track = part.UlfTracks[i];
                output[track] = Math.Clamp(output[track] * multiplier, 0f, 1f);
            }

            // lipsync overrides (the whole map, once per part), lipsync poses
            if (lipsync != 0f)
            {
                for (var i = 0; i < _lipsyncOverrideTargets.Length; i++)
                {
                    var source = _lipsyncOverrideStart + i;
                    var target = _lipsyncOverrideTargets[i];
                    if (source < _input.Length && target < output.Length)
                    {
                        output[target] *= 1f + (lipsync * (_input[source] - 1f));
                    }
                }
            }

            for (var i = 0; i < part.LpsTracks.Length; i++)
            {
                var track = part.LpsTracks[i];
                var source = part.LpsOutputs[i];
                if (source >= 0 && source < _input.Length)
                {
                    output[track] = Math.Clamp(output[track] + _input[source], 0f, 1f);
                }
            }

            Influences(part, output);

            var inbetweens = Inbetweens(part, output);
            var correctives = Correctives(part, output, inbetweens);
            blends.Add((part.MainPoses, inbetweens));
            if (correctives.Length > 0)
            {
                blends.Add((part.CorrectivePoses, correctives));
            }
        }

        private static void Influences(Part part, float[] output)
        {
            for (var i = 0; i < part.InflTracks.Length; i++)
            {
                var track = part.InflTracks[i];
                var weight = output[track];
                if (weight <= 0f)
                {
                    continue;
                }

                var influence = 0f;
                for (var k = part.InflRowPtr[i]; k < part.InflRowPtr[i + 1]; k++)
                {
                    influence += output[part.InflIndices[k]];
                }

                if (influence >= 1f)
                {
                    weight = 0f;
                }
                else if (part.InflTypes[i] == 0)
                {
                    weight = Math.Min(weight, 1f - influence);
                }
                else if (part.InflTypes[i] == 1)
                {
                    weight *= 1f - (influence * influence);
                }
                else if (part.InflTypes[i] == 2)
                {
                    var opposite = 1f - influence;
                    weight *= opposite * opposite;
                }

                output[track] = weight;
            }
        }

        /// <summary>The weights of the main poses' inbetweens (a main pose's one or more poses).</summary>
        private static float[] Inbetweens(Part part, float[] output)
        {
            var weights = new float[part.IbThresholds.Length];
            for (var pose = 0; pose < part.MainTracks.Length; pose++)
            {
                var w = output[part.MainTracks[pose]];
                if (w < WeightThreshold)
                {
                    continue;
                }

                var start = part.IbRowPtr[pose];
                var end = part.IbRowPtr[pose + 1];
                var count = end - start;
                if (count == 1)
                {
                    weights[start] = w;
                    continue;
                }

                if (count < 1)
                {
                    continue;
                }

                var scopeStart = part.SmRowPtr[pose];
                if (w <= part.IbThresholds[start])
                {
                    weights[start] = w * Scope(part, scopeStart);
                }
                else if (w >= part.IbThresholds[end - 1])
                {
                    weights[end - 1] = 1f;
                }
                else
                {
                    var upper = 0;
                    for (var k = start; k < end; k++)
                    {
                        if (part.IbThresholds[k] <= w)
                        {
                            upper++;
                        }
                    }

                    var lower = upper - 1;
                    var upperWeight = (w - part.IbThresholds[start + lower]) * Scope(part, scopeStart + upper - 1);
                    weights[start + lower] = 1f - upperWeight;
                    weights[start + upper] = upperWeight;
                }
            }

            return weights;

            static float Scope(Part part, int index) =>
                index >= 0 && index < part.ScopeMultipliers.Length ? part.ScopeMultipliers[index] : 1f;
        }

        /// <summary>A corrective's weight: its parents' (main pose tracks, inbetweens) product.</summary>
        private static float[] Correctives(Part part, float[] output, float[] inbetweens)
        {
            var weights = new float[part.Correctives.Length];
            for (var c = 0; c < weights.Length; c++)
            {
                var weight = 1f;
                foreach (var (index, isInbetween, flag) in part.Correctives[c])
                {
                    if (flag > 0)
                    {
                        // not at the highest level of detail
                        weight = 0f;
                        break;
                    }

                    var parent = isInbetween
                        ? index < inbetweens.Length ? inbetweens[index] : 0f
                        : index < output.Length ? output[index] : 0f;
                    weight *= parent > 1f ? 1f : parent <= 0f ? 0f : parent;
                }

                weights[c] = weight;
            }

            for (var i = 0; i < part.CorrInflPoses.Length; i++)
            {
                var corrective = part.CorrInflPoses[i];
                if (corrective >= weights.Length)
                {
                    continue;
                }

                var current = weights[corrective];
                if (current <= WeightThreshold)
                {
                    continue;
                }

                var influence = 0f;
                for (var k = part.CorrInflRowPtr[i]; k < part.CorrInflRowPtr[i + 1]; k++)
                {
                    var influencer = part.CorrInflInfluencers[k];
                    influence += influencer < weights.Length ? weights[influencer] : 0f;
                }

                var bySpeed = (part.CorrInflTypes[i] & 1) != 0;
                var linear = (part.CorrInflTypes[i] & 2) != 0;
                if (linear)
                {
                    var opposite = 1f - influence;
                    current *= opposite;
                    if (bySpeed)
                    {
                        current *= opposite;
                    }
                }
                else if (influence >= 1f)
                {
                    current = 0f;
                }
                else if (!bySpeed)
                {
                    current = Math.Min(current, 1f - influence);
                }
                else
                {
                    current *= 1f - (influence * influence);
                }

                weights[corrective] = current;
            }

            return weights;
        }

        /// <summary>Each pose over the weight threshold, in order: translations added, rotations multiplied (nlerp by weight).</summary>
        private void Blend(Poses poses, float[] weights)
        {
            for (var pose = 0; pose < poses.Start.Length && pose < weights.Length; pose++)
            {
                var weight = weights[pose];
                if (weight <= WeightThreshold)
                {
                    continue;
                }

                for (var k = poses.Start[pose]; k < poses.Start[pose] + poses.Count[pose]; k++)
                {
                    var joint = poses.Joints[k];
                    if (joint < 0 || joint >= _rotations.Length)
                    {
                        continue;
                    }

                    _translations[joint] += poses.Translations[k] * weight;
                    var current = _rotations[joint];
                    var full = Multiply(current, poses.Rotations[k]);
                    _rotations[joint] = weight == 1f ? full : Nlerp(current, full, weight);
                }
            }
        }

        private static float LimitWeight(float slider, float minimum, float midpoint, float maximum)
        {
            if (slider < 1f)
            {
                var below = minimum + (slider * (midpoint - minimum));
                return Math.Clamp(below, Math.Min(minimum, midpoint), Math.Max(minimum, midpoint));
            }

            if (slider > 1f)
            {
                var above = midpoint + ((slider - 1f) * (maximum - midpoint));
                return Math.Clamp(above, Math.Min(midpoint, maximum), Math.Max(midpoint, maximum));
            }

            return midpoint;
        }

        /// <summary>The Hamilton product left * right.</summary>
        private static NQuaternion Multiply(NQuaternion l, NQuaternion r) => new(
            (l.W * r.X) + (l.X * r.W) + (l.Y * r.Z) - (l.Z * r.Y),
            (l.W * r.Y) - (l.X * r.Z) + (l.Y * r.W) + (l.Z * r.X),
            (l.W * r.Z) + (l.X * r.Y) - (l.Y * r.X) + (l.Z * r.W),
            (l.W * r.W) - (l.X * r.X) - (l.Y * r.Y) - (l.Z * r.Z));

        private static NQuaternion Nlerp(NQuaternion current, NQuaternion target, float weight)
        {
            if (NQuaternion.Dot(current, target) < 0f)
            {
                target = -target;
            }

            var blended = current + ((target - current) * weight);
            var length = blended.Length();
            return length >= 1e-8f ? blended * (1f / length) : current;
        }

        private sealed class Poses
        {
            public int[] Start = [];
            public int[] Count = [];
            public int[] Joints = [];
            public NQuaternion[] Rotations = [];
            public NVector3[] Translations = [];

            /// <summary>The poses' transforms, in the preview's axes: the game's (x, y, z) is the preview's (x, z, -y).</summary>
            public static Poses Read(AnimFacialSetupPosesPartData? data, int[] jointOfBone)
            {
                var poses = new Poses();
                if (data is null)
                {
                    return poses;
                }

                var count = data.Poses.Count;
                poses.Start = new int[count];
                poses.Count = new int[count];
                var joints = new List<int>();
                var rotations = new List<NQuaternion>();
                var translations = new List<NVector3>();
                for (var p = 0; p < count; p++)
                {
                    var info = data.Poses[p];
                    poses.Start[p] = joints.Count;
                    var n = (int)info.NumTransforms;
                    var offset = (int)info.TransformIdx;
                    for (var k = 0; k < n && offset + k < data.Transforms.Count; k++)
                    {
                        var transform = data.Transforms[offset + k];
                        var bone = (ushort)transform.Bone;
                        joints.Add(bone < jointOfBone.Length ? jointOfBone[bone] : -1);
                        var q = transform.Rotation;
                        rotations.Add(new NQuaternion(q.I, q.K, -q.J, q.R));
                        var t = transform.Translation;
                        translations.Add(new NVector3(t.X, t.Z, -t.Y));
                    }

                    poses.Count[p] = joints.Count - poses.Start[p];
                }

                poses.Joints = [.. joints];
                poses.Rotations = [.. rotations];
                poses.Translations = [.. translations];
                return poses;
            }
        }

        private sealed class Part
        {
            public int[] EnvTracks = [];
            public byte[] EnvTypes = [];
            public int[] LimitTracks = [];
            public byte[] LimitEnvelopes = [];
            public float[] LimitMin = [];
            public float[] LimitMid = [];
            public float[] LimitMax = [];
            public int[] InflTracks = [];
            public byte[] InflTypes = [];
            public int[] InflRowPtr = [0];
            public int[] InflIndices = [];
            public int[] UlfTracks = [];
            public byte[] UlfParts = [];
            public int[] LpsTracks = [];
            public int[] LpsOutputs = [];
            public int[] MainTracks = [];
            public int[] IbRowPtr = [0];
            public float[] IbThresholds = [];
            public int[] SmRowPtr = [0];
            public float[] ScopeMultipliers = [];
            public (int Index, bool IsInbetween, int Flag)[][] Correctives = [];
            public int[] CorrInflPoses = [];
            public byte[] CorrInflTypes = [];
            public int[] CorrInflRowPtr = [0];
            public int[] CorrInflInfluencers = [];
            public Poses MainPoses = new();
            public Poses CorrectivePoses = new();

            public static Part Read(FacialSetup_BakedPartData? baked, AnimFacialSetupPosesPartData? main,
                AnimFacialSetupPosesPartData? corrective, int[] jointOfBone, int envelopeEnd, int lipsyncOutputStart)
            {
                var part = new Part();
                if (baked is null)
                {
                    return part;
                }

                part.EnvTracks = baked.EnvelopesPerTrackMapping.Select(e => (int)(ushort)e.Track).ToArray();
                part.EnvTypes = baked.EnvelopesPerTrackMapping.Select(e => (byte)e.Envelope).ToArray();

                part.LimitTracks = baked.GlobalLimits.Select(e => (int)(ushort)e.Track).ToArray();
                part.LimitEnvelopes = baked.GlobalLimits.Select(e => (byte)e.Envelope).ToArray();
                part.LimitMin = baked.GlobalLimits.Select(e => (float)e.Min).ToArray();
                part.LimitMid = baked.GlobalLimits.Select(e => (float)e.Mid).ToArray();
                part.LimitMax = baked.GlobalLimits.Select(e => (float)e.Max).ToArray();

                part.InflTracks = baked.InfluencedPoses.Select(e => (int)(ushort)e.Track).ToArray();
                part.InflTypes = baked.InfluencedPoses.Select(e => (byte)e.Type).ToArray();
                part.InflRowPtr = RowPointers(baked.InfluencedPoses.Select(e => (int)(byte)e.NumInfluences));
                part.InflIndices = baked.InfluenceIndices.Select(i => (int)(ushort)i).ToArray();

                part.UlfTracks = baked.UpperLowerFace.Select(e => (int)(ushort)e.Track).ToArray();
                part.UlfParts = baked.UpperLowerFace.Select(e => (byte)e.Part).ToArray();

                part.LpsTracks = baked.LipsyncPosesSides.Select(e => (int)(ushort)e.Track).ToArray();
                part.LpsOutputs = part.LpsTracks.Select(t => t - envelopeEnd + lipsyncOutputStart).ToArray();

                part.MainTracks = baked.AllMainPoses.Select(e => (int)(ushort)e.Track).ToArray();
                var inbetweenCounts = baked.AllMainPoses.Select(e => (int)(byte)e.NumInbetweens).ToArray();
                part.IbRowPtr = RowPointers(inbetweenCounts);
                part.IbThresholds = baked.AllMainPosesInbetweens.Select(v => (float)v).ToArray();
                part.SmRowPtr = RowPointers(inbetweenCounts.Select(c => Math.Max(0, c - 1)));
                part.ScopeMultipliers = baked.AllMainPosesInbetweenScopeMultipliers.Select(v => (float)v).ToArray();

                // a corrective's parents: its global entries (tracks), then its inbetween entries (inbetween poses)
                var correctiveCount = corrective?.Poses.Count ?? 0;
                var parents = Enumerable.Range(0, correctiveCount).Select(_ => new List<(int, bool, int)>()).ToArray();
                foreach (var entry in baked.GlobalCorrectiveEntries)
                {
                    if ((ushort)entry.Index < correctiveCount)
                    {
                        parents[(ushort)entry.Index].Add(((ushort)entry.Track, false, (byte)entry.Unknown));
                    }
                }

                foreach (var entry in baked.InbetweenCorrectiveEntries)
                {
                    if ((ushort)entry.Index < correctiveCount)
                    {
                        parents[(ushort)entry.Index].Add(((ushort)entry.Track, true, (byte)entry.Unknown));
                    }
                }

                part.Correctives = parents.Select(p => p.ToArray()).ToArray();

                part.CorrInflPoses = baked.CorrectiveInfluencedPoses.Select(e => (int)(ushort)e.Index).ToArray();
                part.CorrInflTypes = baked.CorrectiveInfluencedPoses.Select(e => (byte)e.Type).ToArray();
                part.CorrInflRowPtr = RowPointers(baked.CorrectiveInfluencedPoses.Select(e => (int)(byte)e.NumInfluences));
                part.CorrInflInfluencers = baked.CorrectiveInfluenceIndices.Select(i => (int)(ushort)i).ToArray();

                part.MainPoses = Poses.Read(main, jointOfBone);
                part.CorrectivePoses = Poses.Read(corrective, jointOfBone);
                return part;
            }

            private static int[] RowPointers(IEnumerable<int> counts)
            {
                var pointers = new List<int> { 0 };
                foreach (var count in counts)
                {
                    pointers.Add(pointers[^1] + count);
                }

                return [.. pointers];
            }
        }
    }
}
