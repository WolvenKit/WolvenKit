using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.EntityFrameworkCore;
using WolvenKit.App.Helpers;
using WolvenKit.Common.Model.Database;
using WolvenKit.Common.Services;
using WolvenKit.RED4.Types;
using Motion = WolvenKit.App.Helpers.AnimationPropMotion;
using ArchiveManagerScope = WolvenKit.Common.ArchiveManagerScope;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// The props this file's animations equip, entered in the Props box when it is empty:
/// <list type="bullet">
/// <item>by id (workEquipPropToSlotAction.itemId): the global props of the workspots that play this file (found in the
/// Wolvenkit Resources database; workWorkspotGlobalProp: an id, a bone of the workspot's rig, the prop's .ent), "drink" ->
/// a champagne glass;</item>
/// <item>by item record (workEquipItemToSlotAction.item, an inventory weapon's fallback item): the record's
/// entityTemplatePath in the TweakDB, else its entityName in the entity factories (base\gameplay\factories).</item>
/// </list>
/// </summary>
public partial class RDTAnimationPreviewViewModel
{
    /// <summary>Workspots read at most.</summary>
    private const int MaxWorkspots = 40;

    /// <summary>
    /// The most scenes read: a shared file such as panam__transitions.anims is used by 45 (sq027's, q114's...); they
    /// are read in the background and not kept.
    /// </summary>
    private const int MaxScenes = 60;

    /// <summary>Where the props entered by themselves came from ("" without).</summary>
    [ObservableProperty] private string _propsSource = "";

    private const string FactoriesList = @"base\gameplay\factories\factories.csv";

    /// <summary>The factories' entity names and .ent files, read once.</summary>
    private static Dictionary<string, string>? s_factoryEntities;

    /// <summary>The TweakDB's record names, read once.</summary>
    private static List<string>? s_records;

