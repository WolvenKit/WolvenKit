using System;
using System.Collections.Generic;
using System.Linq;

namespace WolvenKit.App.Helpers;

/// <summary>Slots accounted for by an animation or its idle, before considering external contexts.</summary>
internal sealed class AnimationPropSlots(string defaultSlot)
{
    private readonly Dictionary<string, HashSet<string>> _slots = new(StringComparer.OrdinalIgnoreCase);

    private string Slot(string? bone) => string.IsNullOrEmpty(bone) ? defaultSlot : bone;

    public void Claim(string clip, string? bone)
    {
        if (!_slots.TryGetValue(clip, out var slots))
        {
            slots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _slots.Add(clip, slots);
        }
        slots.Add(Slot(bone));
    }

    public IEnumerable<string> Unclaimed(IEnumerable<string> clips, string? bone) =>
        clips.Where(clip => !_slots.TryGetValue(clip, out var slots) || !slots.Contains(Slot(bone)));
}

/// <summary>External attachments are alternatives unless a single timeline separates them.</summary>
internal sealed record AnimationPropCandidate(string Entry, string Source, string Context,
    List<(double From, double To)>? Windows, uint? Instance = null)
{
    public static bool Ambiguous(IReadOnlyList<AnimationPropCandidate> choices)
    {
        for (var i = 0; i < choices.Count; i++)
        {
            var a = choices[i];
            for (var j = 0; j < i; j++)
            {
                var b = choices[j];
                if (string.Equals(a.Entry, b.Entry, StringComparison.OrdinalIgnoreCase) &&
                    a.Instance == b.Instance)
                {
                    continue;
                }

                if (!string.Equals(a.Context, b.Context, StringComparison.OrdinalIgnoreCase) ||
                    a.Windows is not { Count: > 0 } || b.Windows is not { Count: > 0 } ||
                    a.Windows.Any(x => b.Windows.Any(y => x.From < y.To && y.From < x.To)))
                {
                    return true;
                }
            }
        }
        return false;
    }
}
