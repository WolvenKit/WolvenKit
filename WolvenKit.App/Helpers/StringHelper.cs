using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using DynamicData;
using WolvenKit.App.Helpers.StringHelpers;
using WolvenKit.App.Services;
using WolvenKit.App.ViewModels.GraphEditor.Nodes.Quest.Internal;
using WolvenKit.Common.Services;
using WolvenKit.RED4.Types;
using static WolvenKit.RED4.Types.Enums;

namespace WolvenKit.App.Helpers;

public abstract partial class StringHelper
{
    public static string Stringify(Vector4 vec, bool defaultIsOne = false)
    {
        var val = defaultIsOne ? 1 : 0;
        if (EqualsFloat(vec.X, val) && EqualsFloat(vec.Y, val) && EqualsFloat(vec.Z, val) && EqualsFloat(vec.W, 1))
        {
            return "";
        }

        return $"{vec.X}, {vec.Y}, {vec.Z}, {vec.W}";
    }


    private static string Stringify(Quaternion quat, bool defaultIsOne = false)
    {
        var val = defaultIsOne ? 1 : 0;
        if (EqualsFloat(quat.I, val) && EqualsFloat(quat.J, val) && EqualsFloat(quat.K, val) && EqualsFloat(quat.R, 1))
        {
            return "";
        }

        return $"{quat.I}, {quat.J}, {quat.K}, {quat.R}";
    }

    public static string Stringify(ICollection<TweakDBID> tweakDbIdCollection)
    {
        if (tweakDbIdCollection.Count == 0)
        {
            return "";
        }

        return $"[ {Stringify(tweakDbIdCollection.ToList().Select(t => t.GetResolvedText() ?? "").ToArray())} ]";
    }

    public static string Stringify(entHardTransformBinding hardTransformBinding)
    {
        var ret = $"{hardTransformBinding.SlotName}".Replace("None", "");
        if (ret == "")
        {
            ret = $"{hardTransformBinding.BindName}".Replace("None", "");
        }

        return ret;
    }

    public static string Stringify(ICollection<CName> cNameCollection)
    {
        if (cNameCollection.Count == 0)
        {
            return "";
        }

        return $"[ {Stringify(cNameCollection.ToList().Select(t => t.GetResolvedText() ?? "").ToArray())} ]";
    }

    public static string Stringify(string[] stringCollection)
    {
        stringCollection = stringCollection.Where(item => item != "").ToArray();
        if (stringCollection.Length == 0)
        {
            return "";
        }

        return $"[{string.Join(", ", stringCollection)}]";
    }

    public static string Stringify(CArray<CResourceAsyncReference<animAnimSet>> animSets, bool getFilenameOnly = false)
    {
        if (animSets.Count == 0)
        {
            return "";
        }

        var paths = animSets
            .Select(animRef => animRef.DepotPath.GetResolvedText() ?? "")
            .Where(text => text != "")
            .Select(text => !getFilenameOnly ? text : text.Split('\\').LastOrDefault() ?? text)
            .ToList();
        return $"[ {string.Join(", ", paths)} ]";
    }

    public static string? Stringify(IRedArray<IRedHandle<gameJournalFolderEntry>> journalEntries)
    {
        StringBuilder sb = new();
        foreach (var gameJournalFolderEntry in journalEntries)
        {
            if (sb.Length > 0)
            {
                sb.Append(", ");
            }

            sb.Append(StringifyOrNull(((gameJournalFolderEntry?)gameJournalFolderEntry.GetValue())?.Id) ?? "-");
        }

        return $"[{sb}]";
    }

    public static string? Stringify(IRedArray<IRedHandle<workAnimClip>> workAnims)
    {
        StringBuilder sb = new();
        foreach (var workAnimClip in workAnims.Select(w => w.GetValue()).OfType<workAnimClip>())
        {
            if (sb.Length > 0)
            {
                sb.Append(", ");
            }

            sb.Append(StringifyOrNull(workAnimClip.AnimName) ?? "-");
        }

        return $"[{sb}]";
    }

