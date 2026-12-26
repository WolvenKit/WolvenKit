using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Types = WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>What an animation event is about, for its color on the timeline.</summary>
public enum AnimationEventCategory
{
    Other,
    Sound,
    Effect,
    Foot,
}

/// <summary>
/// One mark of the timeline: an event of the animation (animAnimSetEntry.events), or the instant events of one kind that
/// start on the same frame.
/// </summary>
public sealed record AnimationEventMark(
    int StartFrame,
    int Frames,
    int Lane,
    int Count,
    AnimationEventCategory Category,
    string Label,
    string Details)
{
    /// <summary>Seconds.</summary>
    public double Start => StartFrame / RDTAnimationPreviewViewModel.FramesPerSecond;

    /// <summary>Seconds; the start for an instant event.</summary>
    public double End => (StartFrame + Frames) / RDTAnimationPreviewViewModel.FramesPerSecond;

    public bool IsInstant => Frames == 0;
}

public partial class RDTAnimationPreviewViewModel
{
    /// <summary>Lanes of the timeline at most; more overlapping events share the last one.</summary>
    public const int EventLanes = 5;

    /// <summary>The selected animation's events.</summary>
    [ObservableProperty] private IReadOnlyList<AnimationEventMark> _clipEvents = [];

    /// <summary>The events at the current frame (empty without).</summary>
    [ObservableProperty] private string _currentEvents = "";

    /// <summary>The selected animation's events of the kinds shown, in as few lanes as they need.</summary>
    [ObservableProperty] private IReadOnlyList<AnimationEventMark> _shownEvents = [];

    [ObservableProperty] private bool _showSoundEvents = true;

    [ObservableProperty] private bool _showEffectEvents = true;

    [ObservableProperty] private bool _showFootEvents = true;

    [ObservableProperty] private bool _showOtherEvents = true;

    /// <summary>Events of each kind in the selected animation (a grouped mark counts all of its events).</summary>
    [ObservableProperty] private int _soundEventCount;

    [ObservableProperty] private int _effectEventCount;

    [ObservableProperty] private int _footEventCount;

    [ObservableProperty] private int _otherEventCount;

    partial void OnClipEventsChanged(IReadOnlyList<AnimationEventMark> value)
    {
        SoundEventCount = CountOf(AnimationEventCategory.Sound);
        EffectEventCount = CountOf(AnimationEventCategory.Effect);
        FootEventCount = CountOf(AnimationEventCategory.Foot);
        OtherEventCount = CountOf(AnimationEventCategory.Other);
        UpdateShownEvents();

        int CountOf(AnimationEventCategory category) => value.Where(m => m.Category == category).Sum(m => m.Count);
    }

    partial void OnShowSoundEventsChanged(bool value) => UpdateShownEvents();

    partial void OnShowEffectEventsChanged(bool value) => UpdateShownEvents();

    partial void OnShowFootEventsChanged(bool value) => UpdateShownEvents();

    partial void OnShowOtherEventsChanged(bool value) => UpdateShownEvents();

    private bool IsShown(AnimationEventCategory category)
    {
        if (category == AnimationEventCategory.Sound)
        {
            return ShowSoundEvents;
        }

        if (category == AnimationEventCategory.Effect)
        {
            return ShowEffectEvents;
        }

        return category == AnimationEventCategory.Foot ? ShowFootEvents : ShowOtherEvents;
    }

    /// <summary>The shown kinds' marks, their lanes closed up (a hidden kind leaves no empty lane).</summary>
    private void UpdateShownEvents()
    {
        var shown = ClipEvents.Where(m => IsShown(m.Category)).ToList();
        var lanes = shown.Select(m => m.Lane).Distinct().Order().Select((lane, index) => (lane, index))
            .ToDictionary(l => l.lane, l => l.index);
        ShownEvents = shown.Select(m => m with { Lane = lanes[m.Lane] }).ToList();
        UpdateCurrentEvents();
    }

    /// <summary>The previous / next shown event's start (Q / E), paused.</summary>
    public void JumpToEvent(int direction)
    {
        if (ShownEvents.Count == 0)
        {
            return;
        }

        var frame = (int)Math.Round(Time * FramesPerSecond);
        var starts = ShownEvents.Select(m => m.StartFrame).Distinct().Order().ToList();
        int? target = direction < 0
            ? starts.LastOrDefault(s => s < frame, -1) is var before and >= 0 ? before : null
            : starts.FirstOrDefault(s => s > frame, -1) is var after and >= 0 ? after : null;
        if (target is { } start)
        {
            IsPlaying = false;
            Time = Math.Min(start / FramesPerSecond, Duration);
        }
    }

    /// <summary>The events of each animation of the file, by name.</summary>
    private Dictionary<string, Types.animEventsContainer> ReadEventContainers()
    {
        var containers = new Dictionary<string, Types.animEventsContainer>();
        foreach (var entry in _animSet.Animations)
        {
            if (entry.Chunk is { Animation.Chunk: { } anim, Events.Chunk: { } events } &&
                anim.Name.GetResolvedText() is { } name)
            {
                containers.TryAdd(name, events);
            }
        }

        return containers;
    }

