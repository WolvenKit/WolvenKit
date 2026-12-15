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
