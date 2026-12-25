using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using SharpGLTF.Schema2;
using WolvenKit.App.Helpers;
using WolvenKit.Common.Model.Database;
using ArchiveManagerScope = WolvenKit.Common.ArchiveManagerScope;
using WolvenKit.RED4.Archive.Buffer;
using WolvenKit.RED4.Types;
using Matrix = System.Numerics.Matrix4x4;

namespace WolvenKit.App.ViewModels.Documents;

public partial class RDTAnimationPreviewViewModel
{
    // Use names only to shortlist sectors. An entity is accepted only by its global ID.
    private Dictionary<uint, string> SceneEntities(scnSceneResource scene, string path)
    {
        var result = new Dictionary<uint, string>();
        var relevant = (scene.SceneGraph.Chunk?.Graph.Select(h => h.Chunk) ?? []).OfType<scnSectionNode>()
            .SelectMany(n => n.Events.Select(h => h.Chunk))
            .Select(e => e switch
            {
                scneventsAttachPropToPerformer hand => (uint)hand.PropId.Id,
                scneventsAttachPropToWorld world => (uint)world.PropId.Id,
                scnPlaySkAnimEvent play when ((uint)play.Performer.Id & 255) == 2 =>
                    scnSceneResource.CalculatePropIdFromPerformerId(play.Performer.Id),
                _ => uint.MaxValue
            }).ToHashSet();
        var refs = scene.Props.Where(p => relevant.Contains(p.PropId.Id)).Select(p => (Id: (uint)p.PropId.Id,
                Alias: p.FindEntityInNodeParams.NodeRef.GetResolvedText()))
            .Where(p => p.Alias?.StartsWith('#') == true).ToArray();
        if (refs.Length == 0) return result;

        var prefix = Path.GetFileNameWithoutExtension(path).Split('_')[0];
        var words = refs.SelectMany(p => p.Alias!.TrimStart('#').Split('_'))
            .Where(w => w.Length >= 4).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (EntityIndex() is not { } entities) return result;

        // Bound both the SQL IN list and sector reads when a generic template has many users.
        var seeds = entities.Select(e => (e.Value, Score: e.Key.Split('_').Distinct().Count(words.Contains),
                Quest: prefix.Length >= 4 && e.Key.StartsWith(prefix + "_", StringComparison.OrdinalIgnoreCase)))
            .Where(e => e.Score >= 2 || e.Quest)
            .OrderByDescending(e => e.Score).ThenByDescending(e => e.Quest).Take(32);
        var hashes = seeds.Select(e => (ulong)(ResourcePath)e.Value).Distinct().ToArray();
        if (hashes.Length == 0 || _disposed) return result;
        using var db = new RedDBContext();
        if (!File.Exists(db.DbPath) || db.Files == null) return result;

        // One reverse dependency query. Prefer sectors referencing multiple candidate templates.
        var candidates = db.Set<RedFileUse>().Where(u => Enumerable.Contains(EF.Constant(hashes), u.Hash))
            .GroupBy(u => u.RedFileId).Select(g => new { Id = g.Key, Count = g.Count() })
            .Join(db.Files, g => g.Id, f => f.Id, (g, f) => new { f.Id, f.Hash, g.Count })
            .OrderByDescending(g => g.Count).ThenBy(g => g.Id).ToList()
            .Select(g => _archiveManager.Lookup(g.Hash, ArchiveManagerScope.Everywhere))
            .Where(file => file.HasValue).Select(file => file.Value.FileName)
            .Where(name => name.EndsWith(".streamingsector", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(12);

        foreach (var sectorPath in candidates)
        {
            if (_disposed || result.Count == refs.Length) break;
            try
            {
                if (Parent.GetFileFromDepotPath(sectorPath)?.RootChunk is not worldStreamingSector sector ||
                    sector.NodeData.Data is not worldNodeDataBuffer data) continue;
                foreach (var (id, alias) in refs)
                {
                    if (result.ContainsKey(id)) continue;
                    var matches = sector.NodeRefs.Where(n => n.GetResolvedText()?.EndsWith("/" + alias,
                        StringComparison.Ordinal) == true).Distinct().Take(2).ToArray();
                    if (matches.Length != 1) continue;
                    var instance = data.FirstOrDefault(d => (ulong)d.GlobalNodeId.Hash == (ulong)matches[0]);
                    if (instance == null || (ulong)instance.NodeIdx >= (ulong)sector.Nodes.Count ||
                        sector.Nodes[(int)(ulong)instance.NodeIdx].Chunk is not worldEntityNode node ||
                        node.EntityTemplate.DepotPath.GetResolvedText() is not { Length: > 0 } file) continue;
                    var look = node.AppearanceName.GetResolvedText();
                    result[id] = look is null or "" or "default" or "None" ? file : $"{file}#{look}";
                }
            }
            catch (Exception ex)
            {
                _loggerService.Warning($"Animation preview: cannot read {sectorPath}: {ex.Message}");
            }
        }
        return result;
    }

    // Only co-timed prop performers share the preview clock. Sample absolute base transforms,
    // including while the actor has let go. The prop is not parented to a hand.
    private Dictionary<(int Section, uint Id, string Clip, double Start), AnimationPropMotion> SceneMotions(
        scnSceneResource scene, HashSet<string> clips)
    {
        var result = new Dictionary<(int, uint, string, double), AnimationPropMotion>();
        var models = new Dictionary<string, ModelRoot?>();
        var sections = (scene.SceneGraph.Chunk?.Graph.Select(h => h.Chunk) ?? []).OfType<scnSectionNode>().ToArray();
        var holders = sections.SelectMany(s => s.Events.Select(e => e.Chunk))
            .OfType<scneventsAttachPropToPerformer>()
            .Select(e => ((uint)e.PropId.Id, (uint)e.PerformerId.Id)).ToHashSet();
        var sectionNumber = 0;
        foreach (var section in sections)
        {
            sectionNumber++;
            var plays = section.Events.Select(h => h.Chunk).OfType<scnPlaySkAnimEvent>().ToArray();
            foreach (var prop in plays.Where(p => ((uint)p.Performer.Id & 255) == 2))
            {
                var id = scnSceneResource.CalculatePropIdFromPerformerId(prop.Performer.Id);
                var definition = scene.Props.FirstOrDefault(p => (uint)p.PropId.Id == id);
                if (definition == null) continue;
                var names = prop.AnimName.Chunk?.Unk1.Select(n => n.GetResolvedText()).OfType<string>().ToArray() ?? [];
                foreach (var actor in plays.Where(p => ((uint)p.Performer.Id & 255) == 1 &&
                    p.StartTime == prop.StartTime && p.Duration == prop.Duration))
                foreach (var clip in actor.AnimName.Chunk?.Unk1.Select(n => n.GetResolvedText()).OfType<string>().Where(clips.Contains) ?? [])
                foreach (var set in definition.CinematicAnimSets)
                {
                    var sets = scene.ResouresReferences.CinematicAnimSets;
                    if ((uint)set.Id >= sets.Count || _disposed) continue;
                    var path = sets[(int)(uint)set.Id].AsyncAnimSet.DepotPath.GetResolvedText();
                    if (path == null) continue;
                    if (!models.TryGetValue(path, out var model))
                    {
                        models[path] = model = DecodeSceneProp(path);
                    }
                    if (model?.LogicalAnimations.FirstOrDefault(a => names.Contains(a.Name)) is not { } animation ||
                        model.LogicalNodes.FirstOrDefault(n => n.Name == "base") is not { } node) continue;
                    var a = actor.AnimData.Basic;
                    var b = prop.AnimData.Basic;
                    var actorFront = (float)a.ClipFront;
                    var actorStretch = (float)a.Stretch;
                    var propFront = (float)b.ClipFront;
                    var propStretch = (float)b.Stretch;
                    var start = (double)(uint)actor.StartTime;
                    float TimeOf(double time) => (float)AnimationPropTrack.SynchronizedTime(time,
                        actorFront, actorStretch, propFront, propStretch, animation.Duration);

                    // Extracted root motion is relative to the scene start. For hand-held props
                    // with a stationary base, the holder already supplies that movement.
                    bool Translates(Node target) => animation.Channels.Any(c => c.TargetNode == target &&
                        c.TargetNodePath == PropertyPath.translation &&
                        c.GetTranslationSampler().GetLinearKeys().Any(k => k.Value.LengthSquared() > 1e-8f));
                    var root = node.VisualParent;
                    var attached = AnimationPropMotion.UseHolder(Translates(node), root != null && Translates(root),
                        holders.Contains((id, (uint)actor.Performer.Id)));
                    Matrix Sample(Node part, float time)
                    {
                        var world = part.GetWorldMatrix(animation, time);
                        return attached && root != null
                            ? AnimationPropMotion.RelativeToHolder(world, root.GetWorldMatrix(animation, time), root.WorldMatrix)
                            : world;
                    }
                    var bones = new Dictionary<string, Func<double, Matrix>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var part in model.LogicalNodes)
                    {
                        if (part.Name is not { Length: > 0 } name) continue;
                        var delta = AnimationPropTrack.FromRest(part.WorldMatrix,
                            time => Sample(part, TimeOf(time)));
                        if (delta != null) bones.TryAdd(name, delta);
                    }
                    if (bones.ContainsKey("base"))
                        result[(sectionNumber, id, clip, start)] = new(bones, attached, Matrix.Identity);
                }
            }
        }
        return result;
    }

    private ModelRoot? DecodeSceneProp(string path)
    {
        try
        {
            var file = Parent.GetFileFromDepotPath(path);
            if (file?.RootChunk is not animAnimSet anims) return null;
            var rig = Parent.GetFileFromDepotPath(anims.Rig.DepotPath);
            if (rig?.RootChunk is not animRig) return null;
            var model = ModelRoot.CreateModel();
            return _modTools.GetAnimation(file, rig, path, ref model, true, true, true, _quietLogger) ? model : null;
        }
        catch (Exception ex)
        {
            _loggerService.Warning($"Animation preview: cannot decode prop {path}: {ex.Message}");
            return null;
        }
    }
}
