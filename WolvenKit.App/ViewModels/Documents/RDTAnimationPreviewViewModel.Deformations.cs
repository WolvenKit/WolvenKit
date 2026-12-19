using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using animAnimGraph = WolvenKit.RED4.Types.animAnimGraph;
using animAnimNode_Base = WolvenKit.RED4.Types.animAnimNode_Base;
using animAnimNode_OnePoseInput = WolvenKit.RED4.Types.animAnimNode_OnePoseInput;
using animAnimNode_Output = WolvenKit.RED4.Types.animAnimNode_Output;
using animAnimNode_StackTransformsExtender = WolvenKit.RED4.Types.animAnimNode_StackTransformsExtender;
using animPoseLink = WolvenKit.RED4.Types.animPoseLink;
using animAnimNode_OrientConstraint = WolvenKit.RED4.Types.animAnimNode_OrientConstraint;
using animAnimNode_PointConstraint = WolvenKit.RED4.Types.animAnimNode_PointConstraint;
using animAnimNode_SetBoneTransform = WolvenKit.RED4.Types.animAnimNode_SetBoneTransform;
using animAnimNode_TranslationLimit = WolvenKit.RED4.Types.animAnimNode_TranslationLimit;
using animAnimNode_TwistConstraint = WolvenKit.RED4.Types.animAnimNode_TwistConstraint;
using NMatrix = System.Numerics.Matrix4x4;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;
using QsTransform = WolvenKit.RED4.Types.QsTransform;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// The deformation graph: how the game moves the muscle, roll and corrective bones from the animated skeleton (the
/// entity's "deformations" component, &lt;rig&gt;_deformations.animgraph next to &lt;rig&gt;_deformations.rig).
/// </summary>
public partial class RDTAnimationPreviewViewModel
{
    private DeformationGraph? _deformationGraph;
    private string? _deformationGraphPath;

    /// <summary>
    /// The deformation graph beside the rig's deformation rig (for the player rigs woman_base's / man_base's, which
    /// player_wa_tpp.ent uses too); read once per path. Null without one.
    /// </summary>
    private DeformationGraph? LoadDeformationGraph(DeformationRig rig)
    {
        // a picked deformation rig's own graph first
        var candidates = new List<string>();
        if (_deformationRigPicked)
        {
            candidates.Add(Path.ChangeExtension(DeformationRigPath.Trim(), ".animgraph"));
        }

        foreach (var (folder, rigName, subfolders) in DeformationSources())
        {
            if (!folder.Equals(PlayerRigs, StringComparison.OrdinalIgnoreCase))
            {
                candidates.AddRange(subfolders.Select(subfolder =>
                    Path.Combine(folder, subfolder, rigName + "_deformations.animgraph")));
            }
        }

        foreach (var path in candidates)
        {
            if (path == _deformationGraphPath)
            {
                return _deformationGraph;
            }

            try
            {
                if (Parent.GetFileFromDepotPathOrCache(path)?.RootChunk is not animAnimGraph graph)
                {
                    continue;
                }

                _deformationGraphPath = path;
                _deformationGraph = DeformationGraph.Read(graph, rig.Parents.Keys.Concat(rig.Parents.Values));
                return _deformationGraph;
            }
            catch (Exception ex)
            {
                _loggerService.Error(ex);
            }
        }

        return null;
    }

    /// <summary>
    /// A deformation graph's nodes in the order the game runs them, and the transforms it adds to the skeleton.
    /// The graph is one chain of nodes (each one's input is the pose the one before made), from the output back.
    /// </summary>
    internal sealed class DeformationGraph
    {
        /// <summary>The nodes, first to last.</summary>
        public List<animAnimNode_Base> Nodes { get; } = [];

        /// <summary>
        /// The transforms the graph adds (StackTransformsExtender: aim, start / end and other helper points that the
        /// rig does not have), with their parent and their pose relative to it.
        /// </summary>
        public List<(string Name, string Parent, QsTransform Local)> AddedTransforms { get; } = [];

        /// <summary>Added transforms whose parent is neither a rig bone nor added before them.</summary>
        public List<string> UnresolvedParents { get; } = [];

        /// <summary>Whether the chain ended at a node without an input pose before the start of the graph.</summary>
        public bool IsComplete { get; private set; }

        public string Summary
        {
            get
            {
                var counts = Nodes
                    .GroupBy(n => n.GetType().Name.Replace("animAnimNode_", ""))
                    .OrderByDescending(g => g.Count())
                    .Select(g => $"{g.Key} {g.Count()}")
                    .ToList();
                var summary = $"Deformation graph: {Nodes.Count} nodes, {AddedTransforms.Count} added transforms";
                if (UnresolvedParents.Count > 0)
                {
                    summary += $", {UnresolvedParents.Count} without a known parent";
                }

                summary = IsComplete ? summary : summary + " · the chain of nodes breaks off";
                return summary + "\n  " + string.Join(", ", counts.Take(10)) + (counts.Count > 10 ? ", ..." : "");
            }
        }

