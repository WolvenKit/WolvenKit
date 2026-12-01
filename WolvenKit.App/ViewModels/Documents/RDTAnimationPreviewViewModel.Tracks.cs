using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Windows;
using System.Windows.Media;
using GltfAnimation = SharpGLTF.Schema2.Animation;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>A float track's value at the current frame, for the Tracks list, with its curve over the whole clip.</summary>
public sealed record AnimationTrackValue(string Name, float Value)
{
    /// <summary>The track over the clip, in a <see cref="RDTAnimationPreviewViewModel.CurveWidth"/> by
    /// <see cref="RDTAnimationPreviewViewModel.CurveHeight"/> box (frozen).</summary>
    public Geometry? Curve { get; init; }

    /// <summary>Where the current time is in that box.</summary>
    public double Playhead { get; init; }

    /// <summary>The bar's length: the value's size, up to 1.</summary>
    public double Bar => Math.Min(1.0, Math.Abs(Value));

    public string Text => Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// The animation's float tracks (the rig's trackNames): a facial animation's face poses (eye_l_blink, jaw_mid_open,
/// lips_...: the face itself is moved from them by the head's .facialsetup), a vehicle's or a body's control tracks.
/// The decoder keeps them in the glTF animation's extras, as the glTF export does.
/// </summary>
public partial class RDTAnimationPreviewViewModel
{
    /// <summary>Tracks listed at most, the largest values first.</summary>
    private const int MaxListedTracks = 24;

    /// <summary>Tracks listed at most for a filter, by name.</summary>
    private const int MaxFilteredTracks = 80;

    /// <summary>The size of a track's curve in the list.</summary>
    public const double CurveWidth = 90;

    public const double CurveHeight = 14;

    /// <summary>Points of a curve.</summary>
    private const int CurvePoints = 90;

    /// <summary>The curves of <see cref="_curvesOf"/>'s tracks.</summary>
    private Dictionary<int, Geometry> _curves = new();

    private Dictionary<int, (float Time, float Value)[]>? _curvesOf;

    /// <summary>Tracks whose name has this, all listed (by name) whatever their value now.</summary>
    [ObservableProperty] private string _trackFilter = "";

    partial void OnTrackFilterChanged(string value) => UpdateCurrentTracks();

    private string[] _trackNames = [];
    private bool _isFacial;

    /// <summary>The selected animation's tracks: per track index, its keys (seconds, value) in time order.</summary>
    private Dictionary<int, (float Time, float Value)[]> _clipTracks = new();

    /// <summary>The tracks with a value at the current frame, the largest first.</summary>
    [ObservableProperty] private IReadOnlyList<AnimationTrackValue> _currentTracks = [];

    /// <summary>How many tracks the animation moves (and for a facial animation, what moves the face).</summary>
    [ObservableProperty] private string _tracksSummary = "";

    [ObservableProperty] private bool _hasTracks;

    /// <summary>The tracks' keys from the clip's extras (trackKeys, constTrackKeys).</summary>
    private Dictionary<int, (float Time, float Value)[]> TracksOf(AnimationPreviewClip? clip)
    {
        var tracks = TrackKeysOf(clip?.Animation);
        // used: set to something at some point (a one-frame pose's tracks are constant, but not zero)
        var used = tracks.Count(t => t.Value.Any(v => Math.Abs(v.Value) > 0.005f));
        HasTracks = tracks.Count > 0;
        TracksSummary = !HasTracks
            ? ""
            : _isFacial
                ? $"Facial animation: {used} of {tracks.Count} pose tracks used. " + (HasFacialSetup
                    ? "The head's .facialsetup moves the face from them (the Face option)."
                    : "No .facialsetup found for the head: the face does not move.")
                : $"{used} of {tracks.Count} tracks used";
        return tracks;
    }

