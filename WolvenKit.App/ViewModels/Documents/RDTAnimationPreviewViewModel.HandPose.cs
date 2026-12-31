using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WolvenKit.App.Helpers;
using Channels = WolvenKit.App.Helpers.PoseAttachmentExport.Channels;

namespace WolvenKit.App.ViewModels.Documents;

public partial class RDTAnimationPreviewViewModel
{
    // Only immutable samples are shared across tabs. Never retain the source document or its rig.
    private sealed record HandSample(WolvenKit.RED4.Types.ResourcePath Rig, string Clip, Dictionary<string, Channels> Bones);
    private static HandSample? s_handSample;
    private readonly Dictionary<string, Dictionary<string, Channels>> _handEdits = new(StringComparer.Ordinal);
    private Dictionary<string, Channels>? ActiveHand => SelectedClip is { } clip ? _handEdits.GetValueOrDefault(clip.Name) : null;

    [ObservableProperty] private bool _transferLeft;
    [ObservableProperty] private bool _transferFingers = true;
    [ObservableProperty] private bool _transferWrist;
    [ObservableProperty] private bool _transferForearm;
    [ObservableProperty] private bool _transferPosition = true;
    [ObservableProperty] private bool _transferRotation = true;
    [ObservableProperty] private string _handStatus = "";

    private string TransferSide => TransferLeft ? "Left" : "Right";

    private bool IsFinger(string name) => IsFinger(name, TransferSide);

    private static bool IsFinger(string name, string side) =>
        name.StartsWith(side + "InHand", StringComparison.Ordinal) ||
        (name.StartsWith(side + "Hand", StringComparison.Ordinal) && name != side + "Hand");

    private bool ReadyForTransfer()
    {
        if (SelectedClip != null && !IsAdditiveKind(SelectedClip.Kind) && _samplers.Length == _joints.Length && _joints.Length > 0)
            return true;
        HandStatus = "Select a loaded, non-additive animation.";
        return false;
    }

    private Matrix4x4 AttachmentOffset(string name) =>
        UsePhotoMode && PhotoOffset != default && _photoProp is { } prop &&
        FoundPropsFor(SelectedClip).Contains(prop) &&
        TryParseProp(prop.Entry, null, out _, out var bone, out _) && bone == name
            ? PhotoOffset.Matrix : Matrix4x4.Identity;

    [RelayCommand]
    private void CopyHandPose()
    {
        if (!ReadyForTransfer()) return;
        var bones = new Dictionary<string, Channels>(StringComparer.Ordinal);
        var side = TransferSide;
        for (var i = 0; i < _joints.Length; i++)
        {
            var name = _joints[i].Name;
            if (name == null) continue;
            var slot = name == "Weapon" + side;
            var position = slot && TransferPosition;
            var rotation = (slot && TransferRotation) || (TransferFingers && IsFinger(name)) ||
                (TransferWrist && name == side + "Hand") || (TransferForearm && name == side + "ForeArm");
            if (!position && !rotation) continue;
            var sample = _samplers[i].Sample((float)Time);
            var prior = ActiveHand?.GetValueOrDefault(name) ?? default;
            var visible = PoseAttachmentExport.VisibleAttachment(prior.Position ?? sample.Translation,
                prior.Rotation ?? sample.Rotation, slot ? AttachmentOffset(name) : Matrix4x4.Identity);
            bones[name] = new(position ? visible.Position : null, rotation ? visible.Rotation : null);
        }
        if (bones.Count == 0)
        {
            HandStatus = "No matching bones. Select components to copy.";
            return;
        }
        s_handSample = new(_animSet.Rig.DepotPath, SelectedClip!.Name, bones);
        HandStatus = $"Copied {side.ToLowerInvariant()} hand from {SelectedClip.Name} ({bones.Count} bones).";
    }

    [RelayCommand]
    private void PasteHandPose()
    {
        if (!ReadyForTransfer()) return;
        if (s_handSample is not { } source)
        {
            HandStatus = "Copy a hand pose first.";
            return;
        }
        if (_animSet.Rig.DepotPath != source.Rig || source.Bones.Keys.Any(n => !_joints.Any(j => j.Name == n)))
        {
            HandStatus = "The target must use the same rig and bones.";
            return;
        }
        var edits = ActiveHand ?? new Dictionary<string, Channels>(StringComparer.Ordinal);
        foreach (var (name, value) in source.Bones)
        {
            var prior = edits.GetValueOrDefault(name);
            var offset = AttachmentOffset(name);
            var edit = value;
            if (offset != Matrix4x4.Identity)
            {
                var index = Array.FindIndex(_joints, joint => joint.Name == name);
                var sample = _samplers[index].Sample((float)Time);
                edit = PoseAttachmentExport.TransferAttachment(value, prior.Position ?? sample.Translation,
                    prior.Rotation ?? sample.Rotation, offset);
            }
            edits[name] = new(edit.Position ?? prior.Position, edit.Rotation ?? prior.Rotation);
        }
        _handEdits[SelectedClip!.Name] = edits;
        UpdatePose();
        HandStatus = $"Previewing {source.Bones.Count} bones from {source.Clip}. Apply to animation to keep changes.";
    }

    [RelayCommand]
    private void ResetHandPose()
    {
        if (SelectedClip == null) return;
        _handEdits.Remove(SelectedClip.Name);
        UpdatePose();
        HandStatus = "Cleared pasted bones for this clip.";
    }

    private Matrix4x4 ApplyHandPose(int index, Matrix4x4 local)
    {
        if (ActiveHand is not { } edits || _joints[index].Name is not { } name ||
            !edits.TryGetValue(name, out var edit) ||
            !Matrix4x4.Decompose(local, out var scale, out var rotation, out var translation)) return local;
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(edit.Rotation ?? rotation) *
               Matrix4x4.CreateTranslation(edit.Position ?? translation);
    }

    private Dictionary<int, Channels>? HandExport(WolvenKit.RED4.Types.animRig rig)
    {
        if (ActiveHand is not { } edits) return null;
        var result = new Dictionary<int, Channels>();
        var names = rig.BoneNames.ToList();
        foreach (var (name, value) in edits)
        {
            var index = names.FindIndex(n => n.GetResolvedText() == name);
            if (index < 0) throw new InvalidOperationException($"Missing rig bone: {name}");
            result[index] = new(value.Position is { } p ? new Vector3(p.X, -p.Z, p.Y) : null,
                value.Rotation is { } q ? new Quaternion(q.X, -q.Z, q.Y, q.W) : null);
        }
        return result;
    }
}