        /// <summary>
        /// The node's input pose: most nodes have it from animAnimNode_OnePoseInput, the end nodes of segments
        /// (SkipPerformanceModeEnd, LODEnd, ...) declare their own inputLink. In a vehicle's graph: a switch's first
        /// input (the vehicle not destroyed), a float track modifier's pose input; the chain ends where the animation
        /// comes in (its slots, an additive blend).
        /// </summary>
        private static animAnimNode_Base? InputOf(animAnimNode_Base node) => node switch
        {
            WolvenKit.RED4.Types.animAnimNode_MixerSlot or WolvenKit.RED4.Types.animAnimNode_GraphSlot or
                WolvenKit.RED4.Types.animAnimNode_BlendAdditive => null,
            animAnimNode_OnePoseInput withInput => withInput.InputLink?.Node?.Chunk,
            WolvenKit.RED4.Types.animAnimNode_Switch choice => choice.InputNodes?.FirstOrDefault()?.Node?.Chunk,
            WolvenKit.RED4.Types.animAnimNode_FloatTrackModifier modifier => modifier.PoseInputNode?.Node?.Chunk,
            _ => (node.GetType().GetProperty("InputLink")?.GetValue(node) as animPoseLink)?.Node?.Chunk,
        };

        public static DeformationGraph Read(animAnimGraph graph, IEnumerable<string> rigBones)
        {
            var result = new DeformationGraph();
            var root = graph.RootNode?.Chunk;
            var output = root?.Nodes.Select(h => h?.Chunk).OfType<animAnimNode_Output>().FirstOrDefault();

            // from the output back to the first node: each node's input pose
            var seen = new HashSet<animAnimNode_Base>(ReferenceEqualityComparer.Instance);
            var node = output?.Node?.Node?.Chunk;
            while (node is not null && seen.Add(node))
            {
                result.Nodes.Add(node);
                node = InputOf(node);
            }

            // the first node is the reference pose; the chain breaking off before it would leave nodes out
            result.IsComplete = result.Nodes.Count > 0 &&
                                result.Nodes[^1].GetType().Name == "animAnimNode_ReferencePoseTerminator";

            result.Nodes.Reverse();
            if (output is not null)
            {
                result.Nodes.Add(output);
            }

            var known = new HashSet<string>(rigBones, StringComparer.OrdinalIgnoreCase);
            foreach (var extender in result.Nodes.OfType<animAnimNode_StackTransformsExtender>())
            {
                foreach (var info in extender.TransformInfos)
                {
                    var name = info.Name.GetResolvedText() ?? "";
                    var parent = info.ParentName.GetResolvedText() ?? "";
                    if (!known.Contains(parent))
                    {
                        result.UnresolvedParents.Add(name);
                    }

                    known.Add(name);
                    result.AddedTransforms.Add((name, parent, info.ReferenceTransformLs));
                }
            }

            return result;
        }
    }
}

public partial class RDTAnimationPreviewViewModel
{
    /// <summary>
    /// Runs the deformation graph on the skeleton: the deformation rig's bones and the graph's added transforms,
    /// placed from the animated joints, then moved by the graph's nodes in order, in model space (the graph works
    /// between PoseLsToMs and PoseMsToLs). A node sets the transforms it names; their children do not follow, the
    /// graph sets them itself where they should. Evaluated so far: StackTransformsExtender, TwistConstraint,
    /// OrientConstraint, PointConstraint, SetBoneTransform, TranslationLimit, AimConstraint and its _ObjectUp /
    /// _ObjectRotationUp, SimpleSpline, SimpleBounce. The others are skipped. A vehicle's graph runs on it too (see
    /// RigGraph).
    /// </summary>
    private sealed class DeformationEvaluator
    {
        private readonly List<string> _names = [];
        private readonly List<int> _parents = [];
        private readonly List<NMatrix> _locals = [];
        private readonly List<int> _animJoints = [];
        private readonly Dictionary<string, int> _index = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<animAnimNode_Base> _nodes;
        private readonly int[] _rigOrder;
        private readonly Dictionary<animAnimNode_TwistConstraint, float> _referenceTwist = new(ReferenceEqualityComparer.Instance);
        private NMatrix[] _model = [];
        private bool _isReference;

        /// <summary>The float tracks the graph makes itself (TransformToTrack), for the nodes after it.</summary>
        private readonly Dictionary<string, float> _tracks = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The bones and added transforms, by name.</summary>
        public IReadOnlyDictionary<string, int> Index => _index;

        public HashSet<string> SkippedNodeTypes { get; } = [];

        private DeformationEvaluator(DeformationGraph graph, DeformationRig rig, IReadOnlyDictionary<string, int> joints)
        {
            _nodes = graph.Nodes;

            // the rig's bones, parents before children
            var depth = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int Depth(string name)
            {
                if (depth.TryGetValue(name, out var d))
                {
                    return d;
                }

                depth[name] = 0; // a loop stops here
                d = rig.Parents.TryGetValue(name, out var parent) && rig.Locals.ContainsKey(parent) ? Depth(parent) + 1 : 0;
                depth[name] = d;
                return d;
            }

            foreach (var name in rig.Locals.Keys.OrderBy(Depth))
            {
                Add(name, -1, rig.Locals[name].Scaled, joints.TryGetValue(name, out var joint) ? joint : -1);
            }

            for (var i = 0; i < _names.Count; i++)
            {
                if (rig.Parents.TryGetValue(_names[i], out var parent) && _index.TryGetValue(parent, out var p))
                {
                    _parents[i] = p;
                }
            }

            _rigOrder = Enumerable.Range(0, _names.Count).ToArray();

            // the graph's added transforms, placed when their extender runs
            foreach (var (name, parent, local) in graph.AddedTransforms)
            {
                if (!_index.ContainsKey(name))
                {
                    Add(name, _index.TryGetValue(parent, out var p) ? p : -1, LocalTransforms(local).Scaled, -1);
                }
            }
        }