    /// <summary>An animation's track keys, per track index of its rig, in time order.</summary>
    private static Dictionary<int, (float Time, float Value)[]> TrackKeysOf(GltfAnimation? animation)
    {
        var keys = new Dictionary<int, List<(float Time, float Value)>>();
        if (animation?.Extras is JsonObject extras)
        {
            Read(extras["constTrackKeys"]);
            Read(extras["trackKeys"]);
        }

        return keys.ToDictionary(k => k.Key, k => k.Value.OrderBy(v => v.Time).ToArray());

        void Read(JsonNode? node)
        {
            if (node is not JsonArray array)
            {
                return;
            }

            foreach (var key in array.OfType<JsonObject>())
            {
                if (key["trackIndex"]?.GetValue<int>() is not { } index)
                {
                    continue;
                }

                var time = key["time"]?.GetValue<float>() ?? 0f;
                var value = key["value"]?.GetValue<float>() ?? 0f;
                if (!keys.TryGetValue(index, out var list))
                {
                    keys[index] = list = [];
                }

                list.Add((time, value));
            }
        }
    }

    /// <summary>The tracks' values at the current time (linear between keys), the largest first.</summary>
    private void UpdateCurrentTracks()
    {
        if (_clipTracks.Count == 0)
        {
            CurrentTracks = [];
            return;
        }

        if (!ReferenceEquals(_curvesOf, _clipTracks))
        {
            _curvesOf = _clipTracks;
            _curves = _clipTracks.ToDictionary(t => t.Key, t => CurveOf(t.Value, (float)Duration));
        }

        var time = (float)Time;
        var playhead = Duration > 0 ? CurveWidth * Math.Clamp(Time / Duration, 0, 1) : 0;
        var filter = TrackFilter.Trim();
        var values = _clipTracks.Select(t => (t.Key, Value: new AnimationTrackValue(NameOf(t.Key), ValueAt(t.Value, time))
        {
            Curve = _curves.GetValueOrDefault(t.Key),
            Playhead = playhead,
        }));
        CurrentTracks = filter.Length > 0
            ? values.Select(t => t.Value)
                .Where(t => t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .Take(MaxFilteredTracks)
                .ToList()
            : values.Select(t => t.Value)
                .Where(t => Math.Abs(t.Value) > 0.005f)
                .OrderByDescending(t => Math.Abs(t.Value))
                .Take(MaxListedTracks)
                .ToList();

        string NameOf(int index) => index < _trackNames.Length && _trackNames[index].Length > 0 ? _trackNames[index] : $"#{index}";
    }

    /// <summary>
    /// A track over the clip as a line in the curve's box: from 0 (or its lowest value) at the bottom to 1 (or its
    /// highest) at the top, so face poses (0..1) read alike and other tracks still fit.
    /// </summary>
    private static Geometry CurveOf((float Time, float Value)[] keys, float duration)
    {
        var low = Math.Min(0f, keys.Min(k => k.Value));
        var high = Math.Max(low + 1f, keys.Max(k => k.Value));
        if (keys.Max(k => k.Value) > 1f || low < 0f)
        {
            high = Math.Max(keys.Max(k => k.Value), low + 1e-3f);
        }

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            for (var i = 0; i < CurvePoints; i++)
            {
                var t = CurvePoints > 1 ? i / (float)(CurvePoints - 1) : 0f;
                var value = ValueAt(keys, t * duration);
                // 2 px kept free above and below: a track held at 0 or 1 stays visible
                var point = new Point(t * CurveWidth, 2 + ((CurveHeight - 4) * (1 - ((value - low) / (high - low)))));
                if (i == 0)
                {
                    context.BeginFigure(point, false, false);
                }
                else
                {
                    context.LineTo(point, true, false);
                }
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private static float ValueAt((float Time, float Value)[] keys, float time)
    {
        if (keys.Length == 1 || time <= keys[0].Time)
        {
            return keys[0].Value;
        }

        for (var i = 1; i < keys.Length; i++)
        {
            if (time <= keys[i].Time)
            {
                var (t0, v0) = keys[i - 1];
                var (t1, v1) = keys[i];
                return t1 > t0 ? v0 + ((v1 - v0) * (time - t0) / (t1 - t0)) : v1;
            }
        }

        return keys[^1].Value;
    }
}
