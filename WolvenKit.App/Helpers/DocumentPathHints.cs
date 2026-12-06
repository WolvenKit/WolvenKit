using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WolvenKit.App.Helpers;

/// <summary>
/// Tells apart editor tabs of files with the same name: for each such file, the shortest end of its folder path
/// that no other open file with that name shares (as VS Code does). Files with a unique name get no hint.
/// A longer end shows only its first and last folders ("ep1\…\interactive_scene" for files of base and ep1 that
/// share the folders between), unless two hints would then read the same.
/// </summary>
public static class DocumentPathHints
{
    private static readonly char[] s_separators = ['\\', '/'];

    /// <summary>
    /// Returns one hint per path, in the same order: null when the file name is unique among <paramref name="paths"/>,
    /// otherwise the distinguishing folders, e.g. "ep1\weapons" or "…\weapons".
    /// </summary>
    public static string?[] Compute(IReadOnlyList<string?> paths)
    {
        var hints = new string?[paths.Count];

        var groups = Enumerable.Range(0, paths.Count)
            .Where(i => !string.IsNullOrEmpty(paths[i]))
            .GroupBy(i => Path.GetFileName(paths[i]!), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1);

        foreach (var group in groups)
        {
            var indices = group.ToList();
            var folders = indices.ToDictionary(i => i, i => SplitFolders(paths[i]!));

            // the other files of that name: not the same file opened again (from the project and from an archive)
            List<string[]> OthersOf(int i) => indices
                .Where(j => j != i && !folders[j].SequenceEqual(folders[i], StringComparer.OrdinalIgnoreCase))
                .Select(j => folders[j])
                .ToList();

            foreach (var i in indices)
            {
                hints[i] = Distinguish(folders[i], OthersOf(i), true);
            }

            // shortened hints that read the same for different folders: those files get their whole ends
            var same = indices.Where(i => hints[i] is not null)
                .GroupBy(i => hints[i]!, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Select(i => string.Join('\\', folders[i])).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                .SelectMany(g => g)
                .ToList();
            foreach (var i in same)
            {
                hints[i] = Distinguish(folders[i], OthersOf(i), false);
            }
        }

        return hints;
    }

    /// <summary>
    /// As <see cref="Compute(IReadOnlyList{string?})"/>, with project files compared by their game path (relative to
    /// <paramref name="modDirectory"/>): the same file opened from the project and from an archive gets "project" and
    /// "archive" (after the folder hint, if it has one).
    /// </summary>
    /// <param name="paths">Absolute for project files, a game path (relative) for files opened from an archive.</param>
    /// <param name="modDirectory">The project's archive folder, or null without a project.</param>
    public static string?[] Compute(IReadOnlyList<string?> paths, string? modDirectory)
    {
        var gamePaths = new string?[paths.Count];
        var origins = new string?[paths.Count];
        for (var i = 0; i < paths.Count; i++)
        {
            (gamePaths[i], origins[i]) = GamePathOf(paths[i], modDirectory);
        }

        var hints = Compute(gamePaths);
        var copies = Enumerable.Range(0, paths.Count)
            .Where(i => origins[i] is not null)
            .GroupBy(i => gamePaths[i]!, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(i => origins[i]).Distinct().Count() > 1)
            .SelectMany(g => g);
        foreach (var i in copies)
        {
            hints[i] = hints[i] is { } hint ? $"{hint} ({origins[i]})" : origins[i];
        }

        return hints;
    }

    /// <summary>A file's game path and where it was opened from ("project", "archive"), or its path as it is.</summary>
    private static (string? Path, string? Origin) GamePathOf(string? path, string? modDirectory)
    {
        if (string.IsNullOrEmpty(path))
        {
            return (path, null);
        }

        if (!Path.IsPathRooted(path))
        {
            return (path, "archive");
        }

        if (!string.IsNullOrEmpty(modDirectory))
        {
            var relative = Path.GetRelativePath(modDirectory, path);
            if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
            {
                return (relative, "project");
            }
        }

        // outside the archive folder (raw folder, another project...)
        return (path, null);
    }

    private static string[] SplitFolders(string path) =>
        (Path.GetDirectoryName(path) ?? "").Split(s_separators, StringSplitOptions.RemoveEmptyEntries);

    /// <param name="shorten">Whether an end of more than two folders shows only its first and last ones.</param>
    private static string? Distinguish(string[] own, List<string[]> others, bool shorten)
    {
        // the same file opened twice (or no folders at all): nothing to show
        if (own.Length == 0 || others.All(o => o.SequenceEqual(own, StringComparer.OrdinalIgnoreCase)))
        {
            return null;
        }

        for (var count = 1; count <= own.Length; count++)
        {
            var tail = own[^count..];
            if (others.All(o => !EndsWith(o, tail)))
            {
                var hint = shorten && count > 2
                    ? $"{tail[0]}\\…\\{tail[^1]}"
                    : string.Join('\\', tail);
                return count < own.Length ? "…\\" + hint : hint;
            }
        }

        // every folder of this path ends another one (a parent folder of the same name): show it whole
        return string.Join('\\', own);
    }

    private static bool EndsWith(string[] folders, string[] tail) =>
        folders.Length >= tail.Length &&
        folders[^tail.Length..].SequenceEqual(tail, StringComparer.OrdinalIgnoreCase);
}