        private void Add(string name, int parent, NMatrix local, int animJoint)
        {
            _index[name] = _names.Count;
            _names.Add(name);
            _parents.Add(parent);
            _locals.Add(local);
            _animJoints.Add(animJoint);
        }

        /// <summary>The evaluator, with the graph's reference values (twist angles) from the rest pose.</summary>
        public static DeformationEvaluator Create(DeformationGraph graph, DeformationRig rig,
            IReadOnlyDictionary<string, int> joints, NMatrix[] restWorld)
        {
            var evaluator = new DeformationEvaluator(graph, rig, joints);
            evaluator._isReference = true;
            evaluator.Evaluate(restWorld);
            evaluator._isReference = false;
            return evaluator;
        }

        /// <summary>The model space transforms of all bones and added transforms for the animated joints' pose.</summary>
        public NMatrix[] Evaluate(NMatrix[] animWorld)
        {
            if (_model.Length != _names.Count)
            {
                _model = new NMatrix[_names.Count];
            }

            for (var i = 0; i < _names.Count; i++)
            {
                _model[i] = NMatrix.Identity;
            }

            foreach (var i in _rigOrder)
            {
                var joint = _animJoints[i];
                _model[i] = joint >= 0 && joint < animWorld.Length
                    ? animWorld[joint]
                    : _locals[i] * (_parents[i] >= 0 ? _model[_parents[i]] : NMatrix.Identity);
            }

            _tracks.Clear();
            foreach (var node in _nodes)
            {
                Apply(node);
            }

            return _model;
        }

        private int Find(WolvenKit.RED4.Types.animTransformIndex? transform) =>
            transform?.Name.GetResolvedText() is { } name && _index.TryGetValue(name, out var i) ? i : -1;

        private void Apply(animAnimNode_Base node)
        {
            switch (node)
            {
                case animAnimNode_StackTransformsExtender extender:
                    foreach (var info in extender.TransformInfos)
                    {
                        if (info.Name.GetResolvedText() is { } name && _index.TryGetValue(name, out var i) && i >= _rigOrder.Length)
                        {
                            _model[i] = _locals[i] * (_parents[i] >= 0 ? _model[_parents[i]] : NMatrix.Identity);
                        }
                    }

                    break;

                case animAnimNode_PointConstraint point:
                    ApplyPoint(point);
                    break;

                case animAnimNode_OrientConstraint orient:
                    ApplyOrient(orient);
                    break;

                case animAnimNode_SetBoneTransform set:
                    ApplySetBoneTransform(set);
                    break;

                case animAnimNode_TranslationLimit limit:
                    ApplyTranslationLimit(limit);
                    break;

                case animAnimNode_TwistConstraint twist:
                    ApplyTwist(twist);
                    break;

                case WolvenKit.RED4.Types.animAnimNode_AimConstraint_ObjectUp aim:
                {
                    // the up axis toward the up transform's position
                    var up = Find(aim.UpTransform);
                    var target = Find(aim.TransformIndex);
                    if (up >= 0 && target >= 0)
                    {
                        ApplyAim(target, Find(aim.TargetTransform), _model[up].Translation - _model[target].Translation,
                            aim.ForwardAxisLS, aim.UpAxisLS, aim.Weight);
                    }

                    break;
                }

                case WolvenKit.RED4.Types.animAnimNode_AimConstraint_ObjectRotationUp aim:
                {
                    // the up axis along a vector of the up transform's rotation
                    var up = Find(aim.UpTransform);
                    if (up >= 0)
                    {
                        ApplyAim(Find(aim.TransformIndex), Find(aim.TargetTransform),
                            NVector3.TransformNormal(ToPreview(aim.UpTransformVector), _model[up]),
                            aim.ForwardAxisLS, aim.UpAxisLS, aim.Weight);
                    }

                    break;
                }

                case WolvenKit.RED4.Types.animAnimNode_AimConstraint aim:
                    ApplyAim(aim);
                    break;

                case WolvenKit.RED4.Types.animAnimNode_DirectConnConstraint direct:
                    ApplyDirectConn(direct);
                    break;

                case WolvenKit.RED4.Types.animAnimNode_TransformToTrack toTrack:
                    if (toTrack.FloatTrackIndex.Name.GetResolvedText() is { } trackName && Find(toTrack.TransformIndex) is var fromIndex and >= 0)
                    {
                        _tracks[trackName] = ChannelOf(fromIndex, toTrack.Channel) * (float)toTrack.MulFactor;
                    }

                    break;

                case WolvenKit.RED4.Types.animAnimNode_FloatTrackDirectConnConstraint fromTrack:
                    // only a track the graph made itself; the others come from the game
                    if (fromTrack.FloatTrackIndex.Name.GetResolvedText() is { } track && _tracks.TryGetValue(track, out var value) &&
                        Find(fromTrack.TransformIndex) is var to and >= 0 && fromTrack.Weight > 0f)
                    {
                        SetChannels(to, _parents[to],
                            [((WolvenKit.RED4.Types.Enums.animTransformChannel)fromTrack.Channel, (float)fromTrack.MulFactor)], value);
                    }

                    break;

                case WolvenKit.RED4.Types.animAnimNode_SimpleSpline spline:
                    ApplySpline(spline);
                    break;

                case WolvenKit.RED4.Types.animAnimNode_SimpleBounce bounce:
                    ApplyBounce(bounce);
                    break;

                // bookkeeping: pose spaces, segments, the reference pose and the stack's bounds change nothing here
                case WolvenKit.RED4.Types.animAnimNode_PoseLsToMs:
                case WolvenKit.RED4.Types.animAnimNode_PoseMsToLs:
                case WolvenKit.RED4.Types.animAnimNode_ReferencePoseTerminator:
                case WolvenKit.RED4.Types.animAnimNode_SharedMetaPose:
                case WolvenKit.RED4.Types.animAnimNode_ConditionalSegmentBegin:
                case WolvenKit.RED4.Types.animAnimNode_ConditionalSegmentEnd:
                case WolvenKit.RED4.Types.animAnimNode_SkipPerformanceModeBegin:
                case WolvenKit.RED4.Types.animAnimNode_SkipPerformanceModeEnd:
                case WolvenKit.RED4.Types.animAnimNode_StackTransformsShrinker:
                case WolvenKit.RED4.Types.animAnimNode_StackTracksExtender:
                case WolvenKit.RED4.Types.animAnimNode_StackTracksShrinker:
                case animAnimNode_Output:
                    break;

                // a vehicle graph's nodes driven by the game (suspension, steering, throttle, wheel spin: float tracks
                // the preview does not have), and the animation they start from
                case WolvenKit.RED4.Types.animAnimNode_SuspensionLimit:
                case WolvenKit.RED4.Types.animAnimNode_MathExpressionPose:
                case WolvenKit.RED4.Types.animAnimNode_FloatTrackModifier:
                case WolvenKit.RED4.Types.animAnimNode_BlendAdditive:
                case WolvenKit.RED4.Types.animAnimNode_Switch:
                case WolvenKit.RED4.Types.animAnimNode_LODBegin:
                case WolvenKit.RED4.Types.animAnimNode_LODEnd:
                case WolvenKit.RED4.Types.animAnimNode_MixerSlot:
                case WolvenKit.RED4.Types.animAnimNode_GraphSlot:
                case WolvenKit.RED4.Types.animAnimNode_SharedMetaPoseAdditive:
                    break;

                default:
                    SkippedNodeTypes.Add(node.GetType().Name.Replace("animAnimNode_", ""));
                    break;
            }
        }