    public static string? StringifyOrNull(workIEntry iEntry)
    {
        return iEntry switch
        {
            workAnimClip workEntry => StringifyOrNull(workEntry.AnimName),
            workEntryAnim entryAnim => StringifyOrNull(entryAnim.AnimName),
            workExitAnim exitAnim => StringifyOrNull(exitAnim.AnimName),
            workFastExit fastExit => StringifyOrNull(fastExit.AnimName),
            workReactionSequence reactionSequence => StringifyOrNull(reactionSequence.EmotionalExpression) ??
                                                     StringifyOrNull(reactionSequence.IdleAnim),
            workIContainerEntry containerEntry => StringifyOrNull(containerEntry.IdleAnim),
            workLookAtDrivenTurn lookAtDrivenTurn => StringifyOrNull(lookAtDrivenTurn.TurnAnimName),
            workPauseClip pauseClip => $"Pause, min: {pauseClip.TimeMin}, max: {pauseClip.TimeMax}",
            workTagNode tagNode => StringifyOrNull(tagNode.Tag),
            _ => null
        };
    }

    public static string? Stringify(IRedArray<IRedHandle<workIEntry>> workEntries)
    {
        return Stringify(workEntries.Select(w => w.GetValue()).OfType<workIEntry>()
            .Select(wE => StringifyOrNull(wE) ?? "-").ToList(), false, true);
    }

    public static string? Stringify(CArray<CHandle<workIEntry>> workEntries)
    {
        return Stringify(workEntries.Select(w => w.GetValue()).OfType<workIEntry>()
            .Select(wE => StringifyOrNull(wE) ?? "-").ToList(), false, true);
    }

    public static string? Stringify(IRedArray<gameJournalFolderEntry> gameJournalFolderEntries)
    {
        StringBuilder sb = new();
        foreach (var gameJournalFolderEntry in gameJournalFolderEntries)
        {
            if (sb.Length > 0)
            {
                sb.Append(", ");
            }

            sb.Append(StringifyOrNull(gameJournalFolderEntry.Id) ?? "-");
        }

        return $"[{sb}]";
    }

    public static string? Stringify(IRedArray<IRedHandle<graphGraphNodeDefinition>> gameJournalFolderEntries)
    {
        StringBuilder sb = new();
        foreach (var gameJournalFolderEntry in gameJournalFolderEntries)
        {
            if (sb.Length > 0)
            {
                sb.Append(", ");
            }

            sb.Append($"[{((graphGraphNodeDefinition?)gameJournalFolderEntry.GetValue())?.Sockets.Count ?? 0}]");
        }

        return $"[{sb}]";
    }

    public static string Stringify(CArray<scnOutputSocket> scnOutputAry)
    {
        if (scnOutputAry.Count == 0)
        {
            return "";
        }

        var nodeIds = scnOutputAry.Select(scnOutput => Stringify(
                scnOutput.Destinations.Select(dest => dest.NodeId.Id.ToString())
                    .Where(s => s != "").ToArray()
            )
        ).ToArray();
        return Stringify(nodeIds);
    }

    public static string Stringify(scnIKEventData ikEvent, scnSceneResource scene)
    {
        var scnData = Stringify(ikEvent.Basic, scene);
        if (ikEvent.ChainName.GetResolvedText() is string chainName && chainName != "")
        {
            return $"Chain {chainName} ({scnData})";
        }

        return scnData;
    }
    public static string Stringify(scnAnimTargetBasicData animEvtData, scnSceneResource scene)
    {
        var performerName = SceneEditingHelper.GetPerformerNameById(animEvtData.PerformerId.Id, scene)
                            ?? $"{animEvtData.PerformerId.Id}";
        if (!animEvtData.IsStart)
        {
            return $"{performerName} stop";
        }

        var targetName = SceneEditingHelper.GetPerformerNameById(animEvtData.TargetPerformerId.Id, scene);
        var targetType = (scnLookAtTargetType)animEvtData.TargetType;
        if (targetName is null && targetType == scnLookAtTargetType.Prop)
        {
            targetName = SceneEditingHelper.GetPropNameById(animEvtData.TargetPropId.Id, scene);
        }

        if (targetName is null && targetType == scnLookAtTargetType.Actor)
        {
            targetName = SceneEditingHelper.GetActorNameById(animEvtData.TargetActorId.Id, scene);
        }

        if (targetName is null &&
            (animEvtData.StaticTarget.X != 0 || animEvtData.StaticTarget.Y != 0 || animEvtData.StaticTarget.Z != 0))
        {
            targetName = $"Position ({Stringify(animEvtData.StaticTarget)})";
        }

        targetName ??= "None";
        return $"{performerName} => {targetName}";
    }


