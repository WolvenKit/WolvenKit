using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WolvenKit.App.Helpers;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

public partial class RDTAnimationPreviewViewModel
{
    private const string AutoPhoto = "Auto (animation name)";
    private const string CustomPhoto = "Custom item";
    private readonly Dictionary<CName, HashSet<string>> _photoMatches = new();
    private PhotoModeProp[] _photoDefinitions = [];
    private readonly Dictionary<string, HashSet<string>> _photoTypes = new(StringComparer.Ordinal);
    private const string Automatic = "Automatic";
    private readonly HashSet<string> _dualConfigs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _automaticItems = new(StringComparer.Ordinal);
    private ILookup<string, string>? _itemsByType;
    private Dictionary<string, string> _models = new(StringComparer.Ordinal);
    private string? _variant;
    private int _indexVersion;
    private bool _indexing;
    private FoundProp? _secondPhotoProp;
    [ObservableProperty] private string[] _photoItems = [];
    private string? _typeFilter;

    private async Task IndexItemsAsync()
    {
        _indexing = true;
        var version = _indexVersion;
        try
        {
            var supported = _photoTypes.Values.SelectMany(types => types).ToHashSet(StringComparer.Ordinal);
            var index = await Task.Run(() => Records("Items.")
                .Select(item => (Item: item, Type: ItemTypeOf(item)))
                .Where(pair => pair.Type != null && supported.Contains(pair.Type))
                .ToLookup(pair => pair.Type!, pair => pair.Item, StringComparer.Ordinal));
            var models = await Task.Run(() => index.SelectMany(group => group).Distinct()
                .ToDictionary(item => item, ModelName, StringComparer.Ordinal));
            if (version != _indexVersion || _disposed) return;
            _models = models;
            _itemsByType = index;
            _typeFilter = null;
            ApplyPhotoMode();
        }
        catch (Exception ex)
        {
            if (version == _indexVersion && !_disposed) PhotoStatus = ex.Message;
        }
        finally
        {
            if (version == _indexVersion) _indexing = false;
        }
    }

    private int _selectionVersion;

    private bool HasPreviewGeometry(string path)
    {
        var (file, look) = SplitLook(path);
        return file.EndsWith(".ent", StringComparison.OrdinalIgnoreCase)
            ? PropEntityMeshes(file, look).Count > 0
            : file.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
                ? PropAppearanceMeshes(file, look).Count > 0
                : FindMesh(file).Mesh != null;
    }

    // Model readers use the document cache. Keep them on the UI thread but yield between probes.
    private async Task FindModelAsync(string config, int version)
    {
        var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        string? match = null;
        await Task.Yield();
        foreach (var item in PhotoItems.Skip(1))
        {
            if (timer.ElapsedMilliseconds >= 12)
            {
                await Task.Delay(1);
                timer.Restart();
            }
            if (_disposed || version != _selectionVersion) return;
            try
            {
                if ((ItemLooks(item) ?? ItemEntity(item)) is not { } path || !tried.Add(path)) continue;
                if (!HasPreviewGeometry(path)) continue;
                match = item;
                break;
            }
            catch (Exception ex)
            {
                _loggerService.Warning($"Cannot preview {item} ({ex.Message})");
            }
        }
        if (_disposed || version != _selectionVersion) return;
        _automaticItems[config] = match;
        ApplyPhotoMode();
    }

    private FoundProp? _photoProp;
    [RelayCommand]
    private void ResetPhotoOffset() => PhotoOffset = default;

    public async Task ApplyPhotoPoseAsync()
    {
        if (IsBusy || SelectedClip is not { } clip || !ReferenceEquals(Parent.Cr2wFile?.RootChunk, _animSet))
            throw new InvalidOperationException("Wait for the animation set to load.");
        if (ActiveHand == null && (!UsePhotoMode || PhotoOffset == default))
            throw new InvalidOperationException("Paste a hand pose or change the attachment offset first.");

        var bytes = ExportPhotoPose();
        if (!PoseAttachmentExport.ApplyVerified(_animSet, clip.Name, bytes))
        {
            // Identical encoded channels need no write. Drop the transient overrides just as on success.
            ClearPosePreview(clip.Name);
            ApplyPhotoMode();
            UpdatePose();
            HandStatus = "Already matches the animation. No changes needed.";
            if (UsePhotoMode) PhotoStatus += " · " + HandStatus;
            return;
        }

        Parent.SetIsDirty(true);
        if (Parent.GetMainFile() is RDTDataViewModel data && data.GetRootChunk() is { } root &&
            !data.DirtyChunks.Contains(root))
            data.DirtyChunks.Add(root);

        ClearPosePreview(clip.Name);
        await LoadAnimationsAsync();
        if (SelectedClip?.Name == clip.Name) HandStatus = $"Applied to {clip.Name}. Use Save or Save As.";
    }