        private void ApplyPoint(animAnimNode_PointConstraint node)
        {
            var target = Find(node.TransformIndex);
            if (target < 0)
            {
                return;
            }

            var sum = NVector3.Zero;
            var total = 0f;
            foreach (var handle in node.InputTransforms)
            {
                if (handle?.Chunk is not { } weighted ||
                    weighted.Channel?.Chunk is not WolvenKit.RED4.Types.animAnimNodeSourceChannel_TransformVector channel)
                {
                    continue;
                }

                var source = Find(channel.TransformIndex);
                if (source >= 0)
                {
                    float w = weighted.Weight;
                    sum += _model[source].Translation * w;
                    total += w;
                }
            }

            if (total <= 0f)
            {
                return;
            }

            var m = _model[target];
            m.Translation = NVector3.Lerp(m.Translation, sum / total, Math.Clamp((float)node.Weight, 0f, 1f));
            _model[target] = m;
        }

        private void ApplyOrient(animAnimNode_OrientConstraint node)
        {
            var target = Find(node.TransformIndex);
            if (target < 0)
            {
                return;
            }

            var sum = new NQuaternion(0, 0, 0, 0);
            NQuaternion? first = null;
            var total = 0f;
            foreach (var handle in node.InputTransforms)
            {
                if (handle?.Chunk is not { } weighted ||
                    weighted.Channel?.Chunk is not WolvenKit.RED4.Types.animAnimNodeSourceChannel_TransformQuat channel)
                {
                    continue;
                }

                var source = Find(channel.TransformIndex);
                if (source >= 0)
                {
                    var q = RotationOf(_model[source]);
                    first ??= q;
                    if (NQuaternion.Dot(first.Value, q) < 0f)
                    {
                        q = NQuaternion.Negate(q);
                    }

                    float w = weighted.Weight;
                    sum += new NQuaternion(q.X * w, q.Y * w, q.Z * w, q.W * w);
                    total += w;
                }
            }

            if (total <= 0f || sum.LengthSquared() < 1e-12f)
            {
                return;
            }

            NMatrix.Decompose(_model[target], out var scale, out var rotation, out var translation);
            var result = NQuaternion.Slerp(rotation, NQuaternion.Normalize(sum), Math.Clamp((float)node.Weight, 0f, 1f));
            _model[target] = Compose(scale, result, translation);
        }