    public static string Stringify(CColor color)
    {
        var ret = $"R: {color.Red}, G: {color.Green}, B: {color.Blue}";
        return color.Alpha == 255 ? ret : $"{ret}, A: {color.Alpha}";
    }


    public static string Stringify(ResourcePath? depotPath, bool getFilenameOnly = false) =>
        StringifyOrNull(depotPath, getFilenameOnly) ?? "";

    public static string? StringifyOrNull(ResourcePath? depotPath, bool getFilenameOnly = false)
    {
        if (depotPath?.GetResolvedText() is not string path || path == "")
        {
            return null;
        }

        if (getFilenameOnly)
        {
            return path.Split("\\").LastOrDefault() ?? path;
        }

        return path;
    }

    public static string? StringifyOrNull(CName cname)
    {
        if (cname.GetResolvedText() is not string value || string.IsNullOrWhiteSpace(value) || value == "None")
        {
            return null;
        }

        return value;
    }

    public static string? StringifyOrNull(CString? str)
    {
        if (str?.ToString() is not string path || path == "" || path == "None")
        {
            return null;
        }

        return path;
    }

    public static string Stringify(WorldTransform bind) =>
        $"Pos: (X: {(float)bind.Position.X:G9}, Y: {(float)bind.Position.Y:G9}, Z: {(float)bind.Position.Z:G9}), Orientation: ({bind.Orientation})";

    public static string Stringify(WorldPosition position) => $"{(float)position.X:G9}, {(float)position.Y:G9}, {(float)position.Z:G9}";

    public static string Stringify(worldNode? worldNode, bool asValue = false) => StringHelperWorldNode.Stringify(worldNode, asValue);

    public static string Stringify(animAnimNode_Base node, bool asValue = false) => StringHelperAnimNode.Stringify(node, asValue);
    public static string Stringify(redTagList tagList) => Stringify(tagList.Tags);

    /// <summary>
    /// Regular expression to match archiveXL wildcards in appearance names, such as *{variant}
    /// Matches everything preceded by *{ followed by }$
    /// </summary>
    [GeneratedRegex(@"(?<=\*\{).*(?=\}$)")]
    private static partial Regex s_archiveXLPropertyRegex();

    public static string StringifyMeshAppearance(CResourceAsyncReference<CMesh> mesh, CName? meshAppearance)
    {
        var ret = Stringify(mesh.DepotPath);
        if (meshAppearance?.GetResolvedText() is not string s || s == "" || s == "default")
        {
            return ret;
        }

        // The whole appearance name is an ArchiveXL dynamic variant
        if (s_archiveXLPropertyRegex().Match(s) is { Success: true } m)
        {
            return ret + " {" + m.Groups[0].Value + "}";
        }

        // The appearance name contains dynamic variants
        if (s.StartsWith('*'))
        {
            s = s.Replace("*", "");
        }

        return $"{ret} [ {s} ]";
    }

    public static string? GetNodeName(CWeakHandle<animAnimNode_Base> linkNode) => StringHelperAnimNode.GetNodeName(linkNode);


    // rotation, scale, translation
    public static string Stringify(QsTransform qsTransform)
    {
        var rotation = Stringify(qsTransform.Rotation);
        var scale = Stringify(qsTransform.Scale, true);
        var translation = Stringify(qsTransform.Translation, true);

        List<string> values = [];

        if (rotation != "")
        {
            values.Add($"rot({rotation})");
        }

        if (scale != "")
        {
            values.Add($"scale({scale})");
        }

        if (translation != "")
        {
            values.Add($"translation({translation})");
        }

        return string.Join(", ", values);
    }

    private static bool EqualsFloat(float a, float b) => Math.Abs(a - b) < float.Epsilon;

