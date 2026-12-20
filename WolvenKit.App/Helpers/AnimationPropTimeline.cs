using System;
using System.Collections.Generic;
using System.Numerics;

namespace WolvenKit.App.Helpers;

internal readonly record struct AnimationPropSample(int Slot, double Time);

internal sealed record AnimationPropMotion(IReadOnlyDictionary<string, Func<double, Matrix4x4>> Bones,
    bool Attached, Matrix4x4 Offset)
{
    internal static AnimationPropMotion Rigid { get; } = new(
        new Dictionary<string, Func<double, Matrix4x4>> { ["base"] = _ => Matrix4x4.Identity },
        true, Matrix4x4.Identity);

    internal static bool UseHolder(bool baseMoves, bool rootMoves, bool hasAttachment) =>
        !baseMoves && (hasAttachment || !rootMoves);

    internal static Matrix4x4 RelativeToHolder(Matrix4x4 part, Matrix4x4 animatedRoot, Matrix4x4 restRoot) =>
        Matrix4x4.Invert(animatedRoot, out var inverse) ? part * inverse * restRoot : part;

    internal Matrix4x4 Sample(string? bone, double time, Matrix4x4 holder)
    {
        var delta = Bones.TryGetValue(bone ?? "base", out var sample) ? sample(time) : Bones["base"](time);
        return Attached ? delta * Offset * holder : delta;
    }
}

internal sealed record AnimationPropTrack(List<(double From, double To)> Windows, AnimationPropMotion? Motion = null,
    string? Bone = null)
{
    // Prop mesh placements already include the slot and its bone at rest.
    // Replace only the rest transform, preserving the slot offset and authored rotation.
    internal static Func<double, Matrix4x4>? FromRest(Matrix4x4 rest, Func<double, Matrix4x4> sample) =>
        Matrix4x4.Invert(rest, out var inverse) ? time => inverse * sample(time) : null;

    internal static double SynchronizedTime(double time, double actorFront, double actorStretch,
        double propFront, double propStretch, double duration) =>
        Math.Clamp(propFront + (time - actorFront) * (actorStretch > 0.001 ? actorStretch : 1) /
            (propStretch > 0.001 ? propStretch : 1), 0, duration);
}

internal static class AnimationPropTimeline
{
    internal static double LastHeld((double From, double To) window, double fps) =>
        Math.Max(window.From, (Math.Ceiling(window.To * fps - 1e-6) - 1) / fps);

    // Half-open windows. In gaps the most recent release wins over the next pickup.
    internal static AnimationPropSample? At(IEnumerable<(double From, double To, int Slot)> windows,
        double time, double fps, bool beforePickup, bool afterRelease)
    {
        (double From, double To, int Slot)? first = null;
        (double From, double To, int Slot)? last = null;
        foreach (var window in windows)
        {
            if (window.To <= window.From) continue;
            if (time + 1e-6 < window.From)
            {
                if (first is null || window.From < first.Value.From) first = window;
            }
            else if (time + 1e-6 < window.To)
            {
                return new(window.Slot, time);
            }
            else if (last is null || window.To > last.Value.To)
            {
                last = window;
            }
        }

        if (last is { } release)
        {
            if (!afterRelease) return null;
            return new(release.Slot, LastHeld((release.From, release.To), fps));
        }
        return beforePickup && first is { } pickup ? new(pickup.Slot, pickup.From) : null;
    }
}