    private void ClearPosePreview(string name)
    {
        _handEdits.Remove(name);
        if (UsePhotoMode) _photoOffsets.Remove(name);
        NotifyOffset();
    }

    private byte[] ExportPhotoPose()
    {
        if (SelectedClip != null && ActiveHand != null && (!UsePhotoMode || PhotoOffset == default) &&
            Parent.GetFileFromDepotPathOrCache(_animSet.Rig.DepotPath)?.RootChunk is animRig targetRig)
        {
            return PoseAttachmentExport.Export(_animSet, SelectedClip.Name, -1, default,
                System.Numerics.Quaternion.Identity, HandExport(targetRig));
        }
        if (!UsePhotoMode || SelectedClip == null || _photoProp == null ||
            !FoundPropsFor(SelectedClip).Contains(_photoProp) ||
            !TryParseProp(_photoProp.Entry, null, out _, out var bone, out _) ||
            Parent.GetFileFromDepotPathOrCache(_animSet.Rig.DepotPath)?.RootChunk is not animRig rig)
        {
            throw new InvalidOperationException("Apply a Photo Mode item and clear conflicting manual mesh entries first.");
        }
        var joint = rig.BoneNames.ToList().FindIndex(n => n.GetResolvedText() == bone);
        if (joint < 0 || !System.Numerics.Matrix4x4.Decompose(PhotoOffset.Matrix, out _, out var q, out var v))
        {
            throw new InvalidOperationException("Missing attachment bone or invalid transform.");
        }
        // Inverse of the preview's game-to-viewer axis conversion.
        return PoseAttachmentExport.Export(_animSet, SelectedClip.Name, joint,
            new(v.X, -v.Z, v.Y), new(q.X, -q.Z, q.Y, q.W), HandExport(rig));
    }

    private bool _changingPhoto;
    [ObservableProperty] private bool _usePhotoMode;
    [ObservableProperty] private string[] _photoOptions = [AutoPhoto, CustomPhoto];
    [ObservableProperty] private string? _photoChoice = AutoPhoto;
    [ObservableProperty] private string _photoItem = "";
    [ObservableProperty] private bool _photoLeft;
    [ObservableProperty] private string _photoStatus = "";

    partial void OnUsePhotoModeChanged(bool value)
    {
        HasFoundProps = !value && _foundProps.Count > 0;
        if (value)
        {
            ReloadPhotoMode();
        }
        else
        {
            ApplyPhotoMode();
        }
    }

    partial void OnPhotoChoiceChanged(string? value)
    {
        if (!_changingPhoto && value != null)
        {
            ApplyPhotoMode();
        }
    }

    partial void OnPhotoItemChanged(string value)
    {
        // Rebuilding the list also changes the editable ComboBox text.
        if (_typeFilter != null && !_changingPhoto && PhotoItems.Contains(value))
            ApplyPhotoMode();
    }

    partial void OnPhotoLeftChanged(bool value)
    {
        if (PhotoChoice == CustomPhoto || _typeFilter != null)
        {
            ApplyPhotoMode();
        }
    }

    [RelayCommand]
    private void UsePhotoItem()
    {
        if (PhotoChoice == CustomPhoto || _typeFilter != null)
        {
            ApplyPhotoMode();
        }
        else
        {
            PhotoChoice = CustomPhoto;
        }
    }

