using System;

namespace WolvenKit.App.Helpers;

internal static class TweakRecordFilter
{
    public static bool Matches(string? text, string? type, string name) =>
        string.IsNullOrEmpty(text)
        || type?.Contains(text, StringComparison.OrdinalIgnoreCase) == true
        || name.Contains(text, StringComparison.OrdinalIgnoreCase);
}
