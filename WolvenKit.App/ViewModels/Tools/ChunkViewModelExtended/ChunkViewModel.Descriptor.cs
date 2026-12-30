using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using WolvenKit.App.Helpers;
using WolvenKit.App.Models;
using WolvenKit.App.ViewModels.GraphEditor.Nodes.Quest.Internal;
using WolvenKit.Core.Extensions;
using WolvenKit.RED4.Archive.Buffer;
using WolvenKit.RED4.Types;
using WolvenKit.RED4.Types.Pools;
using static WolvenKit.RED4.Types.RedReflection;
using V2310 =  WolvenKit.RED4.Types.Legacy.V2310;

// ReSharper disable once CheckNamespace
namespace WolvenKit.App.ViewModels.Shell;

public partial class ChunkViewModel
{
    private bool CalculateDescriptorFromData()
    {
        switch (Data)
        {
            case IBrowsableDictionary ibd:
            {
                var pns = ibd.GetPropertyNames();
                Descriptor = $"[{pns.Count()}]";
                return true;
            }
            case IList list:
                Descriptor = $"[{list.Count}]";
                return true;
            case Dictionary<string, object> dict:
                Descriptor = $"[{dict.Count}]";
                return true;
            case TweakDBID tdb:
                //Descriptor = Locator.Current.GetService<TweakDBService>().GetString(tdb);
                Descriptor = tdb.GetResolvedText();
                return true;
            case gamedataLocKeyWrapper locKey:
                Descriptor = ((ulong)locKey).ToString();
                //Value = Locator.Current.GetService<LocKeyService>().GetFemaleVariant(value);
                return true;
            case gameuiSwitcherInfo:
                if (GetPropertyChild("localizedName") is ChunkViewModel loc && !string.IsNullOrEmpty(loc.Descriptor))
                {
                    Descriptor = loc.Descriptor;
                    return true;
                }

                if (GetPropertyChild("name") is ChunkViewModel name && !string.IsNullOrEmpty(name.Descriptor))
                {
                    Descriptor = name.Descriptor;
                    return true;
                }

                if (GetPropertyChild("link") is ChunkViewModel link && !string.IsNullOrEmpty(link.Descriptor))
                {
                    Descriptor = link.Descriptor;
                    return true;
                }

                return false;
            case gameuiSwitcherOption when GetPropertyChild("localizedName") is ChunkViewModel lName &&
                                           !string.IsNullOrEmpty(lName.Value):

                Descriptor = lName.Value;
                return true;
            case IRedString str:
            {
                var s = str.GetString();
                if (s is not null && s.StartsWith("LocKey#") && ulong.TryParse(s[7..], out var locKey2))
                {
                    Descriptor = locKey2.ToString();
                }

                return true;
            }
            case Vector3 v3:
                Descriptor = $"{v3.X}, {v3.Y}, {v3.Z}";
                return true;
            case Vector4 v4:
                Descriptor = $"{v4.X}, {v4.Y}, {v4.Z}, {v4.W}";
                return true;
            case Quaternion q:
                Descriptor = $"{q.I}, {q.J}, {q.K}, {q.R}";
                return true;

            default:
                return false;
        }
    }