    /// <summary>
    /// The marks of a clip's events: instant events of one kind on the same frame are one mark, and overlapping marks
    /// go to separate lanes.
    /// </summary>
    private static IReadOnlyList<AnimationEventMark> EventMarksOf(Types.animEventsContainer? container, float duration)
    {
        if (container is null)
        {
            return [];
        }

        var events = container.Events
            .Select(h => h.Chunk)
            .OfType<Types.animAnimEvent>()
            .Select(e => (Start: (int)(uint)e.StartFrame, Frames: (int)(uint)e.DurationInFrames,
                Category: CategoryOf(e), Text: Describe(e), Fields: FieldsOf(e)))
            .ToList();
        if (events.Count == 0)
        {
            return [];
        }

        // instant events: one mark per frame and kind; events with a duration: one mark each
        var groups = events
            .Select((e, index) => (Event: e, Key: (e.Start, e.Frames, e.Category, Index: e.Frames == 0 ? -1 : index)))
            .GroupBy(e => e.Key, e => e.Event)
            .OrderBy(g => g.Key.Start)
            .ThenByDescending(g => g.Key.Frames)
            .ToList();

        // an instant mark takes a little room on the timeline: about 1/100 of the clip
        var clipFrames = Math.Max(1, (int)Math.Round(duration * FramesPerSecond));
        var instantFrames = Math.Max(1, clipFrames / 100);

        var laneEnds = new List<int>();
        var marks = new List<AnimationEventMark>();
        foreach (var group in groups)
        {
            var (start, frames, category, _) = group.Key;
            var end = start + Math.Max(frames, instantFrames);
            var lane = laneEnds.FindIndex(e => e <= start);
            if (lane < 0)
            {
                if (laneEnds.Count < EventLanes)
                {
                    lane = laneEnds.Count;
                    laneEnds.Add(end);
                }
                else
                {
                    lane = EventLanes - 1;
                    laneEnds[lane] = Math.Max(laneEnds[lane], end);
                }
            }
            else
            {
                laneEnds[lane] = end;
            }

            var texts = group.Select(e => e.Text).ToList();
            var label = texts.Count == 1 ? texts[0] : $"{texts[0]} (+{texts.Count - 1})";

            // the tooltip: each event with the rest of its fields under it
            var details = group.Select(e => e.Fields.Length == 0 ? e.Text : $"{e.Text}{Environment.NewLine}{e.Fields}");
            var when = frames == 0
                ? $"frame {start} ({start / FramesPerSecond:0.00} s)"
                : $"frames {start}–{start + frames} ({start / FramesPerSecond:0.00}–{(start + frames) / FramesPerSecond:0.00} s)";
            marks.Add(new AnimationEventMark(start, frames, lane, texts.Count, category, label,
                $"{when}{Environment.NewLine}{string.Join(Environment.NewLine, details)}"));
        }

        return marks;
    }

    private static AnimationEventCategory CategoryOf(Types.animAnimEvent e)
    {
        if (e is Types.animAnimEvent_Sound or Types.animAnimEvent_SoundFromEmitter or Types.animAnimEvent_FoleyAction
            or Types.animAnimEvent_GameplayVo)
        {
            return AnimationEventCategory.Sound;
        }

        if (e is Types.animAnimEvent_Effect or Types.animAnimEvent_EffectDuration or Types.animAnimEvent_ItemEffect
            or Types.animAnimEvent_ItemEffectDuration)
        {
            return AnimationEventCategory.Effect;
        }

        if (e is Types.animAnimEvent_FootPlant or Types.animAnimEvent_FootPhase or Types.animAnimEvent_FootIK)
        {
            return AnimationEventCategory.Foot;
        }

        return AnimationEventCategory.Other;
    }

    /// <summary>"Sound: name", "EffectDuration: name · effect"...: the event's type, name and what it is about.</summary>
    private static string Describe(Types.animAnimEvent e)
    {
        var kind = e.GetType().Name.Replace("animAnimEvent_", "", StringComparison.Ordinal);
        var name = e.EventName.GetResolvedText();
        var detail = e switch
        {
            Types.animAnimEvent_Effect x => Text(x.EffectName),
            Types.animAnimEvent_EffectDuration x => Text(x.EffectName),
            Types.animAnimEvent_ItemEffect x => Text(x.EffectName),
            Types.animAnimEvent_ItemEffectDuration x => Text(x.EffectName),
            Types.animAnimEvent_FoleyAction x => Text(x.ActionName),
            Types.animAnimEvent_GameplayVo x => Text(x.VoContext),
            Types.animAnimEvent_SoundFromEmitter x => Text(x.EmitterName),
            Types.animAnimEvent_WorkspotPlayFacialAnim x => Text(x.FacialAnimName),
            Types.animAnimEvent_SceneItem x => Text(x.BoneName),
            Types.animAnimEvent_FootPlant x => ((Types.Enums.animEventSide)x.Side).ToString(),
            Types.animAnimEvent_FootPhase x => ((Types.Enums.animEFootPhase)x.Phase).ToString(),
            Types.animAnimEvent_FootIK x => ((Types.Enums.animLeg)x.Leg).ToString(),
            Types.animAnimEvent_Valued x => ((float)x.Value).ToString("0.###", CultureInfo.InvariantCulture),
            Types.animAnimEvent_WorkspotItem x => string.Join(", ", x.Actions.Select(a => DescribeItemAction(a.Chunk))),
            _ => null,
        };

        var text = string.IsNullOrEmpty(name) || name == "None" ? kind : $"{kind}: {name}";
        return string.IsNullOrEmpty(detail) || detail == "None" || detail == name ? text : $"{text} · {detail}";

        static string? Text(Types.CName value) => value.GetResolvedText();
    }

