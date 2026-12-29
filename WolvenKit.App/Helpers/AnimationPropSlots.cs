using System;
using System.Collections.Generic;
using System.Linq;

namespace WolvenKit.App.Helpers;

/// <summary>Slots accounted for by an animation or its idle, before considering external contexts.</summary>
internal sealed class AnimationPropSlots(string defaultSlot)
{
    private readonly Dictionary<string, HashSet<string>> _slots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether an animation's name says it holds something in that hand (..._lh_telescopic_sight_...: WeaponLeft,
    /// ..._rh_phone_...: WeaponRight; not a posture such as ..._lh_crossed_... or ..._lh_on_wheel_...); null when it names neither hand.
    /// </summary>
    internal static bool? HandFits(string clip, string bone)
    {
        var left = s_leftHand.IsMatch(clip);
        var right = s_rightHand.IsMatch(clip);
        if (!left && !right)
        {
            return null;
        }

        return bone.Contains("Left", StringComparison.OrdinalIgnoreCase) ? left :
            bone.Contains("Right", StringComparison.OrdinalIgnoreCase) ? right : null;
    }

    private static readonly System.Text.RegularExpressions.Regex s_leftHand =
        new(@"(^|_)lh_(?!on_|crossed(?:_|$))", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex s_rightHand =
        new(@"(^|_)rh_(?!on_|crossed(?:_|$))", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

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
    List<(double From, double To)>? Windows, uint? Instance = null, AnimationPropMotion? Motion = null, string? ItemRecord = null)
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
