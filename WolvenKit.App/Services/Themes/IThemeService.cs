using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace WolvenKit.App.Services.Themes;

/// <summary>
/// Lists, applies and persists WolvenKit themes.
/// <para>
/// Theme colors are written into the resource dictionaries that define them (see ThemeService.LivePatching).
/// WolvenKit's XAML references them with DynamicResource, so it follows a switch immediately; Syncfusion
/// controls are re-styled by re-applying the SfSkinManager theme (App.ApplyThemeLive).
/// </para>
/// </summary>
public interface IThemeService
{
    public const string DefaultThemeName = "WolvenKit Dark";

    public static readonly Color DefaultAccent = Color.FromRgb(0xDF, 0x29, 0x35);

    IReadOnlyList<(string Group, IReadOnlyList<ThemeDto> Themes)> GetThemeGroups();

    (Color Background, Color Accent) GetSwatchColors(ThemeDto theme);
    (Brush Background, Brush Accent) GetSwatchBrushes(ThemeDto theme);
    FrameworkElement CreateSwatch(ThemeDto theme);

    ThemeKeyCatalog Catalog { get; }

    /// <summary>The default theme, then the other built-in themes, then user themes, sorted by name.</summary>
    IReadOnlyList<ThemeDto> Themes { get; }

    /// <summary>The theme selected in the settings (falls back to the default theme).</summary>
    ThemeDto Current { get; }

    /// <summary>Raised when themes are added, saved, renamed or deleted.</summary>
    event EventHandler? ThemesChanged;

    /// <summary>
    /// Raised when <see cref="Current"/> changed, before the (UI-blocking) work of applying it starts.
    /// The work runs at background dispatcher priority, so a notification shown here gets rendered first.
    /// </summary>
    event EventHandler? CurrentThemeChanging;

    /// <summary>Raised after <see cref="Current"/> changed and its resources were applied.</summary>
    event EventHandler? CurrentThemeChanged;

    /// <summary>
    /// Calls <see cref="IThemeAware.OnThemeChanged"/> on <paramref name="listener"/> after every theme change.
    /// Only a weak reference is kept, so registering does not keep the listener alive.
    /// </summary>
    void Register(IThemeAware listener);

    /// <summary>
    /// Captures the default colors, loads themes, migrates the old accent setting
    /// and applies the active theme. Call on the UI thread before any window is created.
    /// </summary>
    void Initialize();

    ThemeDto? Find(string? name);

    /// <summary>Makes <paramref name="name"/> the active theme (persisted in the settings).</summary>
    void SetActive(string name);

    /// <summary>
    /// Puts the palette of <paramref name="theme"/> into the application resources without
    /// changing <see cref="Current"/>. Used for live preview; call with <see cref="Current"/> to revert.
    /// </summary>
    void ApplyResources(ThemeDto theme);

    /// <summary>
    /// Scans for resource dictionaries loaded since the last scan (e.g. after Syncfusion re-applied its theme)
    /// and writes the current theme into them. Returns the number of newly found entries.
    /// </summary>
    int Refresh();

    /// <summary>
    /// Writes the current theme into <paramref name="dictionary"/>, a dictionary that is not part of the
    /// application resources (e.g. a fresh copy of Syncfusion styles kept in a control's resources).
    /// Returns the number of theme colors found in it.
    /// </summary>
    int Patch(ResourceDictionary dictionary);

    /// <summary>
    /// Temporarily makes the read-only theme dictionaries (Syncfusion's shared Brushes.xaml) writable, so
    /// SfSkinManager can re-register its theme settings. Dispose to seal them again.
    /// </summary>
    IDisposable BeginSkinUpdate();

    /// <summary>Moves the theme dictionary back to the end of the application's merged dictionaries.</summary>
    void EnsureResourcesOnTop();

    /// <summary>
    /// Builds the resource dictionary for a theme. With <paramref name="complete"/> every themeable key is
    /// included (defaults for keys the theme does not override) — used by the editor preview, so that it
    /// does not fall back to the colors of the currently applied theme.
    /// </summary>
    ResourceDictionary CreateResourceDictionary(ThemeDto theme, bool complete = false);

    /// <summary>Factory color of a key, before any theme was applied.</summary>
    Color? GetDefaultColor(string key);

    /// <summary>Overrides of the theme merged with all themes it is based on.</summary>
    IReadOnlyDictionary<string, Color> ResolveOverrides(ThemeDto theme);

    /// <summary>Effective color of a key: overrides of the theme chain, else the default.</summary>
    Color? ResolveColor(ThemeDto theme, string key);

    /// <summary>
    /// Every color the theme changes, including the variants derived from its colors
    /// (dark / translucent variants, readable text on colored surfaces, linked HandyControl keys, accent).
    /// Keys missing from the result keep their default.
    /// </summary>
    IReadOnlyDictionary<string, Color> ResolveEffectiveColors(ThemeDto theme);

    Color ResolveAccent(ThemeDto theme);

    /// <summary>Text color on the accent set by the theme or a theme it is based on; null if none sets one.</summary>
    Color? ResolveAccentForeground(ThemeDto theme);

    /// <summary>
    /// Text color to use on the accent: <see cref="ResolveAccentForeground"/>, else black when white text would be
    /// hard to read on the accent (light accents). Null keeps the default (white).
    /// </summary>
    Color? ResolveReadableAccentForeground(ThemeDto theme);

    string GetUniqueName(string baseName);

    /// <summary>Creates and saves a user copy of <paramref name="source"/>.</summary>
    ThemeDto Duplicate(ThemeDto source, string newName);

    /// <summary>
    /// Saves a user theme. <paramref name="previousName"/> is the name it had before editing
    /// (for renames); the active-theme setting follows the rename.
    /// </summary>
    ThemeDto Save(ThemeDto theme, string? previousName = null);

    void Delete(ThemeDto theme);

    /// <summary>Imports a theme JSON file as a user theme (renamed if the name is taken).</summary>
    ThemeDto Import(string path);

    /// <summary>
    /// Exports a theme. With <paramref name="flatten"/> the inherited overrides are included
    /// and <see cref="ThemeDto.BasedOn"/> is dropped, so the file works on its own.
    /// </summary>
    void Export(ThemeDto theme, string path, bool flatten);
}
