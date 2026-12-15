using System;

namespace WolvenKit.App.Helpers;

public enum CyberSearchCommand
{
    None,
    Incomplete,
    Help,
    LiveOn,
    LiveOff
}

public static class CyberSearchCommands
{
    // A prefix pauses live filtering, but only complete commands are reserved on Enter.
    public static CyberSearchCommand Parse(string text)
    {
        var input = text.AsSpan().Trim();
        if (input.IsEmpty || input[0] != '/')
        {
            return CyberSearchCommand.None;
        }

        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        if (input.Equals("/help", comparison))
        {
            return CyberSearchCommand.Help;
        }

        if (input.Equals("/live on", comparison))
        {
            return CyberSearchCommand.LiveOn;
        }

        if (input.Equals("/live off", comparison))
        {
            return CyberSearchCommand.LiveOff;
        }

        return "/help".AsSpan().StartsWith(input, comparison)
            || "/live on".AsSpan().StartsWith(input, comparison)
            || "/live off".AsSpan().StartsWith(input, comparison)
            ? CyberSearchCommand.Incomplete
            : CyberSearchCommand.None;
    }
}
