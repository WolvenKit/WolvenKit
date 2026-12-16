using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace WolvenKit.App.Helpers;

/// <summary>ArchiveXL evaluates conditions before dispatching the document to individual extensions.</summary>
public sealed partial class ArchiveXlConditions(Version? game, bool? ep1)
{
    public Version? GameVersion => game;
    public bool? HasExpansion => ep1;

    public int Skipped { get; private set; }
    public bool ContextMissing { get; private set; }

    public static ArchiveXlConditions Installed(string? executable)
    {
        if (!File.Exists(executable))
        {
            return new(null, null);
        }

        try
        {
            var info = FileVersionInfo.GetVersionInfo(executable);
            var cache = Path.Combine(Path.GetDirectoryName(executable)!, "..", "..", "r6", "cache");
            var expansion = File.Exists(Path.Combine(cache, "tweakdb_ep1.bin"));
            return new(info.ProductMajorPart > 0
                ? new Version(info.ProductMajorPart, info.ProductMinorPart, info.ProductBuildPart) : null,
                expansion || File.Exists(Path.Combine(cache, "tweakdb.bin")) ? expansion : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return new(null, null);
        }
    }

    public override string ToString() =>
        $"Game {game?.ToString() ?? "unknown"}, DLC {ep1 switch { true => "ep1", false => "none", _ => "unknown" }}";

    // The tree belongs to the reader. Visit shared YAML anchors only once.
    public bool Apply(YamlNode root)
    {
        var seen = new Dictionary<YamlNode, bool>(ReferenceEqualityComparer.Instance);
        return Visit(root);

        bool Visit(YamlNode node)
        {
            if (node is YamlScalarNode)
            {
                return true;
            }
            if (seen.TryGetValue(node, out var accepted))
            {
                return accepted;
            }

            seen[node] = true;
            if (node is YamlMappingNode map)
            {
                if (!Matches(map, "$game") || !Matches(map, "$dlc"))
                {
                    Skipped++;
                    seen[node] = false;
                    return false;
                }

                foreach (var key in map.Children.Keys.ToArray())
                {
                    if (key is YamlScalarNode { Value: "$game" or "$dlc" } || !Visit(map.Children[key]))
                    {
                        map.Children.Remove(key);
                    }
                }
            }
            else if (node is YamlSequenceNode list)
            {
                for (var i = list.Children.Count - 1; i >= 0; i--)
                {
                    if (!Visit(list.Children[i]))
                    {
                        list.Children.RemoveAt(i);
                    }
                }
            }

            return true;
        }
    }

    private bool Matches(YamlMappingNode map, string key)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out var condition))
        {
            return true;
        }
        if (condition is not YamlScalarNode { Value: { } value })
        {
            return false;
        }
        if (key == "$dlc" && value.Length == 0)
        {
            return true;
        }
        if (key == "$game" ? game is null : ep1 is null)
        {
            ContextMissing = true;
            return false;
        }

        return key == "$game" ? Satisfies(game!, value) : value == (ep1 == true ? "ep1" : "none");
    }

    // Neargye/semver: comparisons in a group are ANDed. The installed product version is always a release.
    [GeneratedRegex(@"\G\s*(<=|>=|<|>|=)?\s*([0-9]+\.[0-9]+\.[0-9]+)(-(?:alpha|beta|rc)(?:\.[0-9]+)?)?")]
    private static partial Regex Comparison();

    private static bool Satisfies(Version version, string range)
    {
        foreach (var group in range.Split("||", StringSplitOptions.TrimEntries))
        {
            var offset = 0;
            while (offset < group.Length)
            {
                var match = Comparison().Match(group, offset);
                if (!match.Success || !Version.TryParse(match.Groups[2].Value, out var bound))
                {
                    break;
                }

                var order = version.CompareTo(bound);
                if (order == 0 && match.Groups[3].Success)
                {
                    order = 1;
                }
                var matches = match.Groups[1].Value switch
                {
                    "<" => order < 0,
                    "<=" => order <= 0,
                    ">" => order > 0,
                    ">=" => order >= 0,
                    _ => order == 0
                };
                if (!matches)
                {
                    break;
                }
                offset += match.Length;
                if (offset == group.Length)
                {
                    return true;
                }
            }
        }
        return false;
    }
}
