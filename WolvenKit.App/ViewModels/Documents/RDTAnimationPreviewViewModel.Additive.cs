using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using animAnimSet = WolvenKit.RED4.Types.animAnimSet;
using animAnimationType = WolvenKit.RED4.Types.Enums.animAnimationType;
using animRig = WolvenKit.RED4.Types.animRig;
using GltfModel = SharpGLTF.Schema2.ModelRoot;
using GltfNode = SharpGLTF.Schema2.Node;
using NMatrix = System.Numerics.Matrix4x4;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// A base animation for an additive one, chosen in the "Base" list: one of this file's normal animations, or of
/// another .anims file (entered by its path; its bones and tracks are matched by name). In the game an additive
/// animation is played over another one, so on its own (over the rig's reference pose) it often looks wrong.
/// </summary>
public sealed class AnimationBaseChoice
{
    public AnimationBaseChoice(string name, AnimationPreviewClip? clip, GltfNode[]? joints = null, string[]? trackNames = null)
    {
        Name = name;
        Clip = clip;
        Joints = joints;
        TrackNames = trackNames;
    }

    /// <summary>Its entry in the list.</summary>
    public string Name { get; }

    /// <summary>None: the rig's reference pose.</summary>
    public AnimationPreviewClip? Clip { get; }

    /// <summary>The skeleton it is decoded on: another file's; null for this file's own.</summary>
    public GltfNode[]? Joints { get; }

    /// <summary>Its rig's track names: another file's; null for this file's own.</summary>
    public string[]? TrackNames { get; }

    public override string ToString() => Name;
}

public partial class RDTAnimationPreviewViewModel
{
    private static readonly AnimationBaseChoice s_referencePose = new("Reference pose", null);

    /// <summary>Normal animations of other .anims files entered as bases (kept while this tab is open).</summary>
    private readonly List<AnimationBaseChoice> _otherBases = [];

    /// <summary>The selected base, ready to sample (null: the reference pose, or not an additive animation).</summary>
    private BaseClip? _baseClip;

    /// <summary>The base was picked in the list (else a face's gestures get the facial idle by themselves).</summary>
    private bool _basePickedByUser;

    /// <summary>The base is being set here, not in the list.</summary>
    private bool _settingBase;

    /// <summary>
    /// The facial idles a workspot plays a face's gestures over (its facialIdleFemaleAnimation / facialIdleMaleAnimation):
    /// the base of an additive facial animation in the game.
    /// </summary>
    private static readonly string[] s_facialIdles = ["idle__neutral__female", "idle__neutral__male"];

    /// <summary>Whether the selected animation is additive: the base list is shown.</summary>
    [ObservableProperty] private bool _isAdditive;

    [ObservableProperty] private IReadOnlyList<AnimationBaseChoice> _baseChoices = [s_referencePose];

    /// <summary>Null (the list being refilled): the reference pose.</summary>
    [ObservableProperty] private AnimationBaseChoice? _selectedBase = s_referencePose;

    /// <summary>Another .anims file to take base animations from (its depot path).</summary>
    [ObservableProperty] private string _baseAnimsPath = "";

    [ObservableProperty] private string _baseStatus = "";

    private static bool IsAdditiveKind(string? kind) => kind?.StartsWith("Additive", StringComparison.Ordinal) == true;

    /// <summary>The bases offered for the selected animation; the chosen one is kept when it still fits.</summary>
    private void UpdateBaseChoice()
    {
        IsAdditive = IsAdditiveKind(SelectedClip?.Kind);
        if (!IsAdditive)
        {
            _baseClip = null;
            return;
        }

        // the chosen base by name: this file's entries are made again for each animation
        var chosen = SelectedBase?.Name;
        var own = Clips
            .Where(c => !IsAdditiveKind(c.Kind))
            .Select(c => new AnimationBaseChoice(c.Name, c));
        BaseChoices = [s_referencePose, .. own, .. _otherBases];

        var keep = BaseChoices.FirstOrDefault(b => b.Name == chosen) ?? s_referencePose;

        // a face's gesture: over the facial idle, as a workspot plays it, unless a base was picked
        var idle = _isFacial ? FacialIdleFor(SelectedClip!.Name) : null;
        if (!_basePickedByUser && idle is not null)
        {
            keep = BaseChoices.FirstOrDefault(b => b.Clip is not null &&
                                                   (b.Name == idle || b.Name.EndsWith(": " + idle, StringComparison.Ordinal))) ?? keep;
        }

        _settingBase = true;
        try
        {
            if (ReferenceEquals(keep, SelectedBase))
            {
                OnSelectedBaseChanged(keep);
            }
            else
            {
                SelectedBase = keep;
            }
        }
        finally
        {
            _settingBase = false;
        }

        if (_isFacial && keep.Clip is null && idle is not null && BaseStatus.Length == 0)
        {
            BaseStatus = $"In the game a workspot plays face gestures over {idle}: enter the .anims that has it below";
        }
    }