    public static string StringifyRedType(IRedType? redType)
    {
        if (redType is null)
        {
            return "";
        }

        // Get the method that matches the IRedType parameter
        if (typeof(StringHelper).GetMethod("Stringify", [redType.GetType()]) is not MethodInfo methodInfo)
        {
            return "";
        }

        return (string?)methodInfo.Invoke(null, [redType]) ?? "";
    }

    public static string? Stringify(inkanimInterpolator item)
    {
        List<string> values = [$"{item.InterpolationMode}"];


        if (item.Duration > 0.0)
        {
            values.Add($"duration: {item.Duration}");
        }

        if (item.StartDelay > 0.0)
        {
            values.Add($"delay: {item.StartDelay}");
        }

        if (item.IsAdditive)
        {
            values.Add("additive");
        }

        if (item.UseRelativeDuration)
        {
            values.Add("relative");
        }

        if (values.Count == 0)
        {
            return null;
        }

        return string.Join(", ", values);
    }

    public static string Stringify(Vector2 vector) => $"[{vector.X}, {vector.Y}]";

    public static string Stringify(HDRColor color) =>
        $"R: {color.Red}, G: {color.Green}, B: {color.Blue}, A: {color.Alpha}";

    public static string Stringify(inkMargin margin) =>
        $"top: {margin.Top}, right: {margin.Right}, bottom: {margin.Bottom}, left: {margin.Left}";

    public static string? Stringify(inkanimDefinition animDef)
    {
        if (animDef.Events.Count > 0 && animDef.Interpolators.Count == 0)
        {
            return $"[{animDef.Events.Count}]";
        }

        if (animDef.Interpolators.Count > 0 && animDef.Events.Count == 0)
        {
            return $"[{animDef.Interpolators.Count}]";
        }

        return $"Events:[{animDef.Events.Count}] Interpolators[{animDef.Interpolators.Count}]";
    }

    public static string Stringify(Vector3 v3) => $"{v3.X}, {v3.Y}, {v3.Z}";

    public static string Stringify(Quaternion q) => $"{q.I}, {q.J}, {q.K}, {q.R}";

    public static string Stringify(NodeRef nodeRef) => nodeRef.GetResolvedText() ?? "";

    public static string Stringify(TweakDBID tweakDbId) => tweakDbId.GetResolvedText() ?? "";
    public static string Stringify(CName cname) => cname.GetResolvedText() ?? "";

    public static string Stringify(gameEntitySpawnerSlotData slotData, bool asValue = false)
    {
        var tweakDbIdString = Stringify(slotData.SpawnableObject);
        var slotName = Stringify(slotData.SlotName);

        if (tweakDbIdString == "" && !asValue)
        {
            return slotName;
        }

        if (slotName == "" || asValue)
        {
            return tweakDbIdString;
        }

        return $"{slotName} => {tweakDbIdString}";
    }

    private static string Stringify(CString? str, string defaultValue)
    {
        if (str?.ToString() is not string s || s == "" || s == "None")
        {
            return defaultValue;
        }

        return s;
    }

    public static string Stringify(IList<string> list, bool useTab = false, bool appendBrackets = false)
    {
        if (list.Count == 0)
        {
            return "";
        }

        var ret = "";
        if (list.Count == 1)
        {
            ret = list.FirstOrDefault() ?? "list[0]";
        }
        else
        {
            var indent = useTab ? "\n\t" : ", ";
            ret = $"{indent}{string.Join(indent, list)}";
        }

        if (!appendBrackets)
        {
            return ret;
        }

        return $"[{ret}]";
    }


    public static string? StringifyChunkMask(CUInt64 chunkMask)
    {
        if (chunkMask == 0)
        {
            return "(hidden)";
        }

        if (chunkMask == 18446744073709551615)
        {
            return "";
        }

        var bits = Convert.ToString((uint)chunkMask, 2).PadLeft(64, '0');
        var reversed = bits.Reverse().ToArray();
        var result = new string(reversed).TrimEnd('0');
        return result.Length > 0 ? result : "0";
    }