    public void CalculateDescriptor()
    {
        Descriptor = "";

        // nothing to calculate - resolved data is dummy
        if (ResolvedData is RedDummy)
        {
            return;
        }

        switch (ResolvedData)
        {
            case null:
            case RedDummy:
                return;

            case scnAudioEvent audioEvent:
            {
                var startTime = $"[{audioEvent.StartTime}ms] ";
                var audioName = audioEvent.AudioEventName.GetResolvedText();
                var audioDetails = !string.IsNullOrEmpty(audioName) ? $" - {audioName}" : "";

                Descriptor = $"{startTime}scnAudioEvent{audioDetails}";
                return;
            }
            case scnAudioDurationEvent audioDurationEvent:
            {
                var startTime = $"[{audioDurationEvent.StartTime}ms] ";
                var audioName = audioDurationEvent.AudioEventName.GetResolvedText();
                var audioDetails = !string.IsNullOrEmpty(audioName) ? $" - {audioName}" : "";

                Descriptor = $"{startTime}scnAudioDurationEvent{audioDetails}";
                return;
            }
            case scneventsVFXEvent vfxEvent:
            {
                var startTime = $"[{vfxEvent.StartTime}ms] ";
                var effectDetails = GetVFXEffectDetails(vfxEvent.EffectEntry);

                Descriptor = $"{startTime}scneventsVFXEvent{effectDetails}";
                return;
            }
            case AIActionSpot aiSpot:
            {
                Descriptor = $"{aiSpot.Resource.DepotPath.GetResolvedText()}";
                return;
            }
            case scneventsVFXDurationEvent vfxDurationEvent:
            {
                var startTime = $"[{vfxDurationEvent.StartTime}ms] ";
                var effectDetails = GetVFXEffectDetails(vfxDurationEvent.EffectEntry);

                Descriptor = $"{startTime}scneventsVFXDurationEvent{effectDetails}";
                return;
            }
            case scneventsVFXBraindanceEvent vfxBraindanceEvent:
            {
                var startTime = $"[{vfxBraindanceEvent.StartTime}ms] ";
                var effectDetails = GetVFXEffectDetails(vfxBraindanceEvent.EffectEntry);

                Descriptor = $"{startTime}scneventsVFXBraindanceEvent{effectDetails}";
                return;
            }
            case scnPlayVideoEvent playVideoEvent:
            {
                var startTime = $"[{playVideoEvent.StartTime}ms] ";
                var videoPath = playVideoEvent.VideoPath.ToString();
                var videoDetails = !string.IsNullOrEmpty(videoPath) ? $" - {System.IO.Path.GetFileName(videoPath)}" : "";

                Descriptor = $"{startTime}scnPlayVideoEvent{videoDetails}";
                return;
            }
            case scnSceneEvent sceneEvent:
                Descriptor = $"[{sceneEvent.StartTime}ms]";
                return;
            case scnScenesVersionsSceneChanges scn when scn.Scene.DepotPath.GetResolvedText() is string s && s != string.Empty:
            {
                Descriptor = s;
                return;
            }

            case scnDynamicAnimSetSRRef animSet
                when animSet.AsyncAnimSet.DepotPath.GetResolvedText() is string s && s != string.Empty:
                Descriptor = s;
                return;
            case scnPerformerSymbol performerSymbol when performerSymbol.PerformerId.Id != 0:
                Descriptor = $"{performerSymbol.PerformerId.Id.ToString()}";
                return;

            case scnReferencePointDef refDef:
                Descriptor = $"{refDef.Id}";
                return;
            case scnSectionInternalsActorBehavior actorBehavior:
                Descriptor = $"{actorBehavior.ActorId.Id}";
                return;
            case scnOutputSocketStamp scnOutput:
                Descriptor = $"{scnOutput.Name}, {scnOutput.Ordinal}";
                return;
            case worldStreamingSectorDescriptor:
                // handled by default name resolution below
                break;
            case ICompiledNodeInstanceSetupInfo cnisi when Parent?.Parent?.ResolvedData is worldStreamingSector wss &&
                (int)(ulong)cnisi.NodeIdx < wss.Nodes.Count:

                Descriptor = $"[{(int)(ulong)cnisi.NodeIdx}]";

                // since game 2.5 (sector version 68) a node with several instances (a cooked mesh node's inner nodes,
                // an instanced mesh node) has one entry per instance, which looked like the same entry repeated;
                // -1: not an instance
                if (cnisi is worldCompiledNodeInstanceSetupInfo { InstanceIndex: var instanceIndex } &&
                    (uint)instanceIndex != uint.MaxValue)
                {
                    Descriptor = $"{Descriptor} · instance {(uint)instanceIndex}";
                }

                if (StringHelper.Stringify(wss.Nodes[(int)(ulong)cnisi.NodeIdx].Chunk) is { Length: > 0 } nodeText)
                {
                    Descriptor = $"{Descriptor} {nodeText}";
                }
                return;
            case worldNode worldNode when StringHelper.Stringify(worldNode) is string s && s != string.Empty:
                Descriptor = s;
                return;
            case worldNode:
                // TODO find fallback properties for other node types
                break;
            case communityCommunityEntryPhaseSpotsData phaseSpots:
                Descriptor = StringHelper.Stringify(phaseSpots) ?? "";
                break;
            case CHandle<animAnimNode_Base> { Chunk: animAnimNode_Switch } handle
                when handle.Chunk.GetProperty("InputNodes") is CArray<animPoseLink> animAry:

                Descriptor = StringHelper.Stringify(animAry
                    .Select((animPoseLink) => GetNodeName(animPoseLink.Node) ?? "").ToArray());
                if (Descriptor != string.Empty)
                {
                    return;
                }

                break;

            # region inkanim

            case inkanimScaleInterpolator scaleInt:
                Descriptor =
                    $"{StringHelper.Stringify(scaleInt.StartValue)} => {StringHelper.Stringify(scaleInt.EndValue)}";
                break;
            case inkanimAnchorInterpolator scaleInt:
                Descriptor =
                    $"{StringHelper.Stringify(scaleInt.StartValue)} => {StringHelper.Stringify(scaleInt.EndValue)}";
                break;
            case inkanimTransparencyInterpolator transInt:
                Descriptor = $"{transInt.StartValue} => {transInt.EndValue}";
                break;
            case inkanimColorInterpolator transInt:
                Descriptor =
                    $"{StringHelper.Stringify(transInt.StartValue)} => {StringHelper.Stringify(transInt.EndValue)}";
                break;
            case inkanimEffectInterpolator transInt:
                Descriptor = $"{transInt.StartValue} => {transInt.EndValue}";
                break;
            case inkanimRotationInterpolator transInt:
                Descriptor = $"{transInt.StartValue} => {transInt.EndValue}";
                break;
            case inkanimMarginInterpolator transInt:
                Descriptor =
                    $"{StringHelper.Stringify(transInt.StartValue)} => {StringHelper.Stringify(transInt.EndValue)}";
                break;
            case inkanimPaddingInterpolator transInt:
                Descriptor =
                    $"{StringHelper.Stringify(transInt.StartValue)} => {StringHelper.Stringify(transInt.EndValue)}";
                break;
            case inkanimPivotInterpolator transInt:
                Descriptor =
                    $"{StringHelper.Stringify(transInt.StartValue)} => {StringHelper.Stringify(transInt.EndValue)}";
                break;
            case inkanimShearInterpolator transInt:
                Descriptor =
                    $"{StringHelper.Stringify(transInt.StartValue)} => {StringHelper.Stringify(transInt.EndValue)}";
                break;
            case inkanimSizeInterpolator transInt:
                Descriptor =
                    $"{StringHelper.Stringify(transInt.StartValue)} => {StringHelper.Stringify(transInt.EndValue)}";
                break;
            case inkanimTranslationInterpolator transInt:
                Descriptor =
                    $"{StringHelper.Stringify(transInt.StartValue)} => {StringHelper.Stringify(transInt.EndValue)}";
                break;
            case inkanimShapeBorderTransparencyInterpolator transInt:
                Descriptor = $"{transInt.StartValue} => {transInt.EndValue}";
                break;
            case inkanimShapeFillTransparencyInterpolator transInt:
                Descriptor = $"{transInt.StartValue} => {transInt.EndValue}";
                break;
            case inkanimTextInterpolator transInt:
                Descriptor = $"{transInt.StartValue} => {transInt.EndValue}";
                break;
            case inkanimVideoInterpolator transInt:
                Descriptor = $"{transInt.StartValue} => {transInt.EndValue}";
                break;
            case gameJournalEntry journalEntry:
                Descriptor = journalEntry.Id.ToString();
                break;

            # endregion
            // csv files
            case IRedArray { Count: > 0 } csvAry when Parent is { Name: "compiledData" } && GetRootModel().Data is C2dArray csv:

                var nameIndex = 0;
                for (var i = 0; i < csv.CompiledHeaders.Count; i++)
                {
                    // ReSharper disable once InvertIf
                    if (((string)csv.CompiledHeaders[i]).Contains("name", StringComparison.InvariantCultureIgnoreCase))
                    {
                        nameIndex = i;
                        break;
                    }
                }

                Descriptor = $"{csvAry[nameIndex]}";
                if (Descriptor != string.Empty)
                {
                    return;
                }

                break;

            // regular arrays
            case IRedArray { Count: > 0 } ary:
            {
                Descriptor = $"[{ary.Count}]";
                break;
            }
            case appearanceAppearancePart part:
            {
                Descriptor = part.Resource.DepotPath.GetResolvedText() ?? "";
                if (Descriptor != string.Empty)
                {
                    return;
                }

                break;
            }
            case locVoLineEntry voLineEntry:
            {
                Descriptor = voLineEntry.StringId.ToString();
                if (Descriptor != string.Empty)
                {
                    return;
                }

                break;
            }
            case animAnimEvent animEvent:
            {
                Descriptor = animEvent.EventName.GetResolvedText();
                if (Descriptor != string.Empty)
                {
                    return;
                }

                break;
            }
            case locVoLengthEntry voLengthEntry:
            {
                Descriptor = voLengthEntry.StringId.ToString();
                if (Descriptor != string.Empty)
                {
                    return;
                }

                break;
            }
            case CDateTime dateTime:
                Descriptor = dateTime.ToString();
                break;
            case animAnimSetEntry entry when entry.Animation?.GetValue() is animAnimation animation:
            {
                Descriptor = animation.GetProperty(nameof(Name))?.ToString() ?? "";

                if (ulong.TryParse(Descriptor, out var result))
                {
                    Descriptor = ResourcePathPool.ResolveHash(result);
                }

                if (Descriptor != string.Empty)
                {
                    return;
                }

                break;
            }
            case workWorkEntryId:
                Descriptor = "";
                return;
            case scnWorkspotData_ExternalWorkspotResource externalWorkspotResource:
                Descriptor = $"{externalWorkspotResource.DataId.Id.ToString()}";
                return;
            case animAnimSetupEntry animSetupEntry:
                Descriptor = $"{animSetupEntry.AnimSet.DepotPath.GetResolvedText()}";
                return;
            case entAnimationControlBinding controlBinding:
                Descriptor = $"{controlBinding.BindName.GetResolvedText()}";
                return;
            case scnSceneWorkspotInstanceId workspotInstanceId:
                Descriptor = $"{workspotInstanceId.Id}";
                return;
            case scnWorkspotInstance workspotInstance:
                Descriptor = $"{workspotInstance.OriginMarker.NodeRef.GetResolvedText()}";
                return;
            case workRandomList randomList:
                Descriptor = $"[{randomList.List.Count}]";
                break;
            case workIEntry workIEntry:
                Descriptor = StringHelper.StringifyOrNull(workIEntry) ?? "";
                return; // do not fall back to stringification of ID; it's an object
            case scnChoiceNodeOption choiceNodeOption:
                Descriptor = $"{choiceNodeOption.ScreenplayOptionId.Id}";
                return;
            case gameinteractionsChoiceTypeWrapper choiceTypeWrapper:
                Descriptor = $"{choiceTypeWrapper.Properties}";
                return;
            case scnChoiceNodeNsAttachToActorParams actorParams:
                Descriptor = $"{actorParams.ActorId.Id}";
                return;
            case scnChoiceNodeNsAttachToGameObjectParams atgoParams:
                Descriptor = $"{atgoParams.NodeRef}";
                return;
            case scnChoiceNodeNsAttachToPropParams propParams:
                Descriptor = $"{propParams.PropId.Id}";
                return;
            case scnChoiceNodeNsAttachToWorldParams atwParams:
                Descriptor = StringHelper.Stringify(atwParams.EntityPosition);
                return;
            case scnSectionNode sectionNode:
                Descriptor = $"{sectionNode.NodeId.Id}";
                return;
            case gameAnimParamSlotsOption slotsOption:
                Descriptor = $"{slotsOption.SlotID.GetResolvedText()}";
                return;
            case scnInteractionShapeParams shapeParams:
                Descriptor = $"{shapeParams.Preset}";
                return;
            case scnSceneWorkspotDataId workspotDataId:
                Descriptor = $"{workspotDataId.Id}";
                return;
            case scnNodeId id:
                Descriptor = $"{id.Id}";
                return;
            case scnPlayerActorDef playerActorDef:
                Descriptor = $"{playerActorDef.PlayerName}";
                return;
            case scnMarker sceneMarker:
                Descriptor = sceneMarker.NodeRef.GetResolvedText();
                break;
            case scnlocLocStoreEmbeddedVariantDescriptorEntry locDescriptorEmbedded when
                locDescriptorEmbedded.VpeIndex > 0:
                Descriptor = locDescriptorEmbedded.VpeIndex.ToString();
                break;
            case scnlocLocStoreEmbeddedVariantPayloadEntry locPayloadEmbedded:
                Descriptor = locPayloadEmbedded.VariantId.Ruid.ToString();
                break;
            case scnPropDef propDef:
            {
                Descriptor = $"{propDef.PropName}";
                if (propDef.SpecPropRecordId.GetResolvedText() is string s && s != string.Empty)
                {
                    Descriptor = $"{Descriptor} ID: {s}";
                }

                return;
            }
            case scnSpawnDespawnEntityParams spawnDespawnParams:
            {
                Descriptor = $"{spawnDespawnParams.DynamicEntityUniqueName.GetResolvedText()}";
                if (spawnDespawnParams.SpawnMarkerNodeRef.GetResolvedText() is string s && s != string.Empty)
                {
                    Descriptor = $"{Descriptor} ID: {s}";
                }

                return;
            }
            case scnNodeSymbol scnNodeSymbol:
                Descriptor = $"NodeID: {scnNodeSymbol.NodeId.Id}";
                return;
            case scnWorkspotSymbol scnWorkspotSymbol:
                Descriptor = $"NodeID: {scnWorkspotSymbol.WsInstance.Id} (Instance {scnWorkspotSymbol.WsInstance.Id})";
                return;
            case scnSceneEventSymbol sceneEventSymbol:
                Descriptor = $"EditorEventId: {sceneEventSymbol.EditorEventId}";
                return;
            case scnPerformerSymbol performerSymbol:
                Descriptor = $"{performerSymbol.EntityRef.DynamicEntityUniqueName.GetResolvedText()}";
                return;
            case gameEntityReference gameEntRef:
                Descriptor = StringHelper.GetEntityShortName(gameEntRef);
                return;
            case scnLipsyncAnimSetSRRef lipsyncAnim:
                Descriptor = StringHelper.StringifyOrNull(lipsyncAnim.LipsyncAnimSet.DepotPath)
                             ?? StringHelper.StringifyOrNull(lipsyncAnim.AsyncRefLipsyncAnimSet.DepotPath) ?? "";
                if (Descriptor != string.Empty)
                {
                    return;
                }

                break;

            case appearanceAppearancePartOverrides partsOverrides
                when partsOverrides.PartResource.DepotPath.GetResolvedText() is string s && !string.IsNullOrEmpty(s):
                Descriptor = s;
                return;

            case scnscreenplayDialogLine scnscreenplayDialogLine:
            {
                Descriptor = scnscreenplayDialogLine.ItemId?.Id.ToString() ?? "";
                break;
            }
            case scnscreenplayChoiceOption scnscreenplayChoiceOption:
            {
                Descriptor = scnscreenplayChoiceOption.ItemId?.Id.ToString() ?? "";
                break;
            }
            case CMeshMaterialEntry materialEntry:
                Descriptor = materialEntry.Name.GetResolvedText() ?? "";
                break;
            // For local and external materials
            case CMaterialInstance or CResourceAsyncReference<IMaterial>
                when NodeIdxInParent > -1
                     && GetRootModel().GetPropertyChild("materialEntries")?.ResolvedData is CArray<CMeshMaterialEntry>
                         materialEntries
                     && materialEntries.Count > NodeIdxInParent:
            {
                var isLocalMaterial = ResolvedData is CMaterialInstance;
                var entry = materialEntries[NodeIdxInParent];

                // If we immediately found the right material: use material name
                if (entry?.IsLocalInstance == isLocalMaterial && entry?.Index == NodeIdxInParent)
                {
                    Descriptor = entry.Name.GetResolvedText();
                    if (Descriptor != null)
                    {
                        return;
                    }
                }

                // Else: Iterate to find material name
                entry = materialEntries
                    .FirstOrDefault(e => e.Index == NodeIdxInParent && e.IsLocalInstance == isLocalMaterial);

                // Will return null if no entry is found
                Descriptor = entry?.Name.GetResolvedText();

                if (Descriptor != null)
                {
                    return;
                }

                break;
            }
            case localizationPersistenceOnScreenEntry localizationPersistenceOnScreenEntry:
            {
                var desc = $"[{localizationPersistenceOnScreenEntry.PrimaryKey}]";
                if (!string.IsNullOrEmpty(localizationPersistenceOnScreenEntry.SecondaryKey))
                {
                    desc += $" {localizationPersistenceOnScreenEntry.SecondaryKey}";
                }

                Descriptor = desc;
                break;
            }
            case LocalizationString localizationString:
            {
                if (!string.IsNullOrEmpty(localizationString.Value) &&
                    localizationString.Value.StartsWith("LocKey#") &&
                    ulong.TryParse(localizationString.Value[7..], out var locKey) &&
                    _locKeyService.GetEntry(locKey) is { } locEntry)
                {
                    var desc = $"[{locEntry.PrimaryKey}]";
                    if (!string.IsNullOrEmpty(locEntry.SecondaryKey))
                    {
                        desc += $" {locEntry.SecondaryKey}";
                    }

                    Descriptor = desc;
                }

                break;
            }
            case entHardTransformBinding tBinding:
                Descriptor = tBinding.BindName;
                break;
            case WorldTransform bind:
                Descriptor = StringHelper.Stringify(bind);
                return;
            case WorldPosition position:
                Descriptor = StringHelper.Stringify(position);
                return;
            case inkTextureSlot texturesSlot:
            {
                Descriptor = StringHelper.StringifyOrNull(texturesSlot.Texture.DepotPath);
                if (Descriptor is not null)
                {
                    return;
                }

                break;
            }
            case entEffectDesc { EffectName: var name }:
            {
                Descriptor = name;
                if (Descriptor is not null and not "")
                {
                    return;
                }

                break;
            }
            case senseVisibleObject senseVisibleObject:
            {
                Descriptor = senseVisibleObject.Description;

                if (Descriptor is not null and not "")
                {
                    return;
                }

                break;
            }
            case FxResourceMapData mapData:
            {
                Descriptor = mapData.Key;
                if (Descriptor is not null and not "")
                {
                    return;
                }

                break;
            }
            case CParticleEmitter particleEmitter:
            {
                Descriptor = particleEmitter.EditorName;
                if (Descriptor is not null and not "")
                {
                    return;
                }

                break;
            }
            case rendGradientEntry rendGradientEntry:
                Descriptor = $"{rendGradientEntry.Value}";
                break;
            case localizationPersistenceOnScreenEntries jsonRoot:
            {
                Descriptor = $"[{jsonRoot.Entries.Count}]";
                return;
            }
            case gameFxResource fxResource:
            {
                Descriptor = StringHelper.StringifyOrNull(fxResource.Effect.DepotPath);
                if (Descriptor is not null)
                {
                    return;
                }

                break;
            }
            case gameBinkVideoRecord videoRecord:
            {
                Descriptor = $"{videoRecord.BinkDuration}";
                if (Descriptor is not "")
                {
                    return;
                }

                break;
            }
            case IRedMeshComponent meshComponent
                when meshComponent.Name.GetResolvedText() is string name && name != string.Empty:
            {
                IsDefault = name == "Component";
                Descriptor = name;
                return;
            }
            case IRedBufferPointer rbp when rbp.GetValue().Data is RedPackage pkg:
                Descriptor = $"[{pkg.Chunks.Count}]";
                break;
            case IRedBufferPointer rbp2 when rbp2.GetValue().Data is CR2WList cl:
                Descriptor = $"[{cl.Files.Count}]";
                break;
            case CKeyValuePair kvp:
                Descriptor = kvp.Key;
                break;
            case gameSceneTierData data:
                Descriptor = $"{data.Tier}";
                break;
            case scneventsPlayAnimEventData data:
                if (data.BlendIn > 0 || data.BlendOut > 0)
                {
                    Descriptor = $"Blend: {data.BlendIn} - {data.BlendOut} ";
                }

                if (data.ClipEnd > 0 || data.ClipFront > 0)
                {
                    Descriptor = $"{Descriptor}Clip: {data.ClipFront} - {data.ClipEnd}";
                }

                break;
            case questTogglePrefabVariant_NodeTypeParams nodeParams:
                Descriptor = $"{StringHelper.StringifyNodeRefHash(nodeParams.PrefabNodeRef.GetRedHash())}";
                return;
            case questVariantState variantState:
                Descriptor = variantState.Name.GetResolvedText();
                return;
            case questCharacterWorkspot_ConditionType workspotCon:
                Descriptor = StringHelper.FormatCharacterWorkspotCondition(workspotCon).Split(" at ")[0];
                return;
            case questCharacterCondition when GetPropertyChild("Type") is { ResolvedData: questCharacterWorkspot_ConditionType questCon } child:
                Descriptor = child.Descriptor ?? StringHelper.FormatCharacterWorkspotCondition(questCon).Split(" at ")[0];
                return;
            case questNodeDefinition qnd:
                Descriptor = qnd.Id.ToString();
                return;
            case questVarComparison_ConditionType qnd:
                Descriptor = qnd.FactName;
                return;
            case questVarVsVarComparison_ConditionType qnd:
                Descriptor = StringHelper.Stringify([qnd.FactName1, qnd.FactName2]);
                return;
            case scnSceneGraphNode sgn:
                Descriptor = sgn.NodeId.Id.ToString();
                return;
            case scnRidTag tag:
                Descriptor = tag.Signature.GetResolvedText();
                return;
            case scnAnimationRid animRid:
                Descriptor = StringHelper.Stringify(animRid);
                return;
            case Multilayer_Layer layer:
                Descriptor = StringHelper.Stringify(layer.Material.DepotPath, true);
                break;
            case meshMeshMaterialBuffer matBuffer:
                // ReSharper disable once ConditionalAccessQualifierIsNonNullableAccordingToAPIContract this can be null!
                Descriptor = $"[{matBuffer.Materials?.Count ?? 0}]";
                return;
            case worldCompiledEffectInfo info:
                Descriptor = string.Join(", ", info.PlacementInfos);
                return;
            case animAnimNode_Container nodeContainer:
                Descriptor = $"[{nodeContainer.Nodes.Count}]";
                return;

            # region app

            case entGarmentParameterComponentData garmentData:
                Descriptor = $"{garmentData.ComponentID}";
                return;

            #endregion
            default:
            {
                // mesh: boneTransforms (in different coordinate spaces)
                if (NodeIdxInParent > -1 &&
                    Parent?.Name is "boneTransforms" or "aPoseLS" or "aPoseMS" &&
                    GetRootModel().GetPropertyChild("boneNames")?.ResolvedData is CArray<CName> boneNames &&
                    boneNames.Count > NodeIdxInParent)
                {
                    Descriptor = boneNames[NodeIdxInParent];
                    break;
                }

                if (CalculateDescriptorFromData())
                {
                    return;
                }

                break;
            }
        }


        if (ResolvedData is RedBaseClass irc)
        {
            foreach (var propName in s_descriptorPropNames)
            {
                var prop = GetPropertyByRedName(irc.GetType(), propName);
                if (prop is null)
                {
                    continue;
                }

                var desc = irc.GetProperty(prop.RedName.NotNull())?.ToString();
                if (desc is null or "None" or "")
                {
                    continue;
                }

                Descriptor = desc;
                return;
            }
        }
        else
        {
            foreach (var propName in s_descriptorPropNames)
            {
                var prop = Data?.GetType().GetProperty(propName);

                if (prop is null)
                {
                    continue;
                }

                var val = prop.GetValue(Data)?.ToString();
                if (val is not null and not "" and not "None")
                {
                    Descriptor = val;
                }

                return;
            }
        }

        // Make sure that it's not null
        Descriptor ??= "";
    }