    /// <summary>The facial idle for a gesture: the female one for a female clip, else the male one.</summary>
    private static string FacialIdleFor(string clip) =>
        clip.Contains("female", StringComparison.OrdinalIgnoreCase) ? s_facialIdles[0] : s_facialIdles[1];

    partial void OnSelectedBaseChanged(AnimationBaseChoice? value)
    {
        if (!_settingBase && value is not null)
        {
            _basePickedByUser = true;
        }

        try
        {
            _baseClip = IsAdditive && value is not null ? BaseClip.Create(value, this) : null;
            BaseStatus = _baseClip is { } b && b.MatchedJoints < _joints.Length && value?.Joints is not null
                ? $"{b.MatchedJoints} of {_joints.Length} bones found in the base's rig"
                : "";
        }
        catch (Exception ex)
        {
            _baseClip = null;
            BaseStatus = $"The base could not be read ({ex.Message})";
            _loggerService.Error(ex);
        }

        UpdatePose();
    }

    partial void OnBaseAnimsPathChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            _ = LoadBaseAnimsAsync(value.Trim().Trim('"'));
        }
    }

    /// <summary>The normal animations of another .anims file, added to the bases (the first one selected).</summary>
    private async Task LoadBaseAnimsAsync(string path)
    {
        BaseStatus = $"Decoding {Path.GetFileName(path)}...";
        try
        {
            if (Parent.GetFileFromDepotPathOrCache(path) is not { RootChunk: animAnimSet animSet } animsFile)
            {
                BaseStatus = $"Not found, or not an .anims file: {path}";
                return;
            }

            var rigPath = animSet.Rig.DepotPath;
            if (Parent.GetFileFromDepotPathOrCache(rigPath) is not { RootChunk: animRig rig } rigFile)
            {
                BaseStatus = $"Its rig was not found: {rigPath.GetResolvedText()}";
                return;
            }

            var rootMotion = _decodedRootMotion;
            var model = await Task.Run(() =>
            {
                var gltf = GltfModel.CreateModel();
                return _modTools.GetAnimation(animsFile, rigFile, Path.GetFileName(path), ref gltf, true, true, rootMotion,
                    _quietLogger) ? gltf : null;
            });
            if (_disposed)
            {
                return;
            }

            var skin = model?.LogicalSkins.FirstOrDefault(s => s.Name == "Armature");
            if (model is null || skin is null)
            {
                BaseStatus = "Its animations could not be decoded (see the log)";
                return;
            }

            var joints = Enumerable.Range(0, skin.JointsCount).Select(i => skin.GetJoint(i).Joint).ToArray();
            var trackNames = rig.TrackNames.Select(n => n.GetResolvedText() ?? "").ToArray();
            var normal = animSet.Animations
                .Select(e => e.Chunk?.Animation.Chunk)
                .Where(a => a is not null && !IsAdditiveKind(((animAnimationType)a.AnimationType).ToString()))
                .Select(a => a!.Name.GetResolvedText())
                .OfType<string>()
                .ToHashSet();

            var file = Path.GetFileNameWithoutExtension(path);
            var added = model.LogicalAnimations
                .Where(a => a.Name is not null && normal.Contains(a.Name))
                .Select(a => new AnimationBaseChoice($"{file}: {a.Name}",
                    new AnimationPreviewClip(a.Name!, a.Channels.Count > 0 ? a.Duration : 0f, nameof(animAnimationType.Normal), a),
                    joints, trackNames))
                .ToList();
            if (added.Count == 0)
            {
                BaseStatus = $"{Path.GetFileName(path)} has no normal animations";
                return;
            }

            _otherBases.RemoveAll(b => b.Name.StartsWith(file + ": ", StringComparison.OrdinalIgnoreCase));
            _otherBases.AddRange(added);
            BaseStatus = $"{added.Count} animations from {Path.GetFileName(path)}";
            UpdateBaseChoice();

            // the facial idle among them is picked by itself (a face's gesture); else the file's first animation
            if (SelectedBase is null || !added.Contains(SelectedBase))
            {
                SelectedBase = added[0];
            }
        }
        catch (Exception ex)
        {
            BaseStatus = $"{Path.GetFileName(path)} could not be read ({ex.Message})";
            _loggerService.Error(ex);
        }
    }

    /// <summary>
    /// An additive animation's bone over the base's: the animation is decoded with its deltas applied to the rig's
    /// local transforms (as exported), so the delta is taken back from them, then composed with the base's transform
    /// as the game does (rotation and scale multiplied, translation turned by the base's rotation).
    /// </summary>
    private NMatrix AdditiveOnBase(int index, float time, BaseClip baseClip)
    {
        var (bt, br, bs) = baseClip.Sample(index, BaseTime(baseClip, time)) ?? Bind(_joints[index]);
        var sampler = _samplers[index];
        if (!sampler.IsAnimated)
        {
            return JointSampler.Compose(bt, br, bs);
        }

        var (et, er, es) = sampler.Sample(time);
        var (rt, rr, rs) = sampler.Bind;
        var dt = et - rt;
        var dr = NQuaternion.Inverse(rr) * er;
        var ds = new NVector3(Ratio(es.X, rs.X), Ratio(es.Y, rs.Y), Ratio(es.Z, rs.Z));

        return JointSampler.Compose(
            bt + NVector3.Transform(dt * bs, br),
            NQuaternion.Normalize(br * dr),
            bs * ds);

        static float Ratio(float value, float bind) => Math.Abs(bind) > 1e-6f ? value / bind : 1f;
    }

    private static (NVector3, NQuaternion, NVector3) Bind(GltfNode joint)
    {
        var bind = joint.LocalTransform;
        return (bind.Translation, NQuaternion.Normalize(bind.Rotation), bind.Scale);
    }

    /// <summary>The base's time: it loops under the additive animation (a static pose stays on its frame).</summary>
    private static float BaseTime(BaseClip baseClip, float time) =>
        baseClip.Duration > 0 ? time % baseClip.Duration : 0f;

    /// <summary>The base's track values (per this rig's track index), for the facial solver; none without a base.</summary>
    private Func<int, float?>? BaseTrackValue(float time)
    {
        if (_baseClip is not { Tracks.Count: > 0 } baseClip)
        {
            return null;
        }

        var baseTime = BaseTime(baseClip, time);
        return index => baseClip.Tracks.TryGetValue(index, out var keys) ? ValueAt(keys, baseTime) : null;
    }

    /// <summary>A base animation, sampled per joint and track of this file's rig.</summary>
    private sealed class BaseClip
    {
        private readonly JointSampler?[] _samplers;

        private BaseClip(JointSampler?[] samplers, Dictionary<int, (float Time, float Value)[]> tracks, float duration)
        {
            _samplers = samplers;
            Tracks = tracks;
            Duration = duration;
        }

        public Dictionary<int, (float Time, float Value)[]> Tracks { get; }

        public float Duration { get; }

        public int MatchedJoints => _samplers.Count(s => s is not null);

        public (NVector3, NQuaternion, NVector3)? Sample(int index, float time) =>
            _samplers[index] is { IsAnimated: true } sampler ? sampler.Sample(time) : null;

        public static BaseClip? Create(AnimationBaseChoice choice, RDTAnimationPreviewViewModel owner)
        {
            if (choice.Clip is not { } clip)
            {
                return null;
            }

            var joints = owner._joints;
            var samplers = new JointSampler?[joints.Length];
            var tracks = TrackKeysOf(clip.Animation);
            if (choice.Joints is not { } baseJoints)
            {
                for (var i = 0; i < joints.Length; i++)
                {
                    samplers[i] = new JointSampler(joints[i], clip.Animation);
                }

                return new BaseClip(samplers, tracks, clip.IsPose ? 0f : clip.Duration);
            }

            // another rig: bones and tracks by name
            var byName = new Dictionary<string, GltfNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var joint in baseJoints)
            {
                if (joint.Name is { } name)
                {
                    byName.TryAdd(name, joint);
                }
            }

            for (var i = 0; i < joints.Length; i++)
            {
                if (joints[i].Name is { } name && byName.TryGetValue(name, out var joint))
                {
                    samplers[i] = new JointSampler(joint, clip.Animation);
                }
            }

            var ownTracks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < owner._trackNames.Length; i++)
            {
                if (owner._trackNames[i].Length > 0)
                {
                    ownTracks.TryAdd(owner._trackNames[i], i);
                }
            }

            var names = choice.TrackNames ?? [];
            var mapped = new Dictionary<int, (float Time, float Value)[]>();
            foreach (var (index, keys) in tracks)
            {
                if (index < names.Length && ownTracks.TryGetValue(names[index], out var own))
                {
                    mapped[own] = keys;
                }
            }

            return new BaseClip(samplers, mapped, clip.IsPose ? 0f : clip.Duration);
        }
    }
}