    /// <summary>The fields an event sets besides its name and frames, "   field: value" per line, defaults left out.</summary>
    private static string FieldsOf(Types.animAnimEvent e)
    {
        var lines = new List<string>();
        foreach (var info in Types.RedReflection.GetTypeInfo(e.GetType()).PropertyInfos)
        {
            if (info.RedName is not { } name || name is "eventName" or "startFrame" or "durationInFrames")
            {
                continue;
            }

            if (ValueText(e.GetProperty(name)) is { } text)
            {
                lines.Add($"   {name}: {text}");
            }
        }

        return string.Join(Environment.NewLine, lines);

        // a value worth showing, as text; null for unset ones (0, false, None, empty)
        static string? ValueText(Types.IRedType? value, int depth = 0)
        {
            switch (value)
            {
                case null:
                    return null;
                case Types.CName cname:
                    return cname.GetResolvedText() is { Length: > 0 } t && t != "None" ? t : null;
                case Types.CBool b:
                    return b ? "true" : null;
                case Types.CFloat f:
                    return (float)f != 0 ? ((float)f).ToString("0.###", CultureInfo.InvariantCulture) : null;
                case Types.CString s:
                    return string.IsNullOrEmpty(s) ? null : (string)s;
                case Types.TweakDBID id:
                    return id.GetResolvedText() is { Length: > 0 } r ? r : null;
                case Types.IRedRef reference:
                    return reference.DepotPath.GetResolvedText() is { Length: > 0 } path ? path : null;
                case Types.IRedEnum redEnum:
                    return redEnum.ToEnumString() is { Length: > 0 } en && en != "None" ? en : null;
                case Types.IRedArray array:
                    if (array.Count == 0 || depth > 0)
                    {
                        return array.Count == 0 ? null : $"[{array.Count}]";
                    }

                    var items = array.Cast<object>().Select(o => ValueText(o as Types.IRedType, depth + 1) ?? "·").Take(6).ToList();
                    return "[" + string.Join(", ", items) + (array.Count > 6 ? ", ..." : "") + "]";
                case Types.IRedHandle handle:
                    return handle.GetValue() is { } chunk ? chunk.GetType().Name : null;
                case Types.IRedPrimitive primitive:
                    var number = primitive.ToString();
                    return number is null or "0" ? null : number;
                case Types.RedBaseClass inner when depth == 0:
                    var parts = Types.RedReflection.GetTypeInfo(inner.GetType()).PropertyInfos
                        .Select(i => i.RedName is { } n && ValueText(inner.GetProperty(n), 1) is { } v ? $"{n} {v}" : null)
                        .OfType<string>()
                        .ToList();
                    return parts.Count == 0 ? null : "{ " + string.Join(", ", parts) + " }";
                default:
                    return null;
            }
        }
    }

    /// <summary>"equip drink → AttachmentSlots.WeaponRight", "unequip drink"...</summary>
    private static string DescribeItemAction(Types.workIWorkspotItemAction? action) => action switch
    {
        Types.workEquipPropToSlotAction a => $"equip {a.ItemId.GetResolvedText()} → {a.ItemSlot.GetResolvedText()}",
        Types.workEquipItemToSlotAction a => $"equip {a.Item.GetResolvedText()} → {a.ItemSlot.GetResolvedText()}",
        Types.workEquipInventoryWeaponAction a => $"equip weapon ({a.WeaponType})",
        Types.workUnequipPropAction a => $"unequip {a.ItemId.GetResolvedText()}",
        Types.workUnequipItemAction a => $"unequip {a.Item.GetResolvedText()}",
        Types.workUnequipFromSlotAction a => $"unequip from {a.ItemSlot.GetResolvedText()}",
        null => "?",
        _ => action.GetType().Name.Replace("work", "", StringComparison.Ordinal),
    };

    /// <summary>The events that start on the current frame or last over it.</summary>
    private void UpdateCurrentEvents()
    {
        if (ShownEvents.Count == 0)
        {
            CurrentEvents = "";
            return;
        }

        var frame = (int)Math.Round(Time * FramesPerSecond);
        var now = ShownEvents
            .Where(m => m.IsInstant ? m.StartFrame == frame : m.StartFrame <= frame && frame < m.StartFrame + m.Frames)
            .Select(m => m.Label)
            .ToList();
        CurrentEvents = now.Count == 0 ? "" : string.Join(" | ", now);
    }
}