        private void ApplySetBoneTransform(animAnimNode_SetBoneTransform node)
        {
            foreach (var entry in node.Entries)
            {
                var target = Find(entry.TransformToChange);
                var source = Find(entry.SourceBone);
                var space = Find(entry.OffsetSpaceBone);
                var from = space >= 0 ? space : source;
                if (target < 0 || from < 0)
                {
                    continue;
                }

                // the offset is relative to the offset space bone (here always the source bone)
                var set = LocalTransforms(entry.Offset).Scaled * _model[from];
                switch ((WolvenKit.RED4.Types.Enums.animSetBoneTransformEntry_SetMethod)entry.SetMethod)
                {
                    case WolvenKit.RED4.Types.Enums.animSetBoneTransformEntry_SetMethod.RotationOnly:
                    {
                        NMatrix.Decompose(_model[target], out var scale, out _, out var translation);
                        _model[target] = Compose(scale, RotationOf(set), translation);
                        break;
                    }

                    case WolvenKit.RED4.Types.Enums.animSetBoneTransformEntry_SetMethod.TranslationOnly:
                    {
                        var m = _model[target];
                        m.Translation = set.Translation;
                        _model[target] = m;
                        break;
                    }

                    default:
                        _model[target] = set;
                        break;
                }
            }
        }

        /// <summary>
        /// Turns the transform (where it is) so that its forward axis points at the target and its up axis is as
        /// close as it can be to the up direction; the axes are in its own space, as the game gives them.
        /// </summary>
        private void ApplyAim(int transform, int target, NVector3 upDirection,
            WolvenKit.RED4.Types.Vector3 forwardAxis, WolvenKit.RED4.Types.Vector3 upAxis, float weight)
        {
            if (target >= 0)
            {
                ApplyAim(transform, _model[target].Translation, upDirection, forwardAxis, upAxis, weight);
            }
        }

        /// <summary>
        /// The plain aim constraint (a vehicle's swingarm at its wheel): toward its targets' weighted position (or its
        /// target transform), the up axis toward the up channel's transform.
        /// </summary>
        private void ApplyAim(WolvenKit.RED4.Types.animAnimNode_AimConstraint node)
        {
            var transform = Find(node.TransformIndex);
            if (transform < 0)
            {
                return;
            }

            var sum = NVector3.Zero;
            var total = 0f;
            foreach (var handle in node.TargetTransforms)
            {
                if (handle?.Chunk is { Channel.Chunk: WolvenKit.RED4.Types.animAnimNodeSourceChannel_TransformVector channel } weighted &&
                    Find(channel.TransformIndex) is var source and >= 0)
                {
                    float w = weighted.Weight;
                    sum += _model[source].Translation * w;
                    total += w;
                }
            }

            NVector3 targetPosition;
            if (total > 0f)
            {
                targetPosition = sum / total;
            }
            else if (Find(node.TargetTransform) is var single and >= 0)
            {
                targetPosition = _model[single].Translation;
            }
            else
            {
                return;
            }

            var upDirection = node.UpTransform?.Chunk is WolvenKit.RED4.Types.animAnimNodeSourceChannel_TransformVector upChannel &&
                              Find(upChannel.TransformIndex) is var up and >= 0
                ? _model[up].Translation - _model[transform].Translation
                : NVector3.UnitY;
            ApplyAim(transform, targetPosition, upDirection, node.ForwardAxisLS, node.UpAxisLS, node.Weight);
        }

        private void ApplyAim(int transform, NVector3 targetPosition, NVector3 upDirection,
            WolvenKit.RED4.Types.Vector3 forwardAxis, WolvenKit.RED4.Types.Vector3 upAxis, float weight)
        {
            if (transform < 0)
            {
                return;
            }

            NMatrix.Decompose(_model[transform], out var scale, out var rotation, out var position);
            var forward = targetPosition - position;
            var localForward = ToPreview(forwardAxis);
            if (forward.LengthSquared() < 1e-12f || localForward.LengthSquared() < 1e-12f)
            {
                return;
            }

            forward = NVector3.Normalize(forward);
            localForward = NVector3.Normalize(localForward);
            var up = upDirection - (forward * NVector3.Dot(upDirection, forward));
            var localUp = ToPreview(upAxis);
            localUp -= localForward * NVector3.Dot(localUp, localForward);
            if (up.LengthSquared() < 1e-12f || localUp.LengthSquared() < 1e-12f)
            {
                return;
            }

            up = NVector3.Normalize(up);
            localUp = NVector3.Normalize(localUp);

            // the rotation that takes the local axes (forward, up, side) to the world ones: local^T * world
            var local = Basis(localForward, localUp, NVector3.Cross(localForward, localUp));
            var world = Basis(forward, up, NVector3.Cross(forward, up));
            var aimed = NQuaternion.Normalize(NQuaternion.CreateFromRotationMatrix(NMatrix.Transpose(local) * world));
            _model[transform] = Compose(scale, NQuaternion.Slerp(rotation, aimed, Math.Clamp(weight, 0f, 1f)), position);
        }

        private static NMatrix Basis(NVector3 x, NVector3 y, NVector3 z) => new(
            x.X, x.Y, x.Z, 0,
            y.X, y.Y, y.Z, 0,
            z.X, z.Y, z.Z, 0,
            0, 0, 0, 1);

        /// <summary>
        /// Puts the transform on the curve from start to end bent toward the middle point (a quadratic Bezier, the
        /// middle its control point: at the rest pose the constrained bones lie on it) at the default progress.
        /// </summary>
        private void ApplySpline(WolvenKit.RED4.Types.animAnimNode_SimpleSpline node)
        {
            var target = Find(node.ConstrainedTransform);
            var start = Find(node.StartTransform);
            var middle = Find(node.MiddleTransform);
            var end = Find(node.EndTransform);
            if (target < 0 || start < 0 || middle < 0 || end < 0)
            {
                return;
            }

            float t = node.DefaultProgress;
            var u = 1f - t;
            var m = _model[target];
            m.Translation = (_model[start].Translation * (u * u)) + (_model[middle].Translation * (2f * u * t)) +
                            (_model[end].Translation * (t * t));
            _model[target] = m;
        }

