using System;
using System.Collections.Generic;
using System.Linq;

namespace WolvenKit.App.Helpers;

// Audio cues describe contact, not equipment. Use estimates only when neither hand has an assigned prop.
internal sealed record AnimationDrinkProp(string Bone, string Record, List<(double From, double To)> Windows)
{
    // Infer already separates overlapping objects. Snapshot authoritative claims before
    // adding estimates so a glass cannot reserve its hand for the entire clip.
    internal static AnimationDrinkProp[] Unclaimed(IEnumerable<AnimationDrinkProp> hints, Func<string, bool> claimed) =>
        claimed("WeaponLeft") || claimed("WeaponRight") ? [] : hints.ToArray();

    internal bool ConflictsWithCarriedItem(string bone, string record, string? itemType) =>
        string.Equals(Bone, bone, StringComparison.OrdinalIgnoreCase) &&
        (itemType?.StartsWith("Wea_", StringComparison.Ordinal) == true ||
         (itemType == null && record.StartsWith("Items.Preset_", StringComparison.OrdinalIgnoreCase)));

    internal static IEnumerable<AnimationDrinkProp> Infer(string clip, double duration,
        IEnumerable<(string? Name, double Time)> sounds)
    {
        if (duration <= 0) yield break;
        var left = clip.Contains("_lh_glass_", StringComparison.OrdinalIgnoreCase);
        var right = clip.Contains("_rh_glass_", StringComparison.OrdinalIgnoreCase);
        if (left && right) yield break;

        var events = sounds.Where(e => e.Time >= 0 && e.Time <= duration).OrderBy(e => e.Time).ToList();
        List<(double From, double To)> Contacts(string grab, string put, string? otherPut = null)
        {
            var windows = new List<(double, double)>();
            double? start = null;
            var first = true;
            foreach (var (name, time) in events)
            {
                if (name == grab)
                {
                    start ??= time;
                }
                else if (name == put || (otherPut != null && name == otherPut))
                {
                    // An initial release implies the object was already held on entry.
                    if (first) start = 0;
                    if (start is { } from && time > from) windows.Add((from, time));
                    start = null;
                }
                else continue;
                first = false;
            }
            if (start is { } last && last < duration) windows.Add((last, duration));
            return windows;
        }

        var glass = Contacts("g_sc_npc_work_grab_drink", "g_sc_npc_work_put_drink");
        var bottle = Contacts("g_sc_npc_work_grab_bottle", "g_sc_npc_work_put_bottle_down",
            "g_sc_npc_work_put_glass_bottle_down");
        if (glass.Count == 0 && (left || right))
        {
            glass.Add((0, duration));
        }

        if (glass.Count > 0)
            yield return new(left ? "WeaponLeft" : "WeaponRight", "Items.glass_f_whiskey", glass);
        if (bottle.Count > 0)
        {
            var overlap = bottle.Any(b => glass.Any(g => g.From < b.To && b.From < g.To));
            var bottleLeft = clip.Contains("_lh_bottle_", StringComparison.OrdinalIgnoreCase) ||
                (!left && (right || overlap) && !clip.Contains("_rh_bottle_", StringComparison.OrdinalIgnoreCase));
            if (overlap && bottleLeft == left) yield break;
            yield return new(bottleLeft ? "WeaponLeft" : "WeaponRight", "Items.bottle_m_whiskey_no_cap", bottle);
        }
    }
}
