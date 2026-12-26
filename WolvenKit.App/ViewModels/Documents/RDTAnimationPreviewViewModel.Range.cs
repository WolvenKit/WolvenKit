using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// A play range: I / O set its start / end at the current frame, Shift + I / O clear them. Playback loops (or stops)
/// within it, and Shift + A / D go to its ends; kept on the next animation where it fits, to compare takes.
/// </summary>
public partial class RDTAnimationPreviewViewModel
{
    /// <summary>Seconds; null: the animation's start.</summary>
    [ObservableProperty] private double? _rangeStart;

    /// <summary>Seconds; null: the animation's end.</summary>
    [ObservableProperty] private double? _rangeEnd;

    public double PlayStart => Math.Min(RangeStart ?? 0, Duration);

    public double PlayEnd => Math.Clamp(RangeEnd ?? Duration, PlayStart, Duration);

    public bool HasRange => RangeStart is not null || RangeEnd is not null;

    partial void OnRangeStartChanged(double? value) => OnRangeChanged();

    partial void OnRangeEndChanged(double? value) => OnRangeChanged();

    private void OnRangeChanged()
    {
        OnPropertyChanged(nameof(PlayStart));
        OnPropertyChanged(nameof(PlayEnd));
        OnPropertyChanged(nameof(HasRange));
        UpdatePose();
    }

    /// <summary>The range's start at the current frame (I); an end before it is dropped.</summary>
    public void SetRangeStart()
    {
        if (SelectedClip is null or { IsPose: true })
        {
            return;
        }

        var time = Snapped(Time);
        if (RangeEnd is { } end && end <= time)
        {
            RangeEnd = null;
        }

        RangeStart = time;
    }

    /// <summary>The range's end at the current frame (O); a start after it is dropped.</summary>
    public void SetRangeEnd()
    {
        if (SelectedClip is null or { IsPose: true })
        {
            return;
        }

        var time = Snapped(Time);
        if (RangeStart is { } start && start >= time)
        {
            RangeStart = null;
        }

        RangeEnd = time;
    }

    public void ClearRangeStart() => RangeStart = null;

    public void ClearRangeEnd() => RangeEnd = null;

    /// <summary>Another animation: the range where it still fits in it.</summary>
    private void KeepRange()
    {
        if (SelectedClip is null or { IsPose: true } || (RangeStart is { } start && start >= Duration))
        {
            RangeStart = null;
            RangeEnd = null;
            return;
        }

        if (RangeEnd is { } end && end > Duration)
        {
            RangeEnd = null;
        }

        OnPropertyChanged(nameof(PlayStart));
        OnPropertyChanged(nameof(PlayEnd));
    }

    private static double Snapped(double time) => Math.Round(time * FramesPerSecond) / FramesPerSecond;
}