        /// <summary>
        /// SimpleBounce, as the Cyberpunk Blender add-on evaluates it (animation/domain/animgraph/simple_bounce.py):
        /// the driver is the end transform's position along the start transform's X axis (divided by its X scale);
        /// past the dead zone (delay) it is scaled by the multiplier (negativeMultiplier on the negative side),
        /// quadratically within smoothStep, then offset added. Each output channel of the target, in its parent
        /// transform's space, is set to that value times the channel's multiplier: the muscles squash and bulge
        /// with the distance across a bend. Track outputs feed nodes this graph does not have; they are skipped.
        /// </summary>
        private void ApplyBounce(WolvenKit.RED4.Types.animAnimNode_SimpleBounce node)
        {
            var start = Find(node.StartTransform);
            var end = Find(node.EndTransform);
            if (start < 0 || end < 0)
            {
                return;
            }

            NMatrix.Decompose(_model[start], out var startScale, out var startRotation, out var startPosition);
            var along = NVector3.Transform(_model[end].Translation - startPosition, NQuaternion.Conjugate(startRotation));
            var driver = Math.Abs(startScale.X) > 1e-15f ? along.X / startScale.X : along.X;

            var multiplier = (float)node.Multiplier;
            if (driver < 0f)
            {
                driver = -driver;
                multiplier = node.NegativeMultiplier;
            }

            var value = 0f;
            float delay = node.Delay, smooth = node.SmoothStep;
            if (driver > delay)
            {
                var past = driver - delay;
                value = smooth != 0f && Math.Abs(past) < smooth ? past * past / smooth * multiplier : past * multiplier;
            }

            value += node.Offset;

            foreach (var output in node.TransformOutputs)
            {
                var target = Find(output.TargetTransform);
                if (target < 0)
                {
                    continue;
                }

                var parent = Find(output.ParentTransform);
                if (parent < 0)
                {
                    parent = _parents[target];
                }

                // older nodes have one channel on the output itself
                var channels = (bool)node.AreChannelsResaved
                    ? output.ChannelEntries.Select(e => ((WolvenKit.RED4.Types.Enums.animTransformChannel)e.TransformChannel, (float)e.Multiplier)).ToList()
                    : [((WolvenKit.RED4.Types.Enums.animTransformChannel)output.TargetTransformChannel, (float)output.Multiplier)];
                SetChannels(target, parent, channels, value);
            }
        }

        /// <summary>Sets channels of the transform's pose relative to the parent (in the game's axes and degrees).</summary>
        /// <summary>
        /// Copies the chosen channels of the source's local transform to the target's (a car's brake caliper and
        /// swingarm take their wheel's height).
        /// </summary>
        private void ApplyDirectConn(WolvenKit.RED4.Types.animAnimNode_DirectConnConstraint node)
        {
            var target = Find(node.TransformIndex);
            var source = Find(node.SourceTransformIndex);
            if (source < 0 && node.SourceTransform?.Chunk is WolvenKit.RED4.Types.animAnimNodeSourceChannel_TransformQsTransform channel)
            {
                source = Find(channel.TransformIndex);
            }

            if (target < 0 || source < 0 || node.Weight <= 0f)
            {
                return;
            }

            var copied = new List<WolvenKit.RED4.Types.Enums.animTransformChannel>();
            void Copy(bool on, WolvenKit.RED4.Types.Enums.animTransformChannel channel)
            {
                if (on)
                {
                    copied.Add(channel);
                }
            }

            Copy(node.PosX, WolvenKit.RED4.Types.Enums.animTransformChannel.PosX);
            Copy(node.PosY, WolvenKit.RED4.Types.Enums.animTransformChannel.PosY);
            Copy(node.PosZ, WolvenKit.RED4.Types.Enums.animTransformChannel.PosZ);
            Copy(node.RotX, WolvenKit.RED4.Types.Enums.animTransformChannel.RotX);
            Copy(node.RotY, WolvenKit.RED4.Types.Enums.animTransformChannel.RotY);
            Copy(node.RotZ, WolvenKit.RED4.Types.Enums.animTransformChannel.RotZ);
            Copy(node.ScaleX, WolvenKit.RED4.Types.Enums.animTransformChannel.ScaleX);
            Copy(node.ScaleY, WolvenKit.RED4.Types.Enums.animTransformChannel.ScaleY);
            Copy(node.ScaleZ, WolvenKit.RED4.Types.Enums.animTransformChannel.ScaleZ);

            // read all first: the source may be the target's parent
            var values = copied.Select(c => ChannelOf(source, c)).ToList();
            for (var i = 0; i < copied.Count; i++)
            {
                SetChannels(target, _parents[target], [(copied[i], 1f)], values[i]);
            }
        }

