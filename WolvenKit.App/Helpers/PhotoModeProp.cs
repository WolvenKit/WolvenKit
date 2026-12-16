using System;

namespace WolvenKit.App.Helpers;

public sealed record PhotoModeProp(string Config, string Item, string Bone)
{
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