    /// <summary>
    /// Appends a value to a string. If the string is empty, the new string will be returned instead.
    /// </summary>
    /// <param name="originalString"></param>
    /// <param name="secondString"></param>
    /// <param name="spacer"></param>
    public static string? AppendToString(string? originalString, string? secondString, char spacer = ' ')
    {
        if (string.IsNullOrEmpty(originalString))
        {
            return secondString;
        }

        return originalString + spacer + secondString;
    }

    public static string Truncate(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
        {
            return text;
        }

        return text.Substring(0, maxLength) + "...";
    }

    public static bool IsNoneOrEmpty(string text) => string.IsNullOrEmpty(text) || text == "None";

    public static string GetEntityShortName(gameEntityReference entityRef)
    {
        var fullEntityName = QuestConditionHelper.ParseGameEntityReference(entityRef);
        if (fullEntityName == "-")
        {
            return "";
        }

        return fullEntityName.Split("/")[^1];
    }

    public static string FormatCharacterWorkspotCondition(questCharacterWorkspot_ConditionType workspot)
    {
        var subject = workspot.IsPlayer ? "Player" : QuestConditionHelper.ParseGameEntityReference(workspot.PuppetRef);
        var spotRef = workspot.SpotRef.GetResolvedText();

        if (string.IsNullOrEmpty(workspot.AnimationName) || workspot.AnimationName == "None")
        {
            return $"{subject} at {spotRef}";
        }

        var waitText = workspot.WaitForAnimEnd ? " (wait for end)" : "";
        return $"{subject} at {spotRef} with animation: {workspot.AnimationName}{waitText}";
    }

    public static string? Stringify(communityCommunityEntryPhaseSpotsData entryPhaseSpot) =>
        Stringify(entryPhaseSpot.EntryPhaseName);

    public static string Stringify(CArray<communityCommunityEntryPhaseTimePeriodData> phaseSpotsAry)
    {
        var paths = phaseSpotsAry
            .Select(timeData => Stringify(timeData.PeriodName))
            .Where(text => text != "")
            .ToList();

        return "[" + paths.Aggregate((a, b) => $"{a}, {b}") + "]";
    }

    public static string? Stringify(questObjectDistance questDistance)
    {
        var entity = "";
        var noderef2 = "";
        if (questDistance.EntityRef.Chunk is { } entityRef)
        {
            entity = QuestConditionHelper.FormatUniversalRef(entityRef);
        }

        if (questDistance.NodeRef2.Reference.GetRedHash() is var hash && hash != 0)
        {
            noderef2 = StringifyNodeRefHash(hash) ?? "";
        }

        if (string.IsNullOrEmpty(entity) && string.IsNullOrEmpty(noderef2))
        {
            return null;
        }

        if (string.IsNullOrEmpty(entity))
        {
            return noderef2;
        }

        if (string.IsNullOrEmpty(noderef2))
        {
            return entity;
        }

        return $"{entity} <-> {noderef2}";
    }

    public static string? StringifyNodeRefHash(ulong hash) => hash != 0 ? ((NodeRef)hash).ToString() : hash.ToString();

    public static string Stringify(CBool cBool, bool asNumber = false)
    {
        if (cBool)
        {
            return asNumber ? "1" : "True";
        }

        return asNumber ? "0" : "False";
    }

    public static string Stringify(CArray<questVariantState> variantStates)
    {
        if (variantStates.Count == 0)
        {
            return "";
        }

        var ret = $"{string.Join(", ", variantStates
            .Where(v => !string.IsNullOrEmpty(v.Name.GetResolvedText()))
            .Select(v => $"{v.Name.GetResolvedText()}: {Stringify(v.Show, true)}"))}";

        return ret;
    }

    public static string Stringify(scnAnimationRid animRid)
    {
        if (animRid.Animation.Chunk is animAnimation anim && anim.Name.GetResolvedText() is string name &&
            name != string.Empty)
        {
            return name;
        }

        return "";
    }

    public static string Stringify(CArray<scnAnimationRid> anims)
    {
        if (anims.Count == 0)
        {
            return "";
        }

        var ret = $"{string.Join(", ", anims.Select(Stringify).Where(v => !string.IsNullOrEmpty(v)))}";

        return ret;
    }
}
