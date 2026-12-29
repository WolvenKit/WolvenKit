using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace WolvenKit.App.Services.Themes;

public sealed partial class ThemeService
{
    private const string DarkGroup = "Dark";
    private const string LightGroup = "Light";
    private const string UserGroup = "My themes";

    /// <summary>
    /// Groups in display order: built-in dark, built-in light, user themes. The default theme comes first,
    /// everything else alphabetically. Light / dark is decided by the brightness of the background color.
    /// </summary>
    public IReadOnlyList<(string Group, IReadOnlyList<ThemeDto> Themes)> GetThemeGroups()
    {
        static IReadOnlyList<ThemeDto> Sort(IEnumerable<ThemeDto> themes) =>
            themes.OrderByDescending(t => t.IsDefault)
                .ThenBy(t => t.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

        var builtIn = Themes.Where(t => t.IsBuiltIn).ToList();
        var light = builtIn.Where(IsLight).ToList();

        var groups = new List<(string, IReadOnlyList<ThemeDto>)>
        {
            (DarkGroup, Sort(builtIn.Except(light))),
            (LightGroup, Sort(light)),
            (UserGroup, Sort(Themes.Where(t => !t.IsBuiltIn)))
        };
        return groups.Where(g => g.Item2.Count > 0).ToList();
    }

    private bool IsLight(ThemeDto theme)
    {
        var background = GetBackground(theme);
        var luminance = ((0.2126 * background.R) + (0.7152 * background.G) + (0.0722 * background.B)) / 255.0;
        return luminance > 0.5;
    }


    public (Color Background, Color Accent) GetSwatchColors(ThemeDto theme) =>
        (GetBackground(theme), ResolveAccent(theme));

    private Color GetBackground(ThemeDto theme) =>
        ResolveEffectiveColors(theme).TryGetValue("ContentBackground", out var color)
            ? color
            : GetDefaultColor("ContentBackground") ?? Colors.Black;
}
