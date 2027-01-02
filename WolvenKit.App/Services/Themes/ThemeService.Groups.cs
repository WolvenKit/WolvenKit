using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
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

    public (Brush Background, Brush Accent) GetSwatchBrushes(ThemeDto theme)
    {
        var (background, accent) = GetSwatchColors(theme);
        return (CreateFrozenBrush(background), CreateFrozenBrush(accent));
    }

    /// <summary>A small square in the theme's background color with a strip of its accent.</summary>
    public FrameworkElement CreateSwatch(ThemeDto theme)
    {
        var (background, accentBrush) = GetSwatchBrushes(theme);
        var accent = new Border
        {
            Height = 4,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = accentBrush
        };

        var swatch = new Border
        {
            Width = 16,
            Height = 16,
            BorderThickness = new Thickness(1),
            Background = background,
            Child = accent,
            SnapsToDevicePixels = true
        };
        swatch.SetResourceReference(Border.BorderBrushProperty, "ForegroundColor_Grey_Dark");
        return swatch;
    }

    public static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private Color GetBackground(ThemeDto theme) =>
        ResolveEffectiveColors(theme).TryGetValue("ContentBackground", out var color)
            ? color
            : GetDefaultColor("ContentBackground") ?? Colors.Black;
}
