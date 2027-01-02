using System.Collections.Generic;
using System.IO;

namespace WolvenKit.App.Services.Themes;

/// <summary>
/// Reads and writes theme files: the built-in themes embedded in WolvenKit.App and the user's
/// <c>.json</c> themes. Contains no theme logic (names, inheritance, active theme): that is <see cref="IThemeService"/>.
/// </summary>
public interface IThemeRepository
{
    /// <summary>Folder with the user's theme files.</summary>
    string UserThemesDirectory { get; }

    /// <summary>Built-in themes, with <see cref="ThemeDto.IsBuiltIn"/> set. Broken resources are logged and skipped.</summary>
    IReadOnlyList<ThemeDto> LoadBuiltIn();

    /// <summary>Themes in <see cref="UserThemesDirectory"/>, with <see cref="ThemeDto.FilePath"/> set. Broken files are logged and skipped.</summary>
    IReadOnlyList<ThemeDto> LoadUserThemes();

    /// <summary>Reads a theme file (e.g. for import).</summary>
    /// <exception cref="InvalidDataException">The file is empty or uses a newer format.</exception>
    ThemeDto Read(string path);

    /// <summary>
    /// Writes a user theme to <see cref="UserThemesDirectory"/>, named after the theme, and returns the path.
    /// <paramref name="currentPath"/> is the theme's own file (when updating or renaming it): that file may be
    /// overwritten. Any other existing file is not: the name gets a number instead ("Name (2).json").
    /// </summary>
    string Save(ThemeDto theme, string? currentPath = null);

    /// <summary>Writes a theme to the given path (export, or updating an existing user theme file).</summary>
    void Write(ThemeDto theme, string path);

    /// <summary>Deletes a theme file if it exists.</summary>
    void Delete(string path);
}
