using System;

namespace WolvenKit.App.Helpers;

public sealed record PhotoModeProp(string Config, string Item, string Bone)
{
    // The base pose is registered in TweakDB, but model-specific clips often exist only in the set.
    public static int VariantScore(string suffix, string record, string model)
    {
        if (suffix.Length == 0) return 0;
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        if (model.EndsWith("_" + suffix, comparison)) return 5;
        var last = suffix[(suffix.LastIndexOf('_') + 1)..];
        if (last.Length >= 4 && model.EndsWith("_" + last, comparison)) return 4;
        if (last.Length >= 4 && record.Contains("_" + last + "_", comparison)) return 3;
        // A short edition suffix can follow the model, or a model number precede its acronym.
        var first = suffix.Split('_')[0];
        if (last.Length <= 3 && first.Length >= 4 && model.EndsWith("_" + first, comparison)) return 2;
        var tail = model[(model.LastIndexOf('_') + 1)..];
        return first.Length >= 4 && tail.Length >= 3 && last.Length > tail.Length &&
            last.EndsWith(tail, comparison) && model.EndsWith("_" + first + "_" + tail, comparison) ? 1 : 0;
    }

    // AcceptItemType constrains equipment but does not identify a particular prop.
    public static PhotoModeProp? Parse(string definition)
    {
        var parts = definition.Split(":AddItemId=", StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || parts[0].Length == 0)
        {
            return null;
        }

        var values = parts[1].Split(',', StringSplitOptions.TrimEntries);
        const string prefix = "AttachmentSlots.";
        return values.Length == 2 && values[0].StartsWith("Items.", StringComparison.Ordinal)
            && values[0].Length > "Items.".Length && values[1].StartsWith(prefix, StringComparison.Ordinal)
            && values[1].Length > prefix.Length
            ? new(parts[0], values[0], values[1][prefix.Length..])
            : null;
    }
}