        /// <summary>A channel of the transform's local transform, in the game's axes (rotations as Euler degrees).</summary>
        private float ChannelOf(int transform, WolvenKit.RED4.Types.Enums.animTransformChannel channel)
        {
            var parent = _parents[transform];
            var parentModel = parent >= 0 ? _model[parent] : NMatrix.Identity;
            if (!NMatrix.Invert(parentModel, out var parentInverse))
            {
                return 0f;
            }

            NMatrix.Decompose(_model[transform] * parentInverse, out var scale, out var rotation, out var translation);
            switch (channel)
            {
                case WolvenKit.RED4.Types.Enums.animTransformChannel.PosX: return translation.X;
                case WolvenKit.RED4.Types.Enums.animTransformChannel.PosY: return -translation.Z;
                case WolvenKit.RED4.Types.Enums.animTransformChannel.PosZ: return translation.Y;
                case WolvenKit.RED4.Types.Enums.animTransformChannel.ScaleX: return scale.X;
                case WolvenKit.RED4.Types.Enums.animTransformChannel.ScaleY: return scale.Z;
                case WolvenKit.RED4.Types.Enums.animTransformChannel.ScaleZ: return scale.Y;
                default:
                {
                    var (pitch, roll, yaw) = EulerOf(new NQuaternion(rotation.X, -rotation.Z, rotation.Y, rotation.W));
                    return channel == WolvenKit.RED4.Types.Enums.animTransformChannel.RotX ? pitch
                        : channel == WolvenKit.RED4.Types.Enums.animTransformChannel.RotY ? roll
                        : yaw;
                }
            }
        }

        private void SetChannels(int target, int parent, List<(WolvenKit.RED4.Types.Enums.animTransformChannel Channel, float Multiplier)> channels,
            float value)
        {
            var parentModel = parent >= 0 ? _model[parent] : NMatrix.Identity;
            if (!NMatrix.Invert(parentModel, out var parentInverse))
            {
                return;
            }

            NMatrix.Decompose(_model[target] * parentInverse, out var scale, out var rotation, out var translation);

            // to the game's axes: preview (x, y, z) is the game's (x, -z, y)
            var gameTranslation = new NVector3(translation.X, -translation.Z, translation.Y);
            var gameScale = new NVector3(scale.X, scale.Z, scale.Y);
            var gameRotation = new NQuaternion(rotation.X, -rotation.Z, rotation.Y, rotation.W);
            (float Pitch, float Roll, float Yaw)? euler = null;

            foreach (var (channel, multiplier) in channels)
            {
                var v = multiplier * value;
                switch (channel)
                {
                    case WolvenKit.RED4.Types.Enums.animTransformChannel.PosX: gameTranslation.X = v; break;
                    case WolvenKit.RED4.Types.Enums.animTransformChannel.PosY: gameTranslation.Y = v; break;
                    case WolvenKit.RED4.Types.Enums.animTransformChannel.PosZ: gameTranslation.Z = v; break;
                    case WolvenKit.RED4.Types.Enums.animTransformChannel.ScaleX: gameScale.X = v; break;
                    case WolvenKit.RED4.Types.Enums.animTransformChannel.ScaleY: gameScale.Y = v; break;
                    case WolvenKit.RED4.Types.Enums.animTransformChannel.ScaleZ: gameScale.Z = v; break;
                    default:
                    {
                        // RotX / RotY / RotZ: pitch / roll / yaw
                        var e = euler ?? EulerOf(gameRotation);
                        if (channel == WolvenKit.RED4.Types.Enums.animTransformChannel.RotX)
                        {
                            euler = (v, e.Roll, e.Yaw);
                        }
                        else if (channel == WolvenKit.RED4.Types.Enums.animTransformChannel.RotY)
                        {
                            euler = (e.Pitch, v, e.Yaw);
                        }
                        else
                        {
                            euler = (e.Pitch, e.Roll, v);
                        }

                        break;
                    }
                }
            }

            if (euler is { } angles)
            {
                gameRotation = QuaternionOf(angles.Pitch, angles.Roll, angles.Yaw);
            }

            var local = Compose(new NVector3(gameScale.X, gameScale.Z, gameScale.Y),
                NQuaternion.Normalize(new NQuaternion(gameRotation.X, gameRotation.Z, -gameRotation.Y, gameRotation.W)),
                new NVector3(gameTranslation.X, gameTranslation.Z, -gameTranslation.Y));
            _model[target] = local * parentModel;
        }

        /// <summary>The game's Euler angles of a rotation (degrees: pitch around X, roll around Y, yaw around Z).</summary>
        private static (float Pitch, float Roll, float Yaw) EulerOf(NQuaternion q)
        {
            float x = q.X, y = q.Y, z = q.Z, w = q.W;
            var unit = (w * w) + (x * x) + (y * y) + (z * z);
            if (unit <= 1e-30f)
            {
                return (0f, 0f, 0f);
            }

            var test = (w * x) + (y * z);
            const float gimbal = 0.001f;
            if (test > (0.5f - gimbal) * unit)
            {
                return (90f, 0f, Degrees(2f * MathF.Atan2(y, w)));
            }

            if (test < (-0.5f + gimbal) * unit)
            {
                return (-90f, 0f, Degrees(-2f * MathF.Atan2(y, w)));
            }

            return (Degrees(MathF.Asin(2f * test / unit)),
                Degrees(MathF.Atan2(2f * ((w * y) - (x * z)), unit - (2f * ((y * y) + (x * x))))),
                Degrees(MathF.Atan2(2f * ((w * z) - (x * y)), unit - (2f * ((z * z) + (x * x))))));
        }

