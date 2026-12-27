using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WolvenKit.App.Helpers;
using WolvenKit.App.Interaction;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

public partial class RDTAnimationPreviewViewModel
{
    public ObservableCollection<CapturedPose> CapturedPoses { get; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSelectedCapture))]
    private CapturedPose? _selectedCapture;
    public bool HasSelectedCapture => SelectedCapture != null;
    [ObservableProperty] private bool _autoIncrement;
    [ObservableProperty] private string _captureName = "";
    [ObservableProperty] private string _captureStatus = "Save before closing this tab.";

    [ObservableProperty] private CaptureItem[] _captureOptions = [];
    [ObservableProperty] private CaptureItem? _captureSelection;
    public bool CanEditCredit => Parent.SourceArchive is not (WolvenKit.Common.EArchiveSource.Base or WolvenKit.Common.EArchiveSource.EP1);
    private bool _creditCdpr;
    public bool CreditCdpr
    {
        get => !CanEditCredit || _creditCdpr;
        set => SetProperty(ref _creditCdpr, value);
    }

    [ObservableProperty] private bool _includeHeldItem;
    [ObservableProperty] private bool _bakeAttachment;
    [ObservableProperty] private string _captureSource = "";
    private CaptureItem? _resolvedPhotoItem;
    private string? _automaticConfig;
    private (string? Config, CaptureItem? Item) _photoCapture;
    public bool HasCaptureItem => CaptureSelection != null || _automaticConfig != null;

    private void SyncPhotoCapture()
    {
        var next = (_automaticConfig, _resolvedPhotoItem);
        if (_photoCapture == next) return;
        // Resolving the preview model asynchronously must respect an unchecked Include held item.
        var excluded = _automaticConfig != null && _automaticConfig == _photoCapture.Config && !IncludeHeldItem;
        _photoCapture = next;
        CaptureOptions = _resolvedPhotoItem == null ? [] : [_resolvedPhotoItem];
        CaptureSelection = _resolvedPhotoItem;
        IncludeHeldItem = HasCaptureItem && !excluded;
        CaptureSource = _automaticConfig != null ? $"Photo Mode · {_automaticConfig} (Automatic)" :
            _resolvedPhotoItem != null ? "Photo Mode · selected item" : "";
        OnPropertyChanged(nameof(HasCaptureItem));
    }
    public bool CanBakeAttachment => IncludeHeldItem && CaptureSelection is { } item &&
        UsePhotoMode && _photoProp?.ItemRecord == item.Item &&
        AttachmentOffset("Weapon" + item.Hand) != System.Numerics.Matrix4x4.Identity;

    partial void OnCaptureSelectionChanged(CaptureItem? value)
    {
        IncludeHeldItem = HasCaptureItem;
        BakeAttachment = false;
        OnPropertyChanged(nameof(HasCaptureItem));
        RefreshCaptureBake();
    }

    partial void OnIncludeHeldItemChanged(bool value) => RefreshCaptureBake();

    private void RefreshCaptureBake()
    {
        if (!CanBakeAttachment) BakeAttachment = false;
        OnPropertyChanged(nameof(CanBakeAttachment));
    }

    private (string Path, string Bone, string? Record)[] _detectedAt = [];
    private ILookup<string, string>? _captureIndex;

    private (string Path, string Bone, string? Record)[] HeldEntities()
    {
        if (SelectedClip is not { } clip) return [];
        var equip = AnimationPropTimeline.At(EquipWindows(), Time, FramesPerSecond, false, false);
        var slots = PropSlotsOf(clip);
        var entries = FoundPropsFor(clip).Concat(PropMeshes
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .SelectMany(e => FoundPropsReplacedBy(e, clip).Select(p => p with { Entry = e, ItemRecord = null })
                .DefaultIfEmpty(new FoundProp(e, null, ""))));
        var result = new List<(string Path, string Bone, string? Record)>();
        foreach (var prop in entries)
        {
            if (prop.Motion is { Attached: false }) continue;
            if (!TryParseProp(prop.Entry, null, out var path, out var bone, out _)) continue;
            if (prop.Windows != null && prop.Windows.TryGetValue(clip.Name, out var windows))
            {
                if (AnimationPropTimeline.At(windows.Select(w => (w.From, w.To, 0)),
                        Time, FramesPerSecond, false, false) == null) continue;
            }
            else if (!UsePhotoMode && equip == null) continue;

            bone ??= !UsePhotoMode && equip is { } sample && sample.Slot < slots.Count
                ? slots[sample.Slot].Bone : "WeaponRight";
            if (bone is "WeaponRight" or "WeaponLeft")
                result.Add((SplitLook(path).File, bone,
                    prop.ItemRecord?.StartsWith("Items.", StringComparison.Ordinal) == true ? prop.ItemRecord : null));
        }
        return result.Distinct().ToArray();
    }

    [RelayCommand]
    private async Task DetectHeldItemsAsync()
    {
        IsPlaying = false;
        CaptureSource = "";
        CaptureOptions = [];
        CaptureSelection = null;
        var held = HeldEntities();
        if (held.Length == 0)
        {
            CaptureStatus = "No held hand props at this frame.";
            return;
        }
        CaptureStatus = "Checking item records and hand slots…";
        try
        {
            var matches = new List<CaptureItem>();
            var unverified = new HashSet<CaptureItem>();
            var incompatible = new List<string>();
            foreach (var prop in held)
            {
                if (prop.Record is not { } id) continue;
                var slots = (Flat(id + ".placementSlots") as IEnumerable<TweakDBID>)?.ToArray();
                if (CaptureItem.FromRecord(id, prop.Bone, slots) is { } match)
                {
                    matches.Add(match);
                    if (slots is not { Length: > 0 }) unverified.Add(match);
                }
                else incompatible.Add($"{id} does not support {prop.Bone}.");
            }

            if (held.Any(p => p.Record == null))
            {
                var index = _captureIndex ?? await Task.Run(() => CaptureItem.Index(Records("Items."), FactoryEntities(), Flat));
                if (_disposed) return;
                if (index.Count > 0 && s_factoryEntities != null) _captureIndex = index;
                foreach (var prop in held.Where(p => p.Record == null))
                foreach (var id in index[prop.Path])
                {
                    if (Flat(id + ".placementSlots") is IEnumerable<TweakDBID> slots &&
                        CaptureItem.Match(id, prop.Bone, slots) is { } match)
                        matches.Add(match);
                }
            }
            if (!held.SequenceEqual(HeldEntities()))
            {
                CaptureStatus = "Props changed. Detect again.";
                return;
            }
            _detectedAt = held;
            CaptureSource = "Detected from " + (UsePhotoMode ? "Photo Mode props" : "Found props");
            if (!string.IsNullOrWhiteSpace(PropMeshes)) CaptureSource += " / manual props";
            CaptureOptions = matches.Distinct().OrderBy(i => i.Item.Length).ThenBy(i => i.Item).ToArray();
            CaptureSelection = CaptureOptions.Length == 1 ? CaptureOptions[0] : null;
            CaptureStatus = CaptureOptions.Length switch
            {
                0 when incompatible.Count > 0 => string.Join(" ", incompatible),
                0 => "No compatible Items.* record. Check TweakDB and the hand slot.",
                1 => "Item selected. Enable baking to include a Photo Mode offset.",
                _ => "Choose one item or leave blank for pose only."
            };
            if (unverified.Count > 0)
                CaptureStatus += " Slot not verified in TweakDB: " + string.Join(", ", unverified.Select(i => i.Label));
        }
        catch (Exception ex)
        {
            CaptureStatus = ex.Message;
        }
    }

    [RelayCommand]
    private void ClearCaptureItem()
    {
        CaptureSelection = null;
        IncludeHeldItem = false;
    }

    [RelayCommand]
    private void CapturePose()
    {
        IsPlaying = false;
        if (IsBusy || SelectedClip is not { } clip || _isFacial ||
            (_baseClip is null && clip.Kind != nameof(Enums.animAnimationType.Normal)) ||
            Parent.GetFileFromDepotPathOrCache(_animSet.Rig.DepotPath)?.RootChunk is not animRig rig)
        {
            CaptureStatus = "Select a loaded body animation. Additive clips require a base pose.";
            return;
        }

        if (!CheckCaptureRig(rig))
        {
            CaptureStatus = "The rig changed. Reload the original animation before capturing more poses.";
            return;
        }
        var name = CaptureName.Trim();
        if (AutoIncrement)
            name = CapturedPose.NextName(name.Length == 0 ? clip.Name : name, CapturedPoses);
        else if (name.Length == 0)
            name = $"{clip.Name}_f{Math.Round(Time * FramesPerSecond)}";
        if (name.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            CapturedPoses.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            CaptureStatus = "Choose a different pose name.";
            return;
        }

        // Skin order can differ from RED rig order. Exclude preview-only locomotion.
        var locals = new System.Numerics.Matrix4x4[rig.BoneNames.Count];
        for (var i = 0; i < locals.Length; i++)
        {
            var bone = rig.BoneNames[i].GetResolvedText();
            var j = Array.FindIndex(_joints, node => node.Name == bone);
            if (j < 0 || string.IsNullOrEmpty(bone))
            {
                CaptureStatus = $"Missing preview joint {i} ({bone}).";
                return;
            }
            locals[i] = _roots[j] || IsTrajectory(bone) ? _joints[j].LocalMatrix : SampleLocal(j, (float)Time);
        }

        var item = IncludeHeldItem ? CaptureSelection : null;
        var config = IncludeHeldItem && (item == null || item == _resolvedPhotoItem) ? _automaticConfig : null;
        if (item != null && item != _resolvedPhotoItem && !_detectedAt.SequenceEqual(HeldEntities()))
        {
            CaptureStatus = "Held props changed. Detect again or clear the item.";
            return;
        }
        var pose = new CapturedPose(name, locals, item)
        {
            WeaponConfig = config,
            SourceFrame = new(clip.Name, (int)Math.Round(Time * FramesPerSecond), Time),
            CdprClip = CreditCdpr ? clip.Name : null
        };
        if (BakeAttachment)
        {
            if (!CanBakeAttachment || item == null)
            {
                CaptureStatus = "Detect the adjusted Photo Mode item again before baking.";
                return;
            }
            try
            {
                var names = rig.BoneNames.Select(b => b.GetResolvedText() ?? "").ToArray();
                pose = pose.BakeAttachment(names, AttachmentOffset("Weapon" + item.Hand));
            }
            catch (System.IO.InvalidDataException ex)
            {
                CaptureStatus = ex.Message;
                return;
            }
        }
        if (CapturedPoses.Count == 0)
        {
            _captureRig = _loadedRig;
            _captureBones = rig.BoneNames.Select(b => b.GetResolvedText() ?? "").ToArray();
        }
        CapturedPoses.Add(pose);
        SelectedCapture = pose;
        if (!AutoIncrement) CaptureName = "";
        CaptureStatus = $"Captured {name}. Save before closing this tab.";
    }

    [RelayCommand]
    private void RemoveCapture(CapturedPose? pose)
    {
        if (pose != null && CapturedPoses.Remove(pose))
            CaptureStatus = $"Removed {pose.Name} from the list.";
    }

    [RelayCommand]
    private async Task RenameCaptureAsync()
    {
        if (SelectedCapture is not { } pose) return;
        var name = (await Interactions.ShowInputBoxAsync("Rename captured pose", pose.Name))?.Trim();
        var index = CapturedPoses.IndexOf(pose);
        if (string.IsNullOrEmpty(name) || name == pose.Name || index < 0) return;
        if (name.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            CapturedPoses.Any(p => p != pose && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            CaptureStatus = "Choose a different pose name.";
            return;
        }
        var renamed = pose with { Name = name };
        CapturedPoses[index] = renamed;
        SelectedCapture = renamed;
        CaptureStatus = $"Renamed {pose.Name} to {name}.";
    }

    [RelayCommand]
    private void DuplicateCapture()
    {
        if (SelectedCapture is not { } pose) return;
        var copy = pose with { Name = CapturedPose.NextName(pose.Name, CapturedPoses) };
        CapturedPoses.Insert(CapturedPoses.IndexOf(pose) + 1, copy);
        SelectedCapture = copy;
        CaptureStatus = $"Duplicated as {copy.Name}.";
    }

    [RelayCommand]
    private void MoveCapture(string direction)
    {
        if (SelectedCapture is not { } pose) return;
        var index = CapturedPoses.IndexOf(pose);
        var target = index + (direction == "Up" ? -1 : 1);
        if (index < 0 || target < 0 || target >= CapturedPoses.Count) return;
        CapturedPoses.Move(index, target);
        SelectedCapture = pose;
    }

    [RelayCommand]
    private void ClearCaptures()
    {
        if (CapturedPoses.Count == 0 || !Interactions.ShowQuestionYesNo((
            $"Remove all {CapturedPoses.Count} poses from this tab? Saved files will stay unchanged.", "Clear captured poses"))) return;
        CapturedPoses.Clear();
        CaptureStatus = "Capture list cleared.";
    }

    [RelayCommand]
    private void GoToSourceFrame()
    {
        if (IsBusy || SelectedCapture?.SourceFrame is not { } frame) return;
        var clip = Clips.FirstOrDefault(c => c.Name == frame.Clip);
        if (clip == null)
        {
            CaptureStatus = "The source animation is no longer available.";
            return;
        }
        IsPlaying = false;
        if (!FilteredClips.Contains(clip)) FilterText = "";
        SelectedClip = clip;
        IsPlaying = false;
        Time = Math.Clamp(frame.Seconds, 0, Duration);
        CaptureStatus = $"Source: {frame}";
    }

    private WolvenKit.RED4.Archive.CR2W.CR2WFile? _outputPreview;
    private CResourceReference<animRig> _loadedRig;
    private CResourceReference<animRig> _captureRig;
    private string[] _captureBones = [];
    public bool IsSourcePreview => _outputPreview == null;
    public string SourceRigLabel => "Source rig: " + System.IO.Path.GetFileName(_loadedRig.DepotPath.GetResolvedText());
    public bool CanRetarget => PoseRetarget.IsAverage(_loadedRig.DepotPath.GetResolvedText());
    public string[] TargetRigs { get; } = ["Original rig", "Man Average", "Woman Average"];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsRetargeting))]
    private int _targetRigIndex;
    [ObservableProperty] private bool _preserveLengths = true;
    [ObservableProperty] private bool _preserveAttachments = true;

    public string OutputRigLabel => System.IO.Path.GetFileName(TargetPath) ?? "Original rig";
    private string? TargetPath => TargetRigIndex switch
    {
        1 => PoseRetarget.Man,
        2 => PoseRetarget.Woman,
        _ => _loadedRig.DepotPath.GetResolvedText()
    };

    public bool IsRetargeting => CanRetarget &&
        !string.Equals(TargetPath, _loadedRig.DepotPath.GetResolvedText(), StringComparison.OrdinalIgnoreCase);

    private void SetCaptureRig(CResourceReference<animRig> rig)
    {
        _loadedRig = rig;
        if (!CanRetarget) TargetRigIndex = 0;
        OnPropertyChanged(nameof(SourceRigLabel));
        OnPropertyChanged(nameof(CanRetarget));
        OnPropertyChanged(nameof(IsRetargeting));
    }

    private bool CheckCaptureRig(animRig rig)
    {
        if (_loadedRig.DepotPath != _animSet.Rig.DepotPath) return false;
        if (CapturedPoses.Count == 0) return true;
        return _captureRig.DepotPath == _loadedRig.DepotPath &&
            _captureBones.SequenceEqual(rig.BoneNames.Select(b => b.GetResolvedText() ?? ""));
    }

    public byte[] EncodeCaptures()
    {
        if (CapturedPoses.Count == 0) throw new InvalidOperationException("Capture a pose first.");
        if (IsBusy || Parent.GetFileFromDepotPathOrCache(_loadedRig.DepotPath)?.RootChunk is not animRig source ||
            !CheckCaptureRig(source))
            throw new InvalidOperationException("The preview rig changed. Restore the original rig before saving these poses.");
        if (!IsRetargeting) return CapturedPose.Encode(_captureRig, CapturedPoses);

        var target = new CResourceReference<animRig>(TargetPath!);
        if (Parent.GetFileFromDepotPathOrCache(target.DepotPath)?.RootChunk is not animRig destination)
            throw new InvalidOperationException($"Target rig not found: {TargetPath}");
        var converted = PoseRetarget.Convert(CapturedPoses, PoseRetarget.Read(source), PoseRetarget.Read(destination),
            PreserveLengths, PreserveAttachments);
        return CapturedPose.Encode(target, converted);
    }

    public RDTAnimationPreviewViewModel CreateOutputPreview()
    {
        IsPlaying = false;
        var file = CapturedPose.ReadSet(EncodeCaptures());
        return new RDTAnimationPreviewViewModel((animAnimSet)file.RootChunk, Parent, _loggerService, _modTools, _archiveManager)
        {
            _outputPreview = file,
            _preferredCapture = SelectedCapture?.Name
        };
    }

    private string? _preferredCapture;
}