    /// <summary>Animset tags that do not name an item.</summary>
    private static readonly HashSet<string> s_genericTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "locomotion", "combat", "crowd", "gameplay", "cinematic", "scene", "facial", "additive", "None",
    };

    /// <summary>The TweakDB's record names with a prefix.</summary>
    private static IEnumerable<string> Records(string prefix)
    {
        var records = s_records;
        if (records is null)
        {
            try
            {
                records = TweakDBService.GetRecords()
                    .Select(r => r.GetResolvedText())
                    .OfType<string>()
                    .ToList();
            }
            catch (Exception)
            {
                // the TweakDB not loaded (yet)
                return [];
            }

            // kept once there are some (an empty list: the TweakDB not loaded yet)
            if (records.Count > 0)
            {
                s_records = records;
            }
        }

        return records.Where(n => n.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>The item record named after a word: Items.{word}..., the shortest name first (Items.cigarette_i_stick).</summary>
    private static string? ItemRecordNamed(string word)
    {
        return Records("Items.")
            .Where(n => n.StartsWith($"Items.{word}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.Length)
            .ThenBy(n => n, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private sealed record SceneAttachment(uint Id, Motion? Motion, string? Entity, string Record, string? Bone, string Playback,
        HashSet<string> Clips, Dictionary<string, List<(double From, double To)>> Windows);

    /// <summary>A prop found for this file: its Props entry, the animations it is held in (null: all of them), and
    /// where it was found.</summary>
    /// <remarks><paramref name="Windows"/>: per animation, when in it the prop is held (seconds of the clip), as a scene
    /// attaches it and takes it away; an animation without windows holds it all along.</remarks>
    private sealed record FoundProp(string Entry, IReadOnlySet<string>? Clips, string Source,
        IReadOnlyDictionary<string, List<(double From, double To)>>? Windows = null, Motion? Motion = null, uint? SceneId = null, string? ItemRecord = null);

    /// <summary>The props found for this file's animations (each shown only in its own animations).</summary>
    private List<FoundProp> _foundProps = [];

    [ObservableProperty] private bool _hasTimedProps;
    private bool _hasPropAnchor;
    private bool _hasBodySkeleton;
    [ObservableProperty] private bool _showPropsPanel;
    [ObservableProperty] private bool _hasWeaponSlot;
    [ObservableProperty] private bool _hasBothWeaponSlots;
    [ObservableProperty] private bool _hasFingerBones;
    [ObservableProperty] private bool _hasBothFingerSides;

    private void ConfigurePropControls()
    {
        var names = _joints.Select(j => j.Name).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var left = names.Contains("WeaponLeft");
        var right = names.Contains("WeaponRight");
        _hasPropAnchor = s_propBones.Any(names.Contains);
        _hasBodySkeleton = (names.Contains("Hips") && names.Contains("Spine")) ||
            (names.Contains("LeftForeArm") && names.Contains("RightForeArm") &&
             names.Contains("LeftHand") && names.Contains("RightHand"));
        HasWeaponSlot = left || right;
        HasBothWeaponSlots = left && right;
        if (!HasBothWeaponSlots) PhotoLeft = left;
        if (!HasWeaponSlot) UsePhotoMode = false;

        var leftFingers = names.Any(n => IsFinger(n, "Left"));
        var rightFingers = names.Any(n => IsFinger(n, "Right"));
        HasFingerBones = leftFingers || rightFingers;
        HasBothFingerSides = leftFingers && rightFingers;
        if (!HasBothFingerSides) TransferLeft = leftFingers;
    }

    public sealed class PropToggle(string label, string source, bool visible, Action<bool> changed) : ObservableObject
    {
        public string Label { get; } = label;
        public string Source { get; } = source;
        private bool _visible = visible;
        public bool Visible
        {
            get => _visible;
            set
            {
                if (SetProperty(ref _visible, value)) changed(value);
            }
        }
    }

    // A scene can animate several instances of the same entity on independent tracks.
    private readonly Dictionary<string, HashSet<FoundProp>> _hiddenProps = new(StringComparer.OrdinalIgnoreCase);
    [ObservableProperty] private PropToggle[] _propToggles = [];
    private AnimationPreviewClip? _toggleClip;

    private bool IsPropVisible(string clip, FoundProp prop) =>
        !_hiddenProps.TryGetValue(clip, out var hidden) || !hidden.Contains(prop);

    private void UpdatePropToggles(AnimationPreviewClip? clip)
    {
        if (ReferenceEquals(clip, _toggleClip)) return;
        _toggleClip = clip;
        if (clip == null)
        {
            PropToggles = [];
            return;
        }

        var name = clip.Name;
        PropToggles = _foundProps.Where(p => p.Clips == null || p.Clips.Contains(name))
            .Select((p, i) => new PropToggle(
                (p.SceneId is { } id ? $"Prop {id} · " : $"{i + 1}. ") + Path.GetFileName(p.Entry),
                p.Source + Environment.NewLine + p.Entry, IsPropVisible(name, p), visible =>
                {
                    if (!_hiddenProps.TryGetValue(name, out var hidden))
                        _hiddenProps[name] = hidden = new(ReferenceEqualityComparer.Instance);
                    if (visible) hidden.Remove(p);
                    else hidden.Add(p);
                    UpdatePropsSource();
                    _ = BuildBodyAsync();
                })).ToArray();
    }

    /// <summary>Notes on what could not be found.</summary>
    private List<string> _propNotes = [];
    private readonly Dictionary<string, List<string>> _alternatives = new(StringComparer.OrdinalIgnoreCase);
    [ObservableProperty] private string _propAlternatives = "";
    [ObservableProperty] private bool _hasPropAlternatives;

    /// <summary>Whether the found props are shown (besides the ones entered).</summary>
    [ObservableProperty] private bool _useFoundProps = true;

    /// <summary>Whether the selected clip has detected objects to show.</summary>
    [ObservableProperty] private bool _hasFoundProps;

    partial void OnUseFoundPropsChanged(bool value)
    {
        UpdatePropsSource();
        _ = BuildBodyAsync();
    }

    /// <summary>
    /// The found props for an animation, but those on a bone a prop entered under Props takes: one's own bottle in the
    /// hand instead of the can a scene gives (panam__transitions); a prop entered without a bone takes the right hand.
    /// </summary>
    private IEnumerable<FoundProp> FoundPropsFor(AnimationPreviewClip? clip)
    {
        if ((!UseFoundProps && !UsePhotoMode) || clip is null)
        {
            return [];
        }

        var taken = PropMeshes.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(HandOfEntry)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (UsePhotoMode)
        {
            return new[] { _photoProp, _secondPhotoProp }.OfType<FoundProp>()
                .Where(photo => HandOfEntry(photo.Entry) is { } bone && !taken.Contains(bone));
        }

        return _foundProps.Where(p => IsPropVisible(clip.Name, p) && (p.Clips is null || p.Clips.Contains(clip.Name)) &&
                                      !(HandOfEntry(p.Entry) is { } hand && taken.Contains(hand)));
    }

    /// <summary>The found props on the bone an entered prop takes, in this animation: the ones it stands in for.</summary>
    private IEnumerable<FoundProp> FoundPropsReplacedBy(string entry, AnimationPreviewClip? clip) =>
        !UsePhotoMode && UseFoundProps && clip is not null && HandOfEntry(entry) is { } hand
            ? _foundProps.Where(p => IsPropVisible(clip.Name, p) && (p.Clips is null || p.Clips.Contains(clip.Name)) &&
                                     string.Equals(HandOfEntry(p.Entry), hand, StringComparison.OrdinalIgnoreCase))
            : [];

    /// <summary>The bone a prop entry goes on (no bone: the clip's slot or the right hand, as the props are placed).</summary>
    private static string? HandOfEntry(string entry) =>
        TryParseProp(entry, null, out _, out var bone, out _) ? bone is { Length: > 0 } ? bone : s_propBones[0] : null;

    /// <summary>Where the selected animation's found props come from, and what was not found.</summary>
    private void UpdatePropsSource()
    {
        var clip = SelectedClip;
        UpdatePropToggles(clip);
        HasFoundProps = !UsePhotoMode && PropToggles.Length > 0;
        // Manual replacements inherit the original prop's timing. Other manual props follow equip events.
        var active = FoundPropsFor(clip).ToArray();
        HasTimedProps = !UsePhotoMode && clip != null &&
            ((UseFoundProps && _foundProps.Any(p => IsPropVisible(clip.Name, p) &&
                (p.Clips == null || p.Clips.Contains(clip.Name)) &&
                p.Windows?.TryGetValue(clip.Name, out var windows) == true && windows.Count > 0)) ||
             (clip.PropChanges.Count > 0 && (active.Length > 0 || !string.IsNullOrWhiteSpace(PropMeshes))));
        var lines = active.Select(p => p.Source + Environment.NewLine + p.Entry);
        PropsSource = string.Join(Environment.NewLine, UsePhotoMode ? lines : lines.Concat(_propNotes));
        PropAlternatives = !UsePhotoMode && clip is not null && _alternatives.TryGetValue(clip.Name, out var options)
            ? string.Join(Environment.NewLine + Environment.NewLine, options.Distinct())
            : "";
        HasPropAlternatives = PropAlternatives.Length > 0;
        ShowPropsPanel = HasWeaponSlot || HasFoundProps || HasPropAlternatives || HasTimedProps ||
            _hasPropAnchor || clip?.PropChanges.Count > 0 || !string.IsNullOrWhiteSpace(PropMeshes);
    }

    /// <summary>
    /// The props this file's animations hold: from their own equip actions, the workspots and the scenes that play
    /// them, and last a guess from the animset's tags or the character's weapon; each kept for the animations it is
    /// held in.
    /// </summary>
    private async Task FindWorkspotPropsAsync()
    {
        if (Clips.Count == 0)
        {
            return;
        }

        var allClips = Clips.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new List<FoundProp>();
        var notes = new List<string>();
        void Add(string entity, string? bone, string source, IEnumerable<string>? clips,
            Dictionary<string, List<(double From, double To)>>? windows = null, string? itemRecord = null)
        {
            var entry = bone is null ? entity : $"{entity} @ {bone}";
            var set = clips?.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (set is { Count: 0 })
            {
                return;
            }

            if (!found.Any(f => string.Equals(f.Entry, entry, StringComparison.OrdinalIgnoreCase) &&
                                (f.Clips is null || (set is not null && set.IsSubsetOf(f.Clips)))))
            {
                found.Add(new FoundProp(entry, set, source, windows, ItemRecord: itemRecord));
            }
        }

        // 1. the clips' own equip actions of inventory items: in the clips that equip them, and held on in their
        // variations without item events of their own (stand__rh_cigarette__01 equips Items.crowd_cigarette_i_stick,
        // the workspot then plays stand__rh_cigarette__01__smoke__01, ...__talk__01... with it still in the hand)
        var slots = new AnimationPropSlots(s_propBones[0]);
        void AddInherited(string entity, string? bone, string source, List<string> variations, string itemRecord)
        {
            foreach (var variation in variations)
            {
                slots.Claim(variation, bone);
            }
            Add(entity, bone, source, variations, itemRecord: itemRecord);
        }

        var heldAfter = new List<(string Clip, string Entity, string? Bone, string Record)>();
        foreach (var record in Clips.SelectMany(c => c.PropChanges).Select(c => c.ItemRecord).OfType<string>()
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var equipping = Clips.Where(c => c.PropChanges.Any(p => p.ItemRecord == record)).ToList();
            if (ItemEntity(record) is not { } entity)
            {
                notes.Add($"{record}: {WhyNoEntity(record)}");
                continue;
            }

            foreach (var clip in equipping)
            {
                foreach (var change in clip.PropChanges.Where(p => p.Held && p.ItemRecord == record))
                {
                    slots.Claim(clip.Name, change.Bone);
                }
            }
            Add(entity, null, $"{record}: {Path.GetFileName(entity)}", equipping.Select(c => c.Name), itemRecord: record);
            foreach (var clip in equipping)
            {
                var equip = clip.PropChanges.Last(p => p.ItemRecord == record);
                if (!clip.PropChanges.Last().Held)
                {
                    // put away again by the end of the clip
                    continue;
                }

                heldAfter.Add((clip.Name, entity, equip.Bone, record));

                var variations = Clips
                    .Where(c => c.PropChanges.Count == 0 &&
                                c.Name.StartsWith(clip.Name + "__", StringComparison.OrdinalIgnoreCase))
                    .Select(c => c.Name)
                    .ToList();
                AddInherited(entity, equip.Bone, $"{record}: {Path.GetFileName(entity)} (held on from {clip.Name})", variations, record);
            }
        }

        var items = Clips.SelectMany(c => c.PropChanges)
            .Select(c => c.ItemId)
            .Where(i => !string.IsNullOrEmpty(i) && i != "None")
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        (List<string> Workspots, List<string> Scenes)? users;
        try
        {
            var animsPath = Parent.RelativePath;
            users = await Task.Run(() => UserPaths(animsPath));
        }
        catch (Exception ex)
        {
            _loggerService.Warning($"Animation preview: the resources database could not be searched ({ex.Message})");
            users = null;
        }

        if (_disposed)
        {
            return;
        }

        // Collect every idle before resolving initial actions, regardless of workspot enumeration order.
        var initial = new List<(string Entity, string? Bone, string Source, HashSet<string> Clips, string? ItemRecord)>();
        var foundIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in users?.Workspots ?? [])
        {
            if (TryRead(path) is not workWorkspotResource { WorkspotTree.Chunk: { } tree })
            {
                continue;
            }

            // the workspot's own animations of this file: the ones its props go with
            var name = Path.GetFileName(path);
            var played = WorkspotClips(tree).Where(allClips.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (played.Count == 0)
            {
                continue;
            }

            var globals = tree.GlobalProps
                .Where(g => g.Id.GetResolvedText() is { Length: > 0 } && g.Prop.DepotPath.GetResolvedText() is { Length: > 0 })
                .GroupBy(g => g.Id.GetResolvedText()!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Prop.DepotPath.GetResolvedText()!, StringComparer.OrdinalIgnoreCase);

            // 1b. a sequence whose idle animation equips an item: the clips it plays are played with it in the hand
            // (dep__master_female__stand_ground__wait_nervous__01: idle stand__rh_cigarette__01, its random list
            // ...__drop_ash__01, ...__puff__01...), whatever their names
            foreach (var (idle, clips) in WorkspotIdleClips(tree))
            {
                foreach (var held in heldAfter.Where(h => string.Equals(h.Clip, idle, StringComparison.OrdinalIgnoreCase)))
                {
                    var under = clips.Where(c => allClips.Contains(c) && Clips.FirstOrDefault(x =>
                        string.Equals(x.Name, c, StringComparison.OrdinalIgnoreCase)) is { PropChanges.Count: 0 }).ToList();
                    AddInherited(held.Entity, held.Bone, $"{held.Record}: {Path.GetFileName(held.Entity)} (held on from {idle} in {name})", slots.Unclaimed(under, held.Bone).ToList(), held.Record);
                }
            }

            // 2. the global props the clips' equip actions name (their slot comes from the clip)
            foreach (var id in items)
            {
                if (globals.TryGetValue(id, out var entity))
                {
                    var matching = new List<string>();
                    foreach (var clip in Clips.Where(c => played.Contains(c.Name)))
                    {
                        foreach (var change in clip.PropChanges.Where(p => p.Held && string.Equals(p.ItemId, id, StringComparison.OrdinalIgnoreCase)))
                        {
                            slots.Claim(clip.Name, change.Bone);
                            matching.Add(clip.Name);
                        }
                    }
                    if (matching.Count > 0)
                    {
                        foundIds.Add(id);
                        Add(entity, null, $"{id}: {Path.GetFileName(entity)} (from {name})", matching);
                    }
                }
            }

            // 3. what the workspot puts in the hand when it starts (its initial actions): held all along
            foreach (var action in tree.InitialActions.Select(h => h.Chunk))
            {
                switch (action)
                {
                    case workEquipItemToSlotAction a when Record(a.Item) is { } record:
                        if (ItemEntity(record) is { } item)
                        {
                            initial.Add((item, SlotBone(a.ItemSlot), $"{record}: {Path.GetFileName(item)} (initial action of {name})", played, record));
                        }
                        else
                        {
                            notes.Add($"{record} (initial action of {name}): {WhyNoEntity(record)}");
                        }

                        break;
                    case workEquipPropToSlotAction a when a.ItemId.GetResolvedText() is { } id && globals.TryGetValue(id, out var prop):
                        initial.Add((prop, SlotBone(a.ItemSlot), $"{id}: {Path.GetFileName(prop)} (initial action of {name})", played, null));
                        break;
                }
            }
        }

        var external = new List<(string Clip, string Slot, AnimationPropCandidate Candidate)>();
        foreach (var action in initial)
        {
            var entry = action.Bone is null ? action.Entity : $"{action.Entity} @ {action.Bone}";
            var candidate = new AnimationPropCandidate(entry, action.Source, "", null, ItemRecord: action.ItemRecord);
            foreach (var clip in action.Clips)
            {
                external.Add((clip, action.Bone ?? s_propBones[0], candidate));
            }
        }

        var containers = ReadEventContainers();
        var drinks = new Dictionary<string, AnimationDrinkProp[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var clip in Clips.Where(c => !HoldsWeapon(c.Name)))
        {
            var sounds = containers.GetValueOrDefault(clip.Name)?.Events.Select(h => h.Chunk)
                .OfType<animAnimEvent_Sound>()
                .Select(e => (e.EventName.GetResolvedText(), (uint)e.StartFrame / FramesPerSecond)) ?? [];
            var hints = AnimationDrinkProp.Infer(clip.Name, clip.Duration, sounds).ToArray();
            if (hints.Length > 0) drinks[clip.Name] = hints;
        }

        // 4. the props a scene attaches to a performer, in the clips that performer plays in the same section; held on
        // from another section only in a scene's own animations (synced__...): a shared file's (panam__transitions)
        // are played all over the scene, with whatever the scene put in the hand somewhere else
        var sceneOwn = Path.GetFileName(Parent.RelativePath).StartsWith("synced__", StringComparison.OrdinalIgnoreCase);
        // read in the background and not kept in the document's files (big, and many for a shared file)
        var scenePaths = users?.Scenes ?? [];
        var sceneProps = await Task.Run(() =>
        {
            var read = new List<(string Path, List<SceneAttachment> Attached)>();
            foreach (var path in scenePaths)
            {
                if (_disposed)
                {
                    break;
                }

                try
                {
                    if (Parent.GetFileFromDepotPath(path)?.RootChunk is scnSceneResource scene)
                    {
                        read.Add((path, ScenePropsOf(scene, allClips, sceneOwn, path)));
                    }
                }
                catch (Exception ex)
                {
                    _loggerService.Warning($"Animation preview: the props of {path} could not be read ({ex.Message})");
                }
            }

            return read;
        });
        if (_disposed)
        {
            return;
        }

        foreach (var (path, attached) in sceneProps)
        {
            foreach (var (id, motion, template, record, bone, playback, clips, windows) in attached)
            {
                var entity = template ?? ItemEntity(record);
                if (entity == null) continue;
                var entry = bone is null ? entity : $"{entity} @ {bone}";
                foreach (var clip in clips)
                {
                    windows.TryGetValue(clip, out var times);
                    // A weapon left equipped elsewhere in the scene is weak evidence. Keep explicit
                    // timed attachments, including genuine weapon transitions in the current section.
                    if (times is null && drinks.TryGetValue(clip, out var hints) &&
                        hints.Any(h => h.ConflictsWithCarriedItem(bone ?? s_propBones[0], record, record == template ? null : ItemTypeOf(record))))
                    {
                        continue;
                    }
                    var when = times is null ? "carried from another section" :
                        string.Join(", ", times.Select(t => $"{t.From:0.##}–{t.To:0.##} s"));
                    var source = $"{record} ({Path.GetFileName(path)}, {playback}, prop {id}, {when})";
                    if (motion is { Attached: true } && motion.Bones != Motion.Rigid.Bones) source = $"Synchronized · {source}";
                    if (motion is { Attached: false })
                    {
                        found.Add(new FoundProp(entry, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { clip },
                            $"Synchronized · {source}", windows, motion, SceneId: id));
                        continue;
                    }
                    external.Add((clip, bone ?? s_propBones[0], new AnimationPropCandidate(entry, source, path + "|" + playback, times, id, motion, record)));
                }
            }
        }

        // A standalone clip has no quest state. Never combine mutually exclusive uses of its slot.
        _alternatives.Clear();
        foreach (var group in external.GroupBy(e => (e.Clip.ToUpperInvariant(), e.Slot.ToUpperInvariant())))
        {
            var (clip, slot, _) = group.First();
            var choices = group.Select(e => e.Candidate).ToList();
            var claimed = !slots.Unclaimed([clip], slot).Any();
            if (claimed || AnimationPropCandidate.Ambiguous(choices))
            {
                if (!_alternatives.TryGetValue(clip, out var options))
                {
                    _alternatives[clip] = options = [];
                }
                var reason = claimed ? "Slot already assigned" : "Multiple possible props";
                options.AddRange(choices.Select(c => $"{reason} · {c.Source}{Environment.NewLine}{c.Entry}"));
                continue;
            }

            foreach (var choice in choices.DistinctBy(c => (c.Entry.ToUpperInvariant(), c.Instance)))
            {
                var timing = choice.Windows is { } times
                    ? new Dictionary<string, List<(double From, double To)>>(StringComparer.OrdinalIgnoreCase) { [clip] = times }
                    : null;
                found.Add(new FoundProp(choice.Entry, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { clip }, choice.Source, timing, choice.Motion, choice.Instance, choice.ItemRecord));
            }
        }

        foreach (var (clip, hints) in drinks)
        {
            bool Claimed(string bone) =>
                external.Any(e => string.Equals(e.Clip, clip, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.Slot, bone, StringComparison.OrdinalIgnoreCase)) ||
                found.Any(f => (f.Clips is null || f.Clips.Contains(clip)) &&
                    string.Equals(HandOfEntry(f.Entry), bone, StringComparison.OrdinalIgnoreCase));

            foreach (var hint in AnimationDrinkProp.Unclaimed(hints, Claimed))
            {
                var record = hint.Record;
                var entity = ItemEntity(record);
                if (entity == null)
                {
                    record = record.Replace("Items.", "Items.crowd_", StringComparison.Ordinal);
                    entity = ItemEntity(record);
                }
                if (entity == null)
                {
                    notes.Add($"{clip}: could not resolve {hint.Record} for {hint.Bone} (estimated).");
                    continue;
                }
                var intervals = string.Join(", ", hint.Windows.Select(t => $"{t.From:0.##}–{t.To:0.##} s"));
                Add(entity, hint.Bone, $"{record} (estimated from clip name / audio, {intervals})", [clip],
                    new Dictionary<string, List<(double From, double To)>>(StringComparer.OrdinalIgnoreCase)
                    {
                        [clip] = hint.Windows
                    }, record);
            }
        }

        var missing = items.Where(i => !foundIds.Contains(i)).ToList();
        if (missing.Count > 0)
        {
            notes.Add($"{string.Join(", ", missing)}: no workspot playing this file has it as a prop");
        }

        // 5. nothing found (crowd locomotion: the crowd system hands out the item): a guess from the animset's tags,
        // "cigarette" -> the item record named after it, for all its animations
        if (found.Count == 0 && _alternatives.Count == 0)
        {
            foreach (var tag in _animSet.Tags.Tags.Select(t => t.GetResolvedText()).OfType<string>())
            {
                if (s_genericTags.Contains(tag) || ItemRecordNamed(tag) is not { } record || ItemEntity(record) is not { } entity)
                {
                    continue;
                }

                Add(entity, null, $"{record}: {Path.GetFileName(entity)} (a guess from the animset's tag \"{tag}\")", null, itemRecord: record);
                break;
            }
        }

        // 6. the animations that hold a weapon (2h_rifle, pistol...) and have nothing yet: the character's own weapon,
        // as a quest's "primary weapon" node equips it (Character.<name>.primaryEquipment -> its items)
        var armed = Clips.Where(c => HoldsWeapon(c.Name) && !_alternatives.ContainsKey(c.Name) && !found.Any(f => f.Clips is null || f.Clips.Contains(c.Name)))
            .Select(c => c.Name)
            .ToList();
        if (armed.Count > 0 && CharacterName() is { } character)
        {
            var weapons = CharacterWeapons(character).ToList();
            if (weapons.Count == 0)
            {
                notes.Add($"no weapon found for {character} in the TweakDB");
            }

            // per kind of weapon the names ask for (a pistol animation gets a handgun, not the sniper rifle): the
            // character's first weapon of that kind with its own looks (not the bare weapon_root every weapon's
            // entityName points at)
            List<IGrouping<string, string>> groups = weapons.Count == 0
                ? []
                : armed.GroupBy(name => WeaponKindOf(name)!.Value.Word).ToList();
            foreach (var group in groups)
            {
                var kind = s_weaponKinds.First(k => k.Word == group.Key);
                var ofKind = weapons
                    .Where(w => kind.Types.Length == 0 || (ItemTypeOf(w.Weapon) is { } type && kind.Types.Contains(type)))
                    .ToList();
                var weapon = ofKind.FirstOrDefault(w => ItemLooks(w.Weapon) is not null);
                if (weapon.Weapon is not null && ItemLooks(weapon.Weapon) is { } entity)
                {
                    Add(entity, null, $"{weapon.Weapon}: {Path.GetFileName(entity)} (a guess: {weapon.Record}'s {kind.Word})", group, itemRecord: weapon.Weapon);
                }
                else if (ofKind.Count == 0)
                {
                    var own = string.Join(", ", weapons.Select(w => $"{w.Weapon} ({ItemTypeOf(w.Weapon) ?? "?"})").Distinct());
                    notes.Add($"{group.Key} animations: {character} has no {kind.Word} in the TweakDB, only {own}");
                }
                else
                {
                    notes.Add(string.Join(", ", ofKind.Select(w => w.Weapon).Distinct().Select(w => $"{w}: {WhyNoLooks(w)}")));
                }
            }
        }

        _foundProps = found;
        _hiddenProps.Clear();
        _toggleClip = null;
        PropToggles = [];
        _propNotes = notes;
        UpdatePropsSource();
        if (found.Count > 0)
        {
            _ = BuildBodyAsync();
        }
    }

    /// <summary>The animations a workspot plays: its clips, idles and exits.</summary>
    /// <summary>A workspot's containers by their idle animation: the clips played under each (the idle held between).</summary>
    private static Dictionary<string, HashSet<string>> WorkspotIdleClips(workWorkspotTree tree)
    {
        var byIdle = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        Visit(tree.RootEntry.Chunk, null, 0);
        return byIdle;

        void Visit(workIEntry? entry, string? idle, int depth)
        {
            if (entry is null || depth > 32)
            {
                return;
            }

            if (entry is workAnimClip clip && idle is not null && clip.AnimName.GetResolvedText() is { Length: > 0 } clipName)
            {
                if (!byIdle.TryGetValue(idle, out var clips))
                {
                    byIdle[idle] = clips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }

                clips.Add(clipName);
            }

            if (entry is workIContainerEntry container)
            {
                var own = container.IdleAnim.GetResolvedText();
                var inner = own is { Length: > 0 } && own != "None" ? own : idle;
                foreach (var child in container.List)
                {
                    Visit(child.Chunk, inner, depth + 1);
                }
            }
        }
    }

    private static HashSet<string> WorkspotClips(workWorkspotTree tree)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Visit(tree.RootEntry.Chunk, 0);
        return names;

        void Visit(workIEntry? entry, int depth)
        {
            if (entry is null || depth > 32)
            {
                return;
            }

            switch (entry)
            {
                case workAnimClip clip:
                    names.Add(clip.AnimName.GetResolvedText() ?? "");
                    break;
                case workExitAnim exit:
                    names.Add(exit.AnimName.GetResolvedText() ?? "");
                    names.Add(exit.IdleAnim.GetResolvedText() ?? "");
                    break;
            }

            if (entry is workIContainerEntry container)
            {
                names.Add(container.IdleAnim.GetResolvedText() ?? "");

                foreach (var child in container.List)
                {
                    Visit(child.Chunk, depth + 1);
                }
            }
        }
    }

    /// <summary>
    /// A scene's props attached (AttachPropToPerformer) and items equipped (EquipItemToPerformer: a weapon, as Panam's
    /// pistol in q104_05_av_debris) to a performer that plays clips of this file: their record, the slot's bone, those clips, and per clip when it is held. In a section, a prop is held from
    /// its attach to the next event moving it (attached elsewhere, to the world or a node); that stretch of the scene,
    /// within the clip's play event, is a window in the clip's own time (clipFront + scene time / stretch). Each prop on
    /// its own (q103_15_roadhouse_bar has four bottles of one record): one a section puts down first was carried in,
    /// held from the start until then, in the slot its performer carries it in elsewhere; one a section leaves in a
    /// performer's hand and the clips' section does not move: held all along, when <paramref name="holdOn"/> (the
    /// scene's own animations).
    /// </summary>
    private List<SceneAttachment>
        ScenePropsOf(scnSceneResource scene, HashSet<string> clipNames, bool holdOn, string path)
    {
        var records = scene.Props
            .Where(p => Record(p.SpecPropRecordId) is not null)
            .GroupBy(p => (uint)p.PropId.Id)
            .ToDictionary(g => g.Key, g => Record(g.First().SpecPropRecordId)!);

        var templates = new Dictionary<uint, string>();
        var motions = new Dictionary<(int Section, uint Id, string Clip, double Start), Motion>();
        if (holdOn)
        {
            try
            {
                templates = SceneEntities(scene, path);
                foreach (var (id, entity) in templates) records.TryAdd(id, entity);
            }
            catch (Exception ex)
            {
                _loggerService.Warning($"Animation preview: sector lookup for {path} failed ({ex.Message})");
            }
            try
            {
                motions = SceneMotions(scene, clipNames);
            }
            catch (Exception ex)
            {
                _loggerService.Warning($"Animation preview: synchronized props for {path} failed ({ex.Message})");
            }
        }

        // Keep each playback separate across sections, performers and clip start times.
        var result = new Dictionary<(uint Id, Motion? Motion, string Record, string Bone, string Playback), (HashSet<string> Clips, Dictionary<string, List<(double, double)>> Windows)>();
        (HashSet<string> Clips, Dictionary<string, List<(double, double)>> Windows) Entry(uint id, Motion? motion, string record, string bone, string playback)
        {
            if (!result.TryGetValue((id, motion, record, bone, playback), out var entry))
            {
                result[(id, motion, record, bone, playback)] = entry = (new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                    new Dictionary<string, List<(double, double)>>(StringComparer.OrdinalIgnoreCase));
            }

            return entry;
        }

        var sectionEvents = (scene.SceneGraph.Chunk?.Graph.Select(h => h.Chunk) ?? []).OfType<scnSectionNode>()
            .Select(n => n.Events.Select(e => e.Chunk).OfType<scnSceneEvent>().ToList())
            .ToList();

        // the items a scene equips (a weapon: EquipItemToPerformer, Items.Preset_...), followed like props: one per
        // performer and item, after the props' ids
        var items = new Dictionary<(uint Performer, string Item), uint>();
        var itemSlots = new Dictionary<uint, string>();
        foreach (var equip in sectionEvents.SelectMany(e => e).OfType<scneventsEquipItemToPerformer>())
        {
            if (Record(equip.ItemId) is { } item && !items.ContainsKey(((uint)equip.PerformerId.Id, item)))
            {
                var key = 0x80000000u + (uint)items.Count;
                items[((uint)equip.PerformerId.Id, item)] = key;
                records[key] = item;
                itemSlots[key] = SlotBone(equip.SlotId) ?? "";
            }
        }

        IEnumerable<(uint Prop, uint? Performer, string Bone, double Time)> MovesOf(scnSceneEvent e)
        {
            var time = (double)(uint)e.StartTime;
            switch (e)
            {
                case scneventsAttachPropToPerformer a:
                    yield return ((uint)a.PropId.Id, (uint)a.PerformerId.Id, SlotBone(a.Slot.GetResolvedText()) ?? "", time);
                    break;
                case scneventsAttachPropToWorld w:
                    yield return ((uint)w.PropId.Id, null, "", time);
                    break;
                case scneventsAttachPropToNode n:
                    yield return ((uint)n.PropId.Id, null, "", time);
                    break;
                case scneventsEquipItemToPerformer equip when Record(equip.ItemId) is { } item &&
                                                              items.TryGetValue(((uint)equip.PerformerId.Id, item), out var key):
                    yield return (key, (uint)equip.PerformerId.Id, SlotBone(equip.SlotId) ?? itemSlots[key], time);
                    break;
                case scneventsUnequipItemFromPerformerByItem byItem when Record(byItem.ItemId) is { } item &&
                                                                         items.TryGetValue(((uint)byItem.PerformerId.Id, item), out var key):
                    yield return (key, null, "", time);
                    break;
                case scneventsUnequipItemFromPerformer bySlot:
                {
                    // whatever that performer holds in the slot
                    var slot = SlotBone(bySlot.SlotId);
                    foreach (var ((performer, _), key) in items)
                    {
                        if (performer == (uint)bySlot.PerformerId.Id && (slot is null || itemSlots[key] == slot))
                        {
                            yield return (key, null, "", time);
                        }
                    }

                    break;
                }
            }
        }

        // the props' moves per section in time order: attached to a performer's slot, or elsewhere (null)
        var sections = sectionEvents
            .Select(events => (Events: events, Moves: events.SelectMany(MovesOf).OrderBy(m => m.Time).ToList()))
            .ToList();

        // the items the scene's quest nodes equip / unequip (questEquipItemNodeDefinition: Panam's pistol in
        // q104_05_av_debris), each a section of its own with that one move
        foreach (var moves in QuestEquipMoves(scene, items, itemSlots, records))
        {
            sections.Add((new List<scnSceneEvent>(), moves));
        }

        // where a section leaves a prop in a performer's hand (its last move there attaches it): the slots it is
        // carried on into other sections
        var kept = new Dictionary<(uint Prop, uint Performer), List<string>>();
        foreach (var (_, moves) in sections)
        {
            foreach (var last in moves.GroupBy(m => m.Prop).Select(g => g.Last()))
            {
                if (last.Performer is { } holder)
                {
                    if (!kept.TryGetValue((last.Prop, holder), out var bones))
                    {
                        kept[(last.Prop, holder)] = bones = [];
                    }

                    bones.Add(last.Bone);
                }
            }
        }

        // the slot a prop is carried in by that performer: the one most sections leave it in
        string? CarriedBone(uint prop, uint performer) =>
            kept.TryGetValue((prop, performer), out var bones)
                ? bones.GroupBy(b => b).OrderByDescending(g => g.Count()).First().Key
                : null;

        var sectionNumber = 0;
        List<scneventsAttachPropToPerformer> attachments = [];
        void AddWindow(uint id, string record, string bone, (uint Performer, string Clip, double Start, double Duration, double Front, double Stretch) play,
            double from, double to, Motion? motion = null)
        {
            if (motion == null && bone.Length > 0)
            {
                if (motions.TryGetValue((sectionNumber, id, play.Clip, play.Start), out var local) && local.Attached)
                    motion = local;
                var attach = attachments.FirstOrDefault(a => (uint)a.PropId.Id == id &&
                    (uint)a.PerformerId.Id == play.Performer && (uint)a.StartTime == from);
                if (attach != null && (Enums.scnOffsetMode)attach.OffsetMode == Enums.scnOffsetMode.useCustomOffset)
                {
                    var offset = OffsetOf(attach.CustomOffsetPos, attach.CustomOffsetRot);
                    if (!offset.IsIdentity) motion = (motion ?? Motion.Rigid) with { Offset = offset };
                }
            }
            var playback = $"section #{sectionNumber}, performer {play.Performer}, start {play.Start} ms";
            var start = Math.Max(from, play.Start);
            var end = Math.Min(to, play.Start + play.Duration);
            if (motion == null && double.IsInfinity(from) && double.IsInfinity(to))
            {
                // held all through the section: all along, no window
                Entry(id, motion, record, bone, playback).Clips.Add(play.Clip);
                return;
            }

            if (end <= start)
            {
                // held before or after the clip plays, not while (mq301_03_delivery's lighter, put in the hand after
                // the cigarette clip): not in it, rather than held all along for want of a window
                return;
            }

            var entry = Entry(id, motion, record, bone, playback);
            entry.Clips.Add(play.Clip);

            if (!entry.Windows.TryGetValue(play.Clip, out var windows))
            {
                entry.Windows[play.Clip] = windows = [];
            }

            windows.Add((play.Front + ((start - play.Start) / (play.Stretch * 1000)),
                play.Front + ((end - play.Start) / (play.Stretch * 1000))));
        }

        foreach (var (events, moves) in sections)
        {
            sectionNumber++;
            // the clips of this file played here: who, which, when (ms) and how (clipFront s, stretch)
            var plays = events.OfType<scnPlaySkAnimEvent>()
                .SelectMany(play => (play.AnimName.Chunk?.Unk1.Select(n => n.GetResolvedText()).OfType<string>() ?? [])
                    .Where(clipNames.Contains)
                    .Select(name => (Performer: (uint)play.Performer.Id, Clip: name, Start: (double)(uint)play.StartTime,
                        Duration: (double)(uint)play.Duration, Front: (double)(float)play.AnimData.Basic.ClipFront,
                        Stretch: (float)play.AnimData.Basic.Stretch is var stretch and > 0.001f ? stretch : 1.0)))
                .ToList();
            if (plays.Count == 0)
            {
                continue;
            }

            attachments = events.OfType<scneventsAttachPropToPerformer>().ToList();
            var movedHere = new HashSet<uint>();
            var animated = new HashSet<(uint Id, string Clip, double Start)>();
            foreach (var play in plays)
            {
                foreach (var (key, motion) in motions)
                {
                    if (motion.Attached || key.Section != sectionNumber || key.Start != play.Start || key.Clip != play.Clip ||
                        !records.TryGetValue(key.Id, out var model)) continue;
                    animated.Add((key.Id, key.Clip, key.Start));
                    movedHere.Add(key.Id);
                    AddWindow(key.Id, model, "", play, play.Start, play.Start + play.Duration, motion);
                }
            }
            foreach (var group in moves.GroupBy(m => m.Prop))
            {
                movedHere.Add(group.Key);
                if (!records.TryGetValue(group.Key, out var record))
                {
                    continue;
                }

                var list = group.ToList();

                // its first move here puts it down: carried in from another section until then, in the slot its
                // performer carries it in (a performer who never held it does not get it)
                // (a prop several performers carry, the detonator passed between Panam and V in q104_02_av_shotdown:
                // only the one whose animation holds it in that hand)
                if (list[0].Performer is null)
                {
                    var holders = kept.Keys.Count(k => k.Prop == group.Key);
                    foreach (var play in plays)
                    {
                        if (!animated.Contains((group.Key, play.Clip, play.Start)) &&
                            CarriedBone(group.Key, play.Performer) is { } carried &&
                            (holders <= 1 || AnimationPropSlots.HandFits(play.Clip, carried) == true ||
                             motions.ContainsKey((sectionNumber, group.Key, play.Clip, play.Start))))
                        {
                            AddWindow(group.Key, record, carried, play, double.NegativeInfinity, list[0].Time);
                        }
                    }
                }

                for (var k = 0; k < list.Count; k++)
                {
                    if (list[k].Performer is not { } performer)
                    {
                        continue;
                    }

                    var to = k + 1 < list.Count ? list[k + 1].Time : double.PositiveInfinity;
                    foreach (var play in plays.Where(p => p.Performer == performer))
                    {
                        if (animated.Contains((group.Key, play.Clip, play.Start))) continue;
                        AddWindow(group.Key, record, list[k].Bone, play, list[k].Time, to);
                    }
                }
            }

            // not moved here but left in a performer's hand elsewhere: held all along, in a scene's own animations;
            // in a shared file's (played all over the scene) only a weapon of the kind the animation names, or a prop
            // in the hand the animation names (panam__sit_car__lh_telescopic_sight__01__to__...: the scope, left)
            foreach (var ((prop, holder), _) in kept)
            {
                if (movedHere.Contains(prop) || !records.TryGetValue(prop, out var record))
                {
                    continue;
                }

                foreach (var play in plays.Where(p => p.Performer == holder))
                {
                    if (CarriedBone(prop, holder) is { } carried &&
                        (holdOn || WeaponFits(record, play.Clip) || AnimationPropSlots.HandFits(play.Clip, carried) == true))
                    {
                        AddWindow(prop, record, carried, play, double.NegativeInfinity, double.PositiveInfinity);
                    }
                }
            }
        }

        return Results();

        List<SceneAttachment> Results() =>
            result
                .Select(r => new SceneAttachment(r.Key.Id, r.Key.Motion, templates.GetValueOrDefault(r.Key.Id),
                    r.Key.Record, r.Key.Bone.Length > 0 ? r.Key.Bone : null, r.Key.Playback, r.Value.Clips,
                    r.Value.Windows.ToDictionary(w => w.Key, w => w.Value.Select(v => (From: v.Item1, To: v.Item2)).ToList(),
                        StringComparer.OrdinalIgnoreCase)))
                .ToList();
    }

    /// <summary>The .workspot and .scene files that use the .anims file; null without the database.</summary>
    private (List<string> Workspots, List<string> Scenes)? UserPaths(string animsPath)
    {
        if (DbUsers(animsPath) is not { } paths)
        {
            return null;
        }

        return (
            paths.Where(p => p.EndsWith(".workspot", StringComparison.OrdinalIgnoreCase)).Take(MaxWorkspots).ToList(),
            paths.Where(p => p.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)).Take(MaxScenes).ToList());
    }

    /// <summary>Whether an item is a weapon of the kind an animation's name says is held (pistol: a Wea_Handgun).</summary>
    private static bool WeaponFits(string record, string clip) =>
        WeaponKindOf(clip) is { } kind &&
        ItemTypeOf(record) is { } type &&
        (kind.Types.Length == 0 ? type.StartsWith("Wea_", StringComparison.Ordinal) : kind.Types.Contains(type));

    /// <summary>
    /// The moves of the items a scene's quest nodes equip and unequip, one list per node: questEquipItemNodeDefinition
    /// to the performer its entity reference names (#panam: the actor Panam), questCharacterManagerCombat_EquipWeapon
    /// to the player (it names no one), or away from them. New items get keys after the ones there are.
    /// </summary>
    private static List<List<(uint Prop, uint? Performer, string Bone, double Time)>> QuestEquipMoves(scnSceneResource scene,
        Dictionary<(uint Performer, string Item), uint> items, Dictionary<uint, string> itemSlots, Dictionary<uint, string> records)
    {
        // a scene's performer ids: its actor's id * 256 + 1 (Panam, actor 0: 1; the pilot, actor 1: 257)
        var actors = scene.Actors.Select(a => (Name: (string?)a.ActorName ?? "", Performer: ((uint)a.ActorId.Id << 8) | 1))
            .Concat(scene.PlayerActors.Select(a => (Name: (string?)a.PlayerName ?? "", Performer: ((uint)a.ActorId.Id << 8) | 1)))
            .Where(a => a.Name.Length > 0)
            .ToList();
        var players = scene.PlayerActors.Select(a => ((uint)a.ActorId.Id << 8) | 1).ToList();

        uint? PerformerOf(questEquipItemNodeDefinition node, questEquipItemParams parameters)
        {
            if (parameters.IsPlayer)
            {
                return players.Count > 0 ? players[0] : null;
            }

            if (node.EntityReference?.Chunk?.EntityReference is not { } reference)
            {
                return null;
            }

            // its names (panam, pilot) or node ref (#panam), as the actor's name or its end (AV_pilot)
            var names = reference.Names.Select(n => n.GetResolvedText())
                .Append(reference.Reference.GetResolvedText()?.TrimStart('#'))
                .OfType<string>()
                .Where(n => n.Length > 0 && n != "None")
                .ToList();
            foreach (var name in names)
            {
                foreach (var actor in actors)
                {
                    if (actor.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                        actor.Name.EndsWith("_" + name, StringComparison.OrdinalIgnoreCase))
                    {
                        return actor.Performer;
                    }
                }
            }

            return null;
        }

        var result = new List<List<(uint Prop, uint? Performer, string Bone, double Time)>>();
        var questNodes = (scene.SceneGraph.Chunk?.Graph.Select(h => h.Chunk) ?? []).OfType<scnQuestNode>()
            .Select(n => n.QuestNode?.Chunk)
            .ToList();
        var nodes = new List<(uint Performer, bool Equip, string? Item, string? Slot)>();
        foreach (var node in questNodes)
        {
            switch (node)
            {
                case questEquipItemNodeDefinition equipNode when equipNode.Params?.Chunk is { } parameters &&
                                                                PerformerOf(equipNode, parameters) is { } performer:
                    nodes.Add((performer, (Enums.questNodeType)parameters.Type == Enums.questNodeType.Equip,
                        Record(parameters.ItemId), SlotBone(parameters.SlotId)));
                    break;

                // the player's weapon (it names no one: V), as the personal link in q104_05_av_debris
                case questCharacterManagerNodeDefinition
                {
                    Type.Chunk: questCharacterManagerCombat_NodeType { Subtype.Chunk: questCharacterManagerCombat_EquipWeapon weapon },
                } when players.Count > 0:
                    nodes.Add((players[0], weapon.Equip, Record(weapon.WeaponID), SlotBone(weapon.SlotID)));
                    break;
            }
        }

        foreach (var (performer, equip, item, slot) in nodes)
        {
            if (equip)
            {
                if (item is null)
                {
                    continue;
                }

                if (!items.TryGetValue((performer, item), out var key))
                {
                    key = 0x80000000u + (uint)items.Count;
                    items[(performer, item)] = key;
                    records[key] = item;
                    itemSlots[key] = slot ?? "";
                }

                result.Add([(key, performer, slot ?? itemSlots[key], 0)]);
            }
            else
            {
                // by item, else whatever the performer holds in the slot (or anywhere)
                result.Add(items
                    .Where(i => i.Key.Performer == performer &&
                                (item is not null ? i.Key.Item == item : slot is null || itemSlots[i.Value] == slot))
                    .Select(i => (i.Value, (uint?)null, "", 0.0))
                    .ToList());
            }
        }

        return result;
    }

    /// <summary>
    /// The game files that use this one, by the resources database (red.db), in path order; null without the database.
    /// Without the old cuts of scenes the game keeps beside them (...\versions\gold\, ...\versions\patch1_2\): a shared
    /// file such as panam__transitions.anims has 110 of its 171 users there, which crowded the current scenes out.
    /// </summary>
    private List<string>? DbUsers(string path)
    {
        using var db = new RedDBContext();
        if (!File.Exists(db.DbPath) || db.Files is null)
        {
            return null;
        }

        ulong hash = (ResourcePath)path;
        return db.Files.Include("Uses")
            .Where(f => f.Uses != null && f.Uses.Any(u => u.Hash == hash))
            .Select(f => f.Hash)
            .ToList()
            .Select(h => _archiveManager.Lookup(h, ArchiveManagerScope.Everywhere))
            .Where(f => f.HasValue)
            .Select(f => f.Value.FileName)
            .Where(n => !n.Contains(@"\versions\", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>A file's root, null when it cannot be read.</summary>
    private RedBaseClass? TryRead(string path)
    {
        try
        {
            return Parent.GetFileFromDepotPathOrCache(path)?.RootChunk;
        }
        catch (Exception ex)
        {
            _loggerService.Warning($"Animation preview: {path} could not be read ({ex.Message})");
            return null;
        }
    }

    /// <summary>
    /// The words of animation names that say a weapon is held, the first matching one wins (shotgun before gun, sniper
    /// before rifle), and the item types (ItemType.Wea_...) each takes; none: any weapon.
    /// </summary>
    private static readonly (string Word, string[] Types)[] s_weaponKinds =
    [
        ("sniper", ["Wea_SniperRifle", "Wea_PrecisionRifle"]),
        ("shotgun", ["Wea_Shotgun", "Wea_ShotgunDual"]),
        ("smg", ["Wea_SubmachineGun"]),
        ("revolver", ["Wea_Revolver", "Wea_Handgun"]),
        ("pistol", ["Wea_Handgun", "Wea_Revolver"]),
        ("handgun", ["Wea_Handgun", "Wea_Revolver"]),
        ("rifle", ["Wea_Rifle", "Wea_SniperRifle", "Wea_PrecisionRifle", "Wea_LightMachineGun"]),
        ("katana", ["Wea_Katana", "Wea_LongBlade", "Wea_Sword"]),
        ("knife", ["Wea_Knife", "Wea_ShortBlade"]),
        ("blade", ["Wea_Katana", "Wea_LongBlade", "Wea_Sword", "Wea_Knife", "Wea_ShortBlade", "Wea_Machete"]),
        ("gun", []),
        ("weapon", []),
    ];

    /// <summary>The kind of weapon an animation's name says is held (panam__stand__2h_pistol_aim__01: pistol), else null.</summary>
    private static (string Word, string[] Types)? WeaponKindOf(string name)
    {
        foreach (var kind in s_weaponKinds)
        {
            if (name.Contains(kind.Word, StringComparison.OrdinalIgnoreCase))
            {
                return kind;
            }
        }

        return null;
    }

    /// <summary>Whether an animation's name says a weapon is held (panam__stand__2h_rifle__01).</summary>
    private static bool HoldsWeapon(string name) => WeaponKindOf(name) is not null;

    /// <summary>An item's type without its prefix (Items.Preset_Grad_Panam: Wea_SniperRifle), else null.</summary>
    private static string? ItemTypeOf(string record) =>
        Flat($"{record}.itemType") is TweakDBID type && Record(type) is { } name ? name[(name.LastIndexOf('.') + 1)..] : null;

    /// <summary>
    /// The character the file animates: the folder after main_characters (…\main_characters\panam\…), else the
    /// first part of an animation's name (panam__stand__2h_rifle__01).
    /// </summary>
    private string? CharacterName()
    {
        var folders = Parent.RelativePath.Split('\\');
        var index = Array.FindIndex(folders, f => f.Equals("main_characters", StringComparison.OrdinalIgnoreCase));
        if (index >= 0 && index + 1 < folders.Length - 1)
        {
            return folders[index + 1];
        }

        return Clips.Select(c => c.Name.Split("__")[0])
            .FirstOrDefault(n => n.Length > 2 && !n.Contains('_') && n != "synced");
    }

    /// <summary>A character record's weapons: Character.{name} (any case), its primary then secondary equipment's items.</summary>
    private static IEnumerable<(string Record, string Weapon)> CharacterWeapons(string name)
    {
        var record = Records("Character.").FirstOrDefault(r => r.Equals($"Character.{name}", StringComparison.OrdinalIgnoreCase));
        if (record is null)
        {
            yield break;
        }

        foreach (var equipment in new[] { "primaryEquipment", "secondaryEquipment" })
        {
            if (Flat($"{record}.{equipment}") is TweakDBID group && Record(group) is { } groupName)
            {
                foreach (var item in EquipmentItems(groupName, 0))
                {
                    yield return (record, item);
                }
            }
        }
    }

    /// <summary>The items of an equipment group or item record (NPCEquipmentGroup.equipmentItems, NPCEquipmentItem.item).</summary>
    private static IEnumerable<string> EquipmentItems(string record, int depth)
    {
        if (depth > 3)
        {
            yield break;
        }

        if (Flat($"{record}.item") is TweakDBID item && Record(item) is { } itemName)
        {
            yield return itemName;
        }

        if (Flat($"{record}.equipmentItems") is IEnumerable<TweakDBID> children)
        {
            foreach (var child in children.Select(Record).OfType<string>())
            {
                foreach (var found in EquipmentItems(child, depth + 1))
                {
                    yield return found;
                }
            }
        }
    }

    private static IRedType? Flat(string path)
    {
        try
        {
            return TweakDBService.GetFlat(path);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Why an item record gave no .ent, for the Props note.</summary>
    private string WhyNoEntity(string record)
    {
        try
        {
            if (TweakDBService.GetRecord(record) is null)
            {
                return "not in the TweakDB (not loaded yet? open the Tweak Browser once)";
            }

            return TweakDBService.GetFlat($"{record}.entityName") is CName name && name.GetResolvedText() is { Length: > 0 } entityName
                ? $"its entity name {entityName} is in no entity factory"
                : "it has no entityTemplatePath nor entityName";
        }
        catch (Exception ex)
        {
            return $"the TweakDB could not be read ({ex.Message})";
        }
    }

    /// <summary>
    /// An item's looks: its appearance resource (a weapon: entityName is the bare weapon_root, its looks are the
    /// appearances of w_rifle_sniper__techtronika_grad.app), in the factories or by its file name; with the look the
    /// item wants after a '#' (w_rifle_sniper__techtronika_grad.app#panam).
    /// </summary>
    private static string ModelName(string record) => Flat($"{record}.friendlyName") switch
    {
        CString text => text.ToString(),
        CName name => name.GetResolvedText() ?? "",
        _ => ""
    };

    private string? ItemLooks(string record)
    {
        try
        {
            string? path = null;
            if (TweakDBService.GetFlat($"{record}.appearanceResourceName") is CName looks &&
                looks.GetResolvedText() is { Length: > 0 } name && name != "None")
            {
                path = FactoryEntities().GetValueOrDefault(name) ?? EntityNamed(name);
            }

            // a weapon's appearanceResourceName is a preset (Preset_Grad_Default), its model is in friendlyName
            // (w_rifle_sniper_techtronika_grad -> w_rifle_sniper__techtronika_grad.app: the underscores differ; its
            // parts' .ent files, ..._grad__base1.ent, have a rig and no meshes)
            if (path is null &&
                ModelName(record) is { Length: > 0 } model && model != "None")
            {
                path = AppearanceFileNamed(model) ?? FactoryEntities().GetValueOrDefault(model) ?? EntityNamed(model) ?? EntityLike(model);
            }

            return path is null ? null : $"{path}#{LookOf(record)}";
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The look an item wants: its appearanceName; else its visualTags, as the game picks an appearance of the .app
    /// (Items.Preset_Grad_Panam_Legendary: Panam_Grad -> "tag:Panam_Grad", the .app's "panam"); else the end of its name.
    /// One the resource lacks falls back to its default.
    /// </summary>
    private static string LookOf(string record)
    {
        if (Flat($"{record}.appearanceName") is CName look && look.GetResolvedText() is { Length: > 0 } name && name != "None")
        {
            return name;
        }

        if (Flat($"{record}.visualTags") is IEnumerable<CName> visualTags &&
            visualTags.Select(t => t.GetResolvedText()).OfType<string>().Where(t => t.Length > 0 && t != "None").ToList() is { Count: > 0 } tags)
        {
            return "tag:" + string.Join('+', tags);
        }

        var last = record[(record.LastIndexOf('.') + 1)..];
        return last[(last.LastIndexOf('_') + 1)..];
    }

    /// <summary>The game's .app files by name without underscores, listed once.</summary>
    private static Dictionary<string, string>? s_appearancesByKey;

    /// <summary>The .app named like the model, underscores aside (w_rifle_sniper_techtronika_grad -> w_rifle_sniper__techtronika_grad.app).</summary>
    private string? AppearanceFileNamed(string model)
    {
        if (s_appearancesByKey is null)
        {
            try
            {
                if (_archiveManager.GetGroupedFiles(ArchiveManagerScope.Basegame).TryGetValue(".app", out var files))
                {
                    var byKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var file in files)
                    {
                        byKey.TryAdd(Path.GetFileNameWithoutExtension(file.FileName).Replace("_", "", StringComparison.Ordinal), file.FileName);
                    }

                    s_appearancesByKey = byKey;
                }
            }
            catch (Exception ex)
            {
                _loggerService.Warning($"Animation preview: the game's .app files could not be listed ({ex.Message})");
                return null;
            }
        }

        return s_appearancesByKey?.GetValueOrDefault(model.Replace("_", "", StringComparison.Ordinal));
    }

    /// <summary>The shortest .ent whose name, without underscores, starts with this one's (a model's variants).</summary>
    private string? EntityLike(string name)
    {
        if (EntityNamed(name) is { } exact)
        {
            return exact;
        }

        if (EntityIndex() is not { } entities)
        {
            return null;
        }

        var key = name.Replace("_", "", StringComparison.Ordinal);
        return entities
            .Where(e => e.Key.Replace("_", "", StringComparison.Ordinal).StartsWith(key, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Key.Length)
            .ThenBy(e => e.Key, StringComparer.Ordinal)
            .Select(e => e.Value)
            .FirstOrDefault();
    }

    /// <summary>Why an item has no looks, for the Props note.</summary>
    private static string WhyNoLooks(string record)
    {
        var looks = (Flat($"{record}.appearanceResourceName") as CName?)?.GetResolvedText();
        var model = ModelName(record);
        return $"no .ent for its looks {looks ?? "None"} nor its model {model ?? "None"}";
    }

    /// <summary>An item record's .ent: its looks, its entityTemplatePath, else its entityName in the factories.</summary>
    private string? ItemEntity(string record)
    {
        try
        {
            if (TweakDBService.GetFlat($"{record}.entityTemplatePath") is IRedRef { DepotPath: var template } &&
                template.GetResolvedText() is { Length: > 0 } path)
            {
                return path;
            }

            if (ItemLooks(record) is { } looksPath)
            {
                return looksPath;
            }

            if (TweakDBService.GetFlat($"{record}.entityName") is CName name &&
                name.GetResolvedText() is { Length: > 0 } entityName && entityName != "None")
            {
                return FactoryEntities().GetValueOrDefault(entityName);
            }
        }
        catch (Exception ex)
        {
            // the TweakDB not loaded (yet)
            _loggerService.Warning($"Animation preview: {record} could not be looked up ({ex.Message})");
        }

        return null;
    }

    /// <summary>The game's .ent files by name (without the extension), listed once.</summary>
    private static Dictionary<string, string>? s_entitiesByName;

    /// <summary>Index of entity templates shared by record and sector lookup.</summary>
    private Dictionary<string, string>? EntityIndex()
    {
        if (s_entitiesByName is null)
        {
            try
            {
                if (_archiveManager.GetGroupedFiles(ArchiveManagerScope.Basegame).TryGetValue(".ent", out var files))
                {
                    var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var file in files)
                    {
                        byName.TryAdd(Path.GetFileNameWithoutExtension(file.FileName), file.FileName);
                    }

                    s_entitiesByName = byName;
                }
            }
            catch (Exception ex)
            {
                _loggerService.Warning($"Animation preview: the game's .ent files could not be listed ({ex.Message})");
                return null;
            }
        }

        return s_entitiesByName;
    }

    private string? EntityNamed(string name)
    {
        if (EntityIndex() is not { } entities)
        {
            return null;
        }

        // the name itself, else its variants (w_rifle_sniper__techtronika_grad -> ..._grad__base1.ent), the shortest
        return entities.GetValueOrDefault(name) ??
               entities.Keys.Where(k => k.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase))
                   .OrderBy(k => k.Length)
                   .ThenBy(k => k, StringComparer.Ordinal)
                   .Select(k => entities[k])
                   .FirstOrDefault();
    }

    /// <summary>
    /// The entity factories' names and .ent files: the .csv files listed in factories.csv, each a table whose rows
    /// have a name and an .ent path.
    /// </summary>
    private Dictionary<string, string> FactoryEntities()
    {
        if (s_factoryEntities is { } known)
        {
            return known;
        }

        var entities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // the factories: the ones factories.csv lists, and every .csv in a factories folder (base, ep1)
        var factories = new List<string>();
        if (Parent.GetFileFromDepotPathOrCache(FactoriesList)?.RootChunk is C2dArray list)
        {
            factories.AddRange(list.Data
                .SelectMany(row => row.Select(cell => cell.ToString()))
                .Where(cell => cell.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)));
        }

        try
        {
            if (_archiveManager.GetGroupedFiles(ArchiveManagerScope.Basegame).TryGetValue(".csv", out var csvFiles))
            {
                factories.AddRange(csvFiles
                    .Select(f => f.FileName)
                    .Where(f => f.Contains(@"\factories\", StringComparison.OrdinalIgnoreCase)));
            }
        }
        catch (Exception ex)
        {
            _loggerService.Warning($"Animation preview: the entity factories could not be listed ({ex.Message})");
        }

        foreach (var factory in factories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            C2dArray? table = null;
            try
            {
                table = Parent.GetFileFromDepotPathOrCache(factory)?.RootChunk as C2dArray;
            }
            catch (Exception)
            {
                // not a readable table: skipped
            }

            if (table is null)
            {
                continue;
            }

            foreach (var row in table.Data)
            {
                var cells = row.Select(cell => cell.ToString()).ToList();
                var ent = cells.FirstOrDefault(c => c.EndsWith(".ent", StringComparison.OrdinalIgnoreCase)) ??
                          cells.FirstOrDefault(c => c.EndsWith(".app", StringComparison.OrdinalIgnoreCase));
                if (ent is not null && cells.Count > 0 && cells[0].Length > 0)
                {
                    entities.TryAdd(cells[0], ent);
                }
            }
        }

        // an empty one when nothing was read (no game files yet): read again next time
        if (entities.Count > 0)
        {
            s_factoryEntities = entities;
        }

        return entities;
    }
}