        /// <summary>The rotation Yaw(Z) * Pitch(X) * Roll(Y) of the game's Euler angles in degrees (x, y, z, w).</summary>
        private static NQuaternion QuaternionOf(float pitch, float roll, float yaw)
        {
            float hp = Radians(pitch) * 0.5f, hr = Radians(roll) * 0.5f, hy = Radians(yaw) * 0.5f;
            float sp = MathF.Sin(hp), cp = MathF.Cos(hp), sr = MathF.Sin(hr), cr = MathF.Cos(hr), sy = MathF.Sin(hy), cy = MathF.Cos(hy);
            return new NQuaternion(
                (cy * sp * cr) - (sy * cp * sr),
                (cy * cp * sr) + (sy * sp * cr),
                (sy * cp * cr) + (cy * sp * sr),
                (cy * cp * cr) - (sy * sp * sr));
        }

        private static float Degrees(float radians) => radians * (180f / MathF.PI);

        private static float Radians(float degrees) => degrees * (MathF.PI / 180f);

        /// <summary>A vector of the graph in the preview's axes: the game's (x, y, z) is the preview's (x, z, -y).</summary>
        private static NVector3 ToPreview(WolvenKit.RED4.Types.Vector3 v) => new(v.X, v.Z, -v.Y);

        private void ApplyTranslationLimit(animAnimNode_TranslationLimit node)
        {
            var target = Find(node.ConstrainedTransform);
            if (target < 0)
            {
                return;
            }

            var parent = Find(node.ParentTransform);
            if (parent < 0)
            {
                parent = _parents[target];
            }

            var parentModel = parent >= 0 ? _model[parent] : NMatrix.Identity;
            if (!NMatrix.Invert(parentModel, out var parentInverse))
            {
                return;
            }

            // the limits are in the game's axes: X, Y, Z = the preview's X, -Z, Y
            var local = _model[target] * parentInverse;
            var t = local.Translation;
            var x = Clamp(t.X, node.LimitOnXAxis);
            var y = Clamp(-t.Z, node.LimitOnYAxis);
            var z = Clamp(t.Y, node.LimitOnZAxis);
            local.Translation = new NVector3(x, z, -y);
            _model[target] = local * parentModel;
        }

        private static float Clamp(float value, WolvenKit.RED4.Types.animFloatClamp clamp)
        {
            float min = clamp.Min, max = clamp.Max;
            if ((bool)clamp.UseMin && value < min)
            {
                value = min;
            }

            if ((bool)clamp.UseMax && value > max)
            {
                value = max;
            }

            return value;
        }

        /// <summary>
        /// The twist of B relative to A around A's front axis (its change from the rest pose), passed on, scaled, to
        /// each output transform around its own twist axis.
        /// </summary>
        private void ApplyTwist(animAnimNode_TwistConstraint node)
        {
            var a = Find(node.TransformA);
            var b = Find(node.TransformB);
            if (a < 0 || b < 0 || !NMatrix.Invert(_model[a], out var aInverse))
            {
                return;
            }

            var relative = RotationOf(_model[b] * aInverse);
            var axis = AxisOf(node.FrontAxis);
            var along = NVector3.Dot(new NVector3(relative.X, relative.Y, relative.Z), axis);
            var angle = WrapAngle(2f * MathF.Atan2(along, relative.W));
            if (_isReference)
            {
                _referenceTwist[node] = angle;
                return;
            }

            angle = WrapAngle(angle - _referenceTwist.GetValueOrDefault(node));
            foreach (var output in node.Outputs)
            {
                var target = Find(output.TwistedTransform);
                if (target < 0)
                {
                    continue;
                }

                var amount = angle * (angle >= 0f ? (float)output.PositiveScale : (float)output.NegativeScale);
                _model[target] = NMatrix.CreateFromAxisAngle(AxisOf(output.TwistAxis), amount) * _model[target];
            }
        }

        private static float WrapAngle(float angle)
        {
            while (angle > MathF.PI)
            {
                angle -= 2f * MathF.PI;
            }

            while (angle < -MathF.PI)
            {
                angle += 2f * MathF.PI;
            }

            return angle;
        }

        /// <summary>A graph axis in the preview's axes (the game's Y is the preview's -Z, its Z the preview's Y).</summary>
        private static NVector3 AxisOf(WolvenKit.RED4.Types.Enums.animAxis axis) => axis switch
        {
            WolvenKit.RED4.Types.Enums.animAxis.X => NVector3.UnitX,
            WolvenKit.RED4.Types.Enums.animAxis.Y => -NVector3.UnitZ,
            WolvenKit.RED4.Types.Enums.animAxis.Z => NVector3.UnitY,
            WolvenKit.RED4.Types.Enums.animAxis.NegativeX => -NVector3.UnitX,
            WolvenKit.RED4.Types.Enums.animAxis.NegativeY => NVector3.UnitZ,
            WolvenKit.RED4.Types.Enums.animAxis.NegativeZ => -NVector3.UnitY,
            _ => NVector3.UnitX,
        };

        private static NQuaternion RotationOf(NMatrix m) =>
            NMatrix.Decompose(m, out _, out var rotation, out _) ? NQuaternion.Normalize(rotation) : NQuaternion.Identity;

        private static NMatrix Compose(NVector3 scale, NQuaternion rotation, NVector3 translation) =>
            NMatrix.CreateScale(scale) * NMatrix.CreateFromQuaternion(rotation) * NMatrix.CreateTranslation(translation);
    }
}