    [RelayCommand]
    private void ReloadPhotoMode()
    {
        _photoMatches.Clear();
        _photoTypes.Clear();
        _dualConfigs.Clear();
        _automaticItems.Clear();
        _indexVersion++;
        _indexing = false;
        _itemsByType = null;
        _typeFilter = null;
        PhotoItems = [];
        if (Flat("photo_mode.poseItems.poseItemsDefinitions") is IEnumerable<CString> lines)
        {
            foreach (var line in lines)
            {
                var fields = line.ToString().Split([':', '='], 3);
                if (fields.Length == 3 && fields[1] is "AcceptItemType" or "AcceptDualWieldItemType")
                {
                    if (!_photoTypes.TryGetValue(fields[0], out var types))
                    {
                        _photoTypes[fields[0]] = types = new(StringComparer.Ordinal);
                    }
                    if (fields[1] == "AcceptDualWieldItemType") _dualConfigs.Add(fields[0]);
                    types.UnionWith(fields[2].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                }
            }
        }
        _photoDefinitions = Flat("photo_mode.poseItems.poseItemsDefinitions") is IEnumerable<CString> definitions
            ? definitions.Select(d => PhotoModeProp.Parse(d.ToString())).OfType<PhotoModeProp>().Distinct().ToArray()
            : [];

        // Character lists store literal record names, including IDs absent from the hash dictionary.
        var listed = new[] { "photo_mode.character.malePoses", "photo_mode.character.femalePoses" }
            .SelectMany(path => Flat(path) is IEnumerable<CString> names
                ? names.Select(name => name.ToString()) : Enumerable.Empty<string>());
        foreach (var pose in Records("PhotoModePoses.").Concat(listed).Distinct(StringComparer.Ordinal))
        {
            if (Flat($"{pose}.animationName") is CName animation &&
                Flat($"{pose}.acceptedWeaponConfig") is CName config)
            {
                if (!_photoMatches.TryGetValue(animation, out var matches))
                {
                    _photoMatches[animation] = matches = new(StringComparer.Ordinal);
                }

                matches.Add(config.GetResolvedText() ?? $"0x{(ulong)config:X}");
            }
        }

        var previous = PhotoChoice;
        _changingPhoto = true;
        try
        {
            PhotoOptions = [AutoPhoto, CustomPhoto, .. _photoDefinitions.Select(d => d.Config).Distinct().Order(StringComparer.Ordinal), .. _photoTypes.Keys.Order(StringComparer.Ordinal)];
            PhotoChoice = previous != null && PhotoOptions.Contains(previous) ? previous : AutoPhoto;
        }
        finally
        {
            _changingPhoto = false;
        }

        ApplyPhotoMode();
    }

    private void ApplyPhotoMode()
    {
        ResolvePhotoProp();
        UpdatePropSlots();
    }

    private void ResolvePhotoProp()
    {
        _selectionVersion++;
        ResolvePhotoSelection();
        if (_typeFilter == null && PhotoItems.Length > 0)
        {
            PhotoItems = [];
            PhotoItem = "";
        }
    }

    private void ResolvePhotoSelection()
    {
        var previousType = _typeFilter;
        var previousVariant = _variant;
        _variant = null;
        _typeFilter = null;
        _secondPhotoProp = null;
        _photoProp = null;
        PhotoStatus = "";
        if (!UsePhotoMode || SelectedClip is not { } clip)
        {
            return;
        }

        var choice = PhotoChoice;
        var preferred = new HashSet<string>(StringComparer.Ordinal);
        if (choice == AutoPhoto && _photoMatches.TryGetValue(clip.Name, out var matches))
        {
            if (matches.Count != 1)
            {
                PhotoStatus = "Choose a configuration: " + string.Join(", ", matches);
                return;
            }
            choice = matches.Single();
        }
        else if (choice == AutoPhoto)
        {
            var parts = clip.Name.Split("__", 2, StringSplitOptions.None);
            var separator = parts.Length == 2 ? parts[1].IndexOf('_') : -1;
            if (separator <= 0 || _photoTypes.Count == 0 ||
                !Clips.Any(c => c.Name.StartsWith(parts[0] + "__", StringComparison.Ordinal) &&
                    _photoMatches.ContainsKey(c.Name)))
            {
                PhotoStatus = _photoDefinitions.Length == 0
                    ? "No definitions. Open Tweak Browser, then reload."
                    : "No matching Photo Mode pose. Select a config or enter an item.";
                return;
            }
            if (_itemsByType == null)
            {
                PhotoStatus = "Indexing TweakDB items…";
                if (!_indexing) _ = IndexItemsAsync();
                return;
            }

            var suffix = parts[1][(separator + 1)..];
            var best = 0;
            foreach (var (record, model) in _models)
            {
                var score = PhotoModeProp.VariantScore(suffix, record, model);
                if (score == 0 || score < best) continue;
                if (score > best) preferred.Clear();
                best = score;
                preferred.Add(record);
            }
            var types = preferred.Select(ItemTypeOf).OfType<string>().Distinct().ToArray();
            var family = parts[0] + "__" + parts[1][..separator];
            var familyConfigs = Clips.Select(c => c.Name)
                .Where(name => name == family || name.StartsWith(family + "_", StringComparison.Ordinal))
                .SelectMany(name => _photoMatches.TryGetValue(name, out var configs) ? configs : Enumerable.Empty<string>())
                .ToHashSet(StringComparer.Ordinal);
            var candidates = _photoTypes.Where(pair => !_dualConfigs.Contains(pair.Key) &&
                (types.Length == 0 ? familyConfigs.Contains(pair.Key) : types.All(pair.Value.Contains)))
                .Select(pair => pair.Key).ToArray();
            var related = candidates.Where(familyConfigs.Contains).ToArray();
            if (related.Length == 1) candidates = related;
            if (candidates.Length != 1)
            {
                PhotoStatus = "No unique model match. Choose a configuration.";
                return;
            }
            choice = candidates[0];
            _variant = clip.Name;
        }

        PhotoModeProp prop;
        if (choice != null && _photoTypes.TryGetValue(choice, out var allowed))
        {
            if (_itemsByType == null)
            {
                PhotoStatus = "Indexing TweakDB items…";
                if (!_indexing) _ = IndexItemsAsync();
                return;
            }
            if (previousType != choice || previousVariant != _variant)
            {
                PhotoItems = [Automatic, .. allowed.SelectMany(t => _itemsByType[t])
                    .Distinct(StringComparer.Ordinal).OrderByDescending(preferred.Contains)
                    .ThenByDescending(i => i.EndsWith("_Default", StringComparison.Ordinal)).ThenBy(i => i.Length).ThenBy(i => i, StringComparer.Ordinal)];
                PhotoItem = Automatic;
            }
            _typeFilter = choice;
            var cacheKey = _variant ?? choice;
            var item = PhotoItem.Trim();
            if (item is "" or Automatic)
            {
                if (!_automaticItems.TryGetValue(cacheKey, out var resolved))
                {
                    PhotoStatus = $"Looking for a visible model among {PhotoItems.Length - 1} compatible records…";
                    _ = FindModelAsync(cacheKey, _selectionVersion);
                    return;
                }
                if (resolved == null)
                {
                    PhotoStatus = $"No visible model for {choice}. Enter an Items.* record or reload.";
                    return;
                }
                item = resolved;
            }
            if (!item.StartsWith("Items.", StringComparison.Ordinal) || ItemTypeOf(item) is not { } type || !allowed.Contains(type))
            {
                PhotoStatus = $"Choose an item matching {string.Join(", ", allowed)}.";
                return;
            }
            prop = new(choice, item, PhotoLeft ? "WeaponLeft" : "WeaponRight");
        }
        else if (choice == "POSE_HIDE_WEAPON")
        {
            PhotoStatus = "This pose hides the item.";
            return;
        }
        else if (choice == CustomPhoto)
        {
            var item = PhotoItem.Trim();
            if (!item.StartsWith("Items.", StringComparison.Ordinal) || item.Length == 6)
            {
                PhotoStatus = "Enter an Items.* record and click Preview.";
                return;
            }
            prop = new(CustomPhoto, item, PhotoLeft ? "WeaponLeft" : "WeaponRight");
        }
        else
        {
            var options = _photoDefinitions.Where(d => d.Config == choice).ToArray();
            if (options.Length != 1)
            {
                PhotoStatus = $"{choice}: no unique AddItemId. No prop applied.";
                return;
            }
            prop = options[0];
        }

        var resolvedPath = _typeFilter != null ? ItemLooks(prop.Item) ?? ItemEntity(prop.Item) : ItemEntity(prop.Item);
        // A base record can carry the weapon type without a renderable appearance.
        // Keep explicit capture IDs intact. Suggest a concrete record instead of silently substituting it.
        const string basePrefix = "Items.Base_";
        if (_typeFilter != null && prop.Item.StartsWith(basePrefix, StringComparison.Ordinal))
        {
            try
            {
                if (resolvedPath == null || !HasPreviewGeometry(resolvedPath))
                {
                    var preset = $"Items.Preset_{prop.Item[basePrefix.Length..]}_Default";
                    var suggestion = PhotoItems.Contains(preset) ? preset : Automatic;
                    PhotoStatus = $"{prop.Item} has no visible model. Try {suggestion}.";
                    return;
                }
            }
            catch (Exception ex)
            {
                PhotoStatus = $"Cannot preview {prop.Item}. Try {Automatic}.";
                _loggerService.Warning($"{PhotoStatus} ({ex.Message})");
                return;
            }
        }
        if (resolvedPath is not { } entity)
        {
            PhotoStatus = $"Cannot resolve {prop.Item}. {WhyNoLooks(prop.Item)}";
            return;
        }

        var entry = $"{entity} @ {prop.Bone}";
        PhotoStatus = $"{prop.Config} · {prop.Item} @ {prop.Bone}";
        if (_variant != null)
            PhotoStatus += preferred.Contains(prop.Item) ? " (model name match)" : " (type match only)";
        _photoProp = new(entry, null, "Photo Mode: " + PhotoStatus);
        if (_dualConfigs.Contains(prop.Config))
        {
            var other = PhotoLeft ? "WeaponRight" : "WeaponLeft";
            _secondPhotoProp = new($"{entity} @ {other}", null, $"Photo Mode: {prop.Item} @ {other}");
            PhotoStatus += $" + {other} (offset applies to {prop.Bone} only)";
        }
    }
}