    private string GetVFXEffectDetails(scnEffectEntry effectEntry)
    {
        if (effectEntry == null)
        {
            return "";
        }

        // First try to use EffectName if available
        if (effectEntry.EffectName != CName.Empty)
        {
            var effectName = effectEntry.EffectName.GetResolvedText();
            if (!string.IsNullOrEmpty(effectName))
            {
                return $" - {effectName}";
            }
        }

        // If no effect name, try to resolve through EffectInstanceId
        if (effectEntry.EffectInstanceId != null && GetRootModel().ResolvedData is scnSceneResource sceneResource)
        {
            var instanceId = effectEntry.EffectInstanceId.Id;
            var effectId = effectEntry.EffectInstanceId.EffectId.Id;

            // Find the effect definition
            var effectDef = sceneResource.EffectDefinitions
                .FirstOrDefault(e => e.Id.Id == effectId);

            if (effectDef != null)
            {
                var effectPath = effectDef.Effect.DepotPath.GetResolvedText();
                if (!string.IsNullOrEmpty(effectPath))
                {
                    var filename = System.IO.Path.GetFileNameWithoutExtension(effectPath);
                    return $" - {filename}";
                }
            }

            // If we have instance ID but no effect definition, show instance/effect IDs
            if (instanceId != uint.MaxValue && effectId != uint.MaxValue)
            {
                return $" - Instance:{instanceId}/Effect:{effectId}";
            }
        }

        return "";
    }

    /// <summary>
    /// Property names for descriptor field
    /// </summary>
    private static readonly string[] s_descriptorPropNames =
    [
        "name", // default property
        "partName", // ?
        "slotName", // ?
        "hudEntryName", // ?
        "stateName", // ?
        "characterRecordId", // tweak record children
        "secondaryKey", // json
        "femaleVariant", // also json
        "maleVariant", // also json
        "n", // ?
        "componentName", // ?
        "parameterName", // ?
        "debugName", // e.g. nodes
        "expressionString", // e.g. animMathExpressionNodes
        "idleAnim", // .workspot handle work entry items
        "category", // ?
        "entryName", // ?
        "className", // ?
        "actorName", // ?
        "sectorHash", // sectors
        "propertyPath", // ?
        "link", // gameuiSwitcherInfo
        "id", // quest nodes
    ];

    private static readonly string[] s_nonRenamableProperties =
    [
        "propertyPath",
        "className",
    ];
    // For search&replace

    private static readonly string[] s_replacementPropertyNames = s_descriptorPropNames
        .Where((s) => !s_nonRenamableProperties.Contains(s))
        .Concat<string>([
            "depotPath",
            "meshAppearance",
            "mesh",
        ]).ToArray();

}
