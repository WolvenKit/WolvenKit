using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using WolvenKit.App.Helpers;

namespace WolvenKit.App.ViewModels.Documents;

public partial class RDTAnimationPreviewViewModel
{
    private const int PhotoGroup = -2;
    private readonly Dictionary<string, PhotoPropTransform> _photoOffsets = new(StringComparer.Ordinal);
    [ObservableProperty] private bool _showGizmo;
    [ObservableProperty] private bool _rotateGizmo;

    public PhotoPropTransform PhotoOffset
    {
        get => SelectedClip is { } clip ? _photoOffsets.GetValueOrDefault(clip.Name) : default;
        set
        {
            if (IsBusy || SelectedClip is not { } clip || value == PhotoOffset) return;
            _photoOffsets[clip.Name] = value;
            NotifyOffset();
            SkinBody();
        }
    }

    public bool TryGetGizmoFrame(out Matrix4x4 frame)
    {
        frame = default;
        if (!ShowGizmo || !UsePhotoMode || !ShowBody || IsBusy || _photoProp is not { } prop ||
            _body?.PropGroups.Contains(PhotoGroup) != true || !FoundPropsFor(SelectedClip).Contains(prop) ||
            !TryParseProp(prop.Entry, null, out _, out var bone, out _)) return false;
        var joint = Array.FindIndex(_joints, j => j.Name == bone);
        if (joint < 0 || joint >= _world.Length) return false;
        frame = _world[joint];
        return true;
    }

    private void NotifyOffset()
    {
        OnPropertyChanged(nameof(PhotoOffset));
        RefreshCaptureBake();
        foreach (var field in new[] { nameof(PosX), nameof(PosY), nameof(PosZ), nameof(RotX), nameof(RotY), nameof(RotZ) })
            OnPropertyChanged(field);
    }

    private string Field(int index) => PhotoOffset.Get(index).ToString("0.######", CultureInfo.InvariantCulture);

    private void EditField(int index, string text)
    {
        if (float.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            PhotoOffset = PhotoOffset.Set(index, value);
        else NotifyOffset();
    }

    public string PosX { get => Field(0); set => EditField(0, value); }
    public string PosY { get => Field(1); set => EditField(1, value); }
    public string PosZ { get => Field(2); set => EditField(2, value); }
    public string RotX { get => Field(3); set => EditField(3, value); }
    public string RotY { get => Field(4); set => EditField(4, value); }
    public string RotZ { get => Field(5); set => EditField(5, value); }
}
