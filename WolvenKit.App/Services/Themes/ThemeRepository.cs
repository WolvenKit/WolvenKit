using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using WolvenKit.Core.Interfaces;
using WolvenKit.Core.Services;

namespace WolvenKit.App.Services.Themes;

/// <inheritdoc />
public sealed class ThemeRepository : IThemeRepository
{
    private const string BuiltInResourcePrefix = "WolvenKit.App.Resources.Themes.Builtin.";

    private static readonly JsonSerializerOptions s_options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly ILoggerService _loggerService;

    public ThemeRepository(ILoggerService loggerService, string? userThemesDirectory = null)
    {
        _loggerService = loggerService;
        UserThemesDirectory = userThemesDirectory ?? ISettingsManager.GetUserThemesDir();
    }

    public string UserThemesDirectory { get; }

    public IReadOnlyList<ThemeDto> LoadBuiltIn()
    {
        var themes = new List<ThemeDto>();
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var resourceName in assembly.GetManifestResourceNames().Where(n => n.StartsWith(BuiltInResourcePrefix, StringComparison.Ordinal)))
        {
            try
            {
                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream is null)
                {
                    continue;
                }
                var theme = JsonSerializer.Deserialize<ThemeDto>(stream, s_options);
                if (theme is null || string.IsNullOrWhiteSpace(theme.Name))
                {
                    continue;
                }
                theme.IsBuiltIn = true;
                theme.FilePath = null;
                themes.Add(theme);
            }
            catch (Exception ex)
            {
                _loggerService.Error($"Could not load built-in theme {resourceName}: {ex.Message}");
            }
        }
        return themes;
    }

    public IReadOnlyList<ThemeDto> LoadUserThemes()
    {
        var themes = new List<ThemeDto>();
        foreach (var file in Directory.EnumerateFiles(UserThemesDirectory, "*.json"))
        {
            try
            {
                var theme = Read(file);
                theme.FilePath = file;
                themes.Add(theme);
            }
            catch (Exception ex)
            {
                _loggerService.Error($"Could not load theme {file}: {ex.Message}");
            }
        }
        return themes;
    }

    public ThemeDto Read(string path)
    {
        var theme = JsonSerializer.Deserialize<ThemeDto>(File.ReadAllText(path), s_options)
                    ?? throw new InvalidDataException("Empty theme file.");
        if (theme.FormatVersion > ThemeDto.CurrentFormatVersion)
        {
            throw new InvalidDataException($"Theme format {theme.FormatVersion} is newer than supported ({ThemeDto.CurrentFormatVersion}).");
        }
        if (string.IsNullOrWhiteSpace(theme.Name))
        {
            theme.Name = Path.GetFileNameWithoutExtension(path);
        }
        // "colors": null in a hand-written file
        theme.Colors = theme.Colors is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(theme.Colors, StringComparer.Ordinal);
        return theme;
    }

    public string Save(ThemeDto theme, string? currentPath = null)
    {
        var path = GetFreePath(theme.Name, currentPath);
        theme.FormatVersion = ThemeDto.CurrentFormatVersion;
        Write(theme, path);
        return path;
    }

    /// <summary>
    /// The file for a theme name. Names that differ only in characters not allowed in file names ("a:b", "a?b",
    /// "a_b") or in case map to the same file; one theme must not overwrite the file of another (or a file that
    /// was skipped when loading), so a taken file name gets a number.
    /// </summary>
    private string GetFreePath(string name, string? currentPath)
    {
        var baseName = GetThemeFileStem(name);
        for (var i = 1; ; i++)
        {
            var path = Path.Combine(UserThemesDirectory, (i == 1 ? baseName : $"{baseName} ({i})") + ".json");
            if (currentPath is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(currentPath), StringComparison.OrdinalIgnoreCase))
            {
                return currentPath; // the theme's own file, also after a rename that only changes the case
            }
            if (!File.Exists(path))
            {
                return path;
            }
        }
    }

    /// <summary>Keep a display name in one Windows filename, including text before any separators.</summary>
    private static string GetThemeFileStem(string name)
    {
        // Invalid path characters alone do not cover drive separators, wildcards or device names.
        var stem = FilepathValidationTools.SanitizeOsFileName(Regex.Replace(name, @"[\x00-\x1f<>:""/\\|?*]", "_"), "_");
        if (stem.Length == 0)
        {
            return "_";
        }

        return Regex.IsMatch(stem, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *(\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ? "_" + stem : stem;
    }

    public void Write(ThemeDto theme, string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(theme, s_options));

    public void Delete(string path) => File.Delete(path);
}
