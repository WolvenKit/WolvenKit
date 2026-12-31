using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using NMatrix = System.Numerics.Matrix4x4;
using Types = WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// A vehicle's own animation graph (rig\&lt;rig&gt;.animgraph beside its rig): after the animation it runs constraints
/// on the rig's bones, e.g. a motorbike's swingarm (axle_back) aimed at its rear wheel, the front fork's spring turned
/// with the suspension, a car's brake calipers and swingarms at their wheel's height. Those constraints run on the animated skeleton like the deformation graph's; the nodes driven by
/// the game (suspension, steering, throttle, wheel spin) are left out.
/// </summary>
public partial class RDTAnimationPreviewViewModel
{
    private DeformationEvaluator? _rigGraph;

    /// <summary>The rig has a graph with constraints the preview runs.</summary>
    [ObservableProperty] private bool _hasRigGraph;

    [ObservableProperty] private bool _showRigGraph = true;

    /// <summary>The graph and what of it runs, as the option's tooltip.</summary>
    [ObservableProperty] private string? _rigGraphDetails;

    partial void OnShowRigGraphChanged(bool value) => UpdatePose();

    private static readonly HashSet<Type> s_rigGraphConstraints = new()
    {
        typeof(Types.animAnimNode_AimConstraint),
        typeof(Types.animAnimNode_AimConstraint_ObjectUp),
        typeof(Types.animAnimNode_AimConstraint_ObjectRotationUp),
        typeof(Types.animAnimNode_OrientConstraint),
        typeof(Types.animAnimNode_PointConstraint),
        typeof(Types.animAnimNode_TwistConstraint),
        typeof(Types.animAnimNode_SetBoneTransform),
        typeof(Types.animAnimNode_TranslationLimit),
        typeof(Types.animAnimNode_DirectConnConstraint),
    };

    /// <summary>A vehicle rig's graph, once the skeleton is set up; none for other rigs.</summary>
    private void LoadRigGraph(string? rigPath)
    {
        _rigGraph = null;
        HasRigGraph = false;
        RigGraphDetails = null;
        if (!IsVehicleRig(rigPath) || _joints.Length == 0)
        {
            return;
        }

        // rig\<rig>.animgraph (v_sportbike1_yaiba_kusanagi), rig\<rig>_anim_graph.animgraph (thorton_galena)
        var stem = Path.Combine(Path.GetDirectoryName(rigPath!) ?? "", Path.GetFileNameWithoutExtension(rigPath!));
        try
        {
            Types.animAnimGraph? graph = null;
            var graphPath = "";
            foreach (var candidate in new[] { stem + ".animgraph", stem + "_anim_graph.animgraph" })
            {
                if (Parent.GetFileFromDepotPathOrCache(candidate)?.RootChunk is Types.animAnimGraph found)
                {
                    (graph, graphPath) = (found, candidate);
                    break;
                }
            }

            if (graph is null)
            {
                return;
            }

            var names = _joints.Select(j => j.Name ?? "").ToArray();
            var read = DeformationGraph.Read(graph, names);
            // the constraints, and the float track ones fed by a track the graph makes itself (TransformToTrack)
            var madeTracks = read.Nodes.OfType<Types.animAnimNode_TransformToTrack>()
                .Select(n => n.FloatTrackIndex.Name.GetResolvedText())
                .OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var constraints = read.Nodes
                .Where(n => s_rigGraphConstraints.Contains(n.GetType()) ||
                            (n is Types.animAnimNode_FloatTrackDirectConnConstraint fromTrack &&
                             madeTracks.Contains(fromTrack.FloatTrackIndex.Name.GetResolvedText() ?? "")))
                .ToList();
            if (constraints.Count == 0)
            {
                return;
            }

            // the rig's own bones, as the graph's skeleton
            var parents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var locals = new Dictionary<string, (NMatrix Unscaled, NMatrix Scaled)>(StringComparer.OrdinalIgnoreCase);
            var joints = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < _joints.Length; i++)
            {
                if (names[i].Length == 0 || !joints.TryAdd(names[i], i))
                {
                    continue;
                }

                locals[names[i]] = (_joints[i].LocalMatrix, _joints[i].LocalMatrix);
                if (_parents[i] >= 0 && names[_parents[i]].Length > 0)
                {
                    parents[names[i]] = names[_parents[i]];
                }
            }

            _rigGraph = DeformationEvaluator.Create(read, new DeformationRig(parents, locals), joints,
                _joints.Select(j => j.WorldMatrix).ToArray());
            HasRigGraph = true;
            RigGraphDetails = $"Run the constraints of the vehicle's animation graph ({Path.GetFileName(graphPath)}) " +
                              $"after the animation: {string.Join(", ", constraints.Select(Describe))}. " +
                              "Suspension, steering, throttle and wheel spin come from the game and are left out.";
        }
        catch (Exception ex)
        {
            _rigGraph = null;
            HasRigGraph = false;
            _loggerService.Error(ex);
        }

        static string Describe(Types.animAnimNode_Base node)
        {
            var kind = node.GetType().Name.Replace("animAnimNode_", "");
            var bone = node.GetType().GetProperty("TransformIndex")?.GetValue(node) as Types.animTransformIndex;
            return bone?.Name.GetResolvedText() is { } name ? $"{kind} {name}" : kind;
        }
    }

    /// <summary>The graph's constraints on the animated skeleton (the bones they set move; their children do not).</summary>
    private void ApplyRigGraph(NMatrix[] world)
    {
        if (_rigGraph is null || !ShowRigGraph)
        {
            return;
        }

        try
        {
            var model = _rigGraph.Evaluate(world);
            for (var i = 0; i < _joints.Length; i++)
            {
                if (_joints[i].Name is { } name && _rigGraph.Index.TryGetValue(name, out var k) && k < model.Length)
                {
                    world[i] = model[k];
                }
            }
        }
        catch (Exception ex)
        {
            // once: without the graph from here on
            _rigGraph = null;
            HasRigGraph = false;
            _loggerService.Error(ex);
        }
    }
}
