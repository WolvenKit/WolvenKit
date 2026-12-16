using System;
using System.Collections.Generic;
using System.Linq;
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
    private string? _typeFilter;
    private FoundProp? _photoProp;
    private const string DefaultOffset = "pos 0 0 0 rot 0 0 0";
    private readonly Dictionary<string, string> _photoOffsets = new(StringComparer.Ordinal);
    public string PhotoOffset
    {
        get => SelectedClip is { } clip ? _photoOffsets.GetValueOrDefault(clip.Name, DefaultOffset) : DefaultOffset;
        set
        {
            if (SelectedClip is not { } clip || value == PhotoOffset) return;
            _photoOffsets[clip.Name] = value;
            OnPropertyChanged();
            ApplyPhotoMode();
        }
    }

    [RelayCommand]
    private void ResetPhotoOffset() => PhotoOffset = DefaultOffset;

    public async System.Threading.Tasks.Task ApplyPhotoPoseAsync()
    {
        if (IsBusy || SelectedClip is not { } clip || !ReferenceEquals(Parent.Cr2wFile?.RootChunk, _animSet))
            throw new InvalidOperationException("Wait for the animation set to load.");
        if (ActiveHand == null && (!UsePhotoMode || PhotoOffset == DefaultOffset))
            throw new InvalidOperationException("Paste a hand pose or change the attachment offset first.");

        var bytes = ExportPhotoPose();
        if (!PoseAttachmentExport.ApplyVerified(_animSet, clip.Name, bytes))
            throw new InvalidOperationException("The selected animation already has these values.");

        Parent.SetIsDirty(true);
        if (Parent.GetMainFile() is RDTDataViewModel data && data.GetRootChunk() is { } root &&
            !data.DirtyChunks.Contains(root))
            data.DirtyChunks.Add(root);

        _handEdits.Remove(clip.Name);
        if (UsePhotoMode) _photoOffsets.Remove(clip.Name);
        OnPropertyChanged(nameof(PhotoOffset));
        HandStatus = $"Applied to {clip.Name}. Use Save or Save As.";
        await LoadAnimationsAsync();
    }

    private byte[] ExportPhotoPose()
    {
        if (SelectedClip != null && ActiveHand != null && (!UsePhotoMode || PhotoOffset == DefaultOffset) &&
            Parent.GetFileFromDepotPathOrCache(_animSet.Rig.DepotPath)?.RootChunk is animRig targetRig)
        {
            return PoseAttachmentExport.Export(_animSet, SelectedClip.Name, -1, default,
                System.Numerics.Quaternion.Identity, HandExport(targetRig));
        }
        if (!UsePhotoMode || SelectedClip == null || _photoProp == null ||
            !FoundPropsFor(SelectedClip).Contains(_photoProp) ||
            !TryParseProp(_photoProp.Entry, null, out _, out var bone, out var offset) ||
            Parent.GetFileFromDepotPathOrCache(_animSet.Rig.DepotPath)?.RootChunk is not animRig rig)
        {
            throw new InvalidOperationException("Apply a Photo Mode item and clear conflicting manual mesh entries first.");
        }
        var joint = rig.BoneNames.ToList().FindIndex(n => n.GetResolvedText() == bone);
        if (joint < 0 || !System.Numerics.Matrix4x4.Decompose(offset, out _, out var q, out var v))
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
        _typeFilter = null;
        _photoProp = null;
        PhotoStatus = "";
        if (!UsePhotoMode || SelectedClip is not { } clip)
        {
            return;
        }

        var choice = PhotoChoice;
        if (choice == AutoPhoto)
        {
            if (!_photoMatches.TryGetValue(clip.Name, out var matches))
            {
                PhotoStatus = _photoDefinitions.Length == 0
                    ? "No definitions. Open Tweak Browser, then reload."
                    : "No matching Photo Mode pose. Select a config or enter an item.";
                return;
            }

            if (matches.Count != 1)
            {
                PhotoStatus = "Choose a configuration: " + string.Join(", ", matches);
                return;
            }

            choice = matches.Single();
        }

        PhotoModeProp prop;
        if (choice != null && _photoTypes.TryGetValue(choice, out var allowed))
        {
            _typeFilter = choice;
            var item = PhotoItem.Trim();
            if (!item.StartsWith("Items.", StringComparison.Ordinal) || ItemTypeOf(item) is not { } type || !allowed.Contains(type))
            {
                PhotoStatus = $"{choice}: enter one preview Items.* record matching {string.Join(", ", allowed)} and click Apply.";
                return;
            }
            prop = new(choice, item, PhotoLeft ? "WeaponLeft" : "WeaponRight");
        }
        else if (choice == CustomPhoto)
        {
            var item = PhotoItem.Trim();
            if (!item.StartsWith("Items.", StringComparison.Ordinal) || item.Length == 6)
            {
                PhotoStatus = "Enter an Items.* record and click Apply.";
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

        if (ItemEntity(prop.Item) is not { } entity)
        {
            PhotoStatus = $"Cannot resolve {prop.Item}. {WhyNoLooks(prop.Item)}";
            return;
        }

        var entry = $"{entity} @ {prop.Bone} {PhotoOffset}".TrimEnd();
        if (!TryParseProp(entry, null, out _, out _, out var transform) ||
            !float.IsFinite(transform.M11 + transform.M22 + transform.M33 + transform.M41 + transform.M42 + transform.M43))
        {
            PhotoStatus = "Use pos X Y Z rot X Y Z (meters, degrees).";
            return;
        }
        PhotoStatus = $"{prop.Config} · {prop.Item} @ {prop.Bone}";
        _photoProp = new(entry, null, "Photo Mode: " + PhotoStatus);
    }
}
