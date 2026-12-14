#nullable enable

using System;

namespace WolvenKit.App.Helpers;

/// <summary>Whether WolvenKit runs under Wine (Proton included), for the few places that work around it.</summary>
public static class WineHelper
{
    private static bool? s_isWine;

    /// <summary>Wine keeps its settings under HKCU\Software\Wine, which Windows doesn't have.</summary>
    public static bool IsWine => s_isWine ??= Detect();

    private static bool Detect()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Wine");
            return key is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
