using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using WolvenKit.RED4.Types;
using YamlDotNet.RepresentationModel;

namespace WolvenKit.App.Helpers;

/// <summary>One entry of an ArchiveXL removal or mutation.</summary>
public sealed record XlNodeDeletion(
    int Index,
    string Type,
    SectorElementKind ElementKind,
    int ExpectedElements,
    IReadOnlyList<int> Elements,
    string? ParseProblem = null,
    bool HasApplicableMutation = false,
    IReadOnlyList<(int Actor, int Shape)>? Shapes = null);

/// <summary>A sector of an ArchiveXL file (streaming / sectors[]) with its removals and mutations.</summary>
public sealed record XlSectorBlock(
    string Path,
    int? ExpectedNodes,
    IReadOnlyList<XlNodeDeletion> Deletions,
    IReadOnlyList<XlNodeDeletion> Mutations);

/// <summary>What a check of an .xl against a sector found.</summary>
public sealed class XlCheckResult
{
    /// <summary>Removals as ArchiveXL would apply them, by nodeData entry.</summary>
    public Dictionary<int, XlNodeDeletion> Valid { get; } = new();

    /// <summary>Problem per nodeData entry, for the rows.</summary>
    public Dictionary<int, string> RowProblems { get; } = new();

    /// <summary>Every problem, in file order, for the report.</summary>
    public List<string> Problems { get; } = [];

    /// <summary>
    /// ArchiveXL skips the whole sector when its nodeData count isn't expectedNodes (after a game patch, typically).
    /// </summary>
    public bool SectorRejected => RejectedBlocks > 0;
    public int RejectedBlocks { get; set; }
    public HashSet<int> Mutated { get; } = [];

    public void AddRemoval(XlNodeDeletion entry)
    {
        if (Valid.TryGetValue(entry.Index, out var previous))
        {
            if (previous.ElementKind == SectorElementKind.None)
            {
                return;
            }
            if (entry.ElementKind != SectorElementKind.None)
            {
                entry = entry with
                {
                    Elements = previous.Elements.Union(entry.Elements).ToArray(),
                    Shapes = (previous.Shapes ?? []).Union(entry.Shapes ?? []).ToArray()
                };
            }
        }
        Valid[entry.Index] = entry;
    }
}

/// <summary>
/// Reads the sector removals and mutations of an ArchiveXL file and checks them against a sector the way
/// ArchiveXL does (WorldStreaming/Config.cpp): nodeData count against expectedNodes, class against type,
/// and for single instances or actors their count against expectedInstances / expectedActors.
/// Removals: missing expected* or an invalid or out-of-range single index makes ArchiveXL drop the singles and
/// remove the whole node. Mutations: ArchiveXL skips an entry whose position, orientation or scale is malformed, and
/// skips a single instance / actor mutation that is invalid or out of range (the others still apply).
/// </summary>
public static class SectorXlCheck
{
    public static List<XlSectorBlock> Parse(string yaml, ArchiveXlConditions? conditions = null)
    {
        var stream = new YamlStream();
        using (var reader = new StringReader(yaml))
        {
            stream.Load(reader);
        }

        var result = new List<XlSectorBlock>();
        foreach (var document in stream.Documents)
        {
            if (document.RootNode is not YamlMappingNode root || conditions?.Apply(root) == false ||
                Child(root, "streaming") is not YamlMappingNode streaming ||
                Child(streaming, "sectors") is not YamlSequenceNode sectors)
            {
                continue;
            }

            foreach (var sector in sectors.OfType<YamlMappingNode>())
            {
                if (Scalar(sector, "path") is not { Length: > 0 } path)
                {
                    continue;
                }

                var deletions = ReadEntries(sector, "nodeDeletions", isMutation: false);
                var mutations = ReadEntries(sector, "nodeMutations", isMutation: true);
                result.Add(new XlSectorBlock(path, Int(sector, "expectedNodes"), deletions, mutations));
            }
        }

        return result;
    }

    /// <summary>ArchiveXL applies all matching blocks in order. Only fall back to an unambiguous file name.</summary>
    public static List<XlSectorBlock> FindBlocks(IEnumerable<XlSectorBlock> blocks, string sectorPath)
    {
        var path = Normalize(sectorPath);
        var candidates = blocks.Where(b => FileName(Normalize(b.Path)) == FileName(path)).ToList();
        var exact = candidates.Where(b => Normalize(b.Path) == path).ToList();
        return exact.Count > 0 || candidates.Select(b => Normalize(b.Path)).Distinct().Skip(1).Any()
            ? exact : candidates;
    }

    public static XlCheckResult CheckBlocks(IReadOnlyList<XlSectorBlock> blocks, IReadOnlyList<SectorObject> objects)
    {
        var combined = new XlCheckResult();
        foreach (var block in blocks)
        {
            var result = Check(block, objects);
            combined.Problems.AddRange(result.Problems);
            if (result.SectorRejected)
            {
                combined.RejectedBlocks++;
                continue;
            }

            foreach (var (index, problem) in result.RowProblems)
            {
                combined.RowProblems[index] = problem;
            }
            foreach (var removal in result.Valid.Values)
            {
                combined.AddRemoval(removal);
            }
            combined.Mutated.UnionWith(result.Mutated);
        }
        return combined;
    }

    public static XlCheckResult Check(XlSectorBlock block, IReadOnlyList<SectorObject> objects)
    {
        var result = new XlCheckResult();
        if (block.ExpectedNodes != objects.Count)
        {
            result.RejectedBlocks = 1;
            result.Problems.Add(string.Format(CultureInfo.InvariantCulture,
                "The sector has {0} nodeData entries, the file expects {1}: ArchiveXL skips this sector block.",
                objects.Count, block.ExpectedNodes?.ToString(CultureInfo.InvariantCulture) ?? "none"));
            return result;
        }

        foreach (var deletion in block.Deletions)
        {
            CheckEntry(result, deletion, objects, isMutation: false);
        }

        foreach (var mutation in block.Mutations)
        {
            CheckEntry(result, mutation, objects, isMutation: true);
        }

        return result;
    }

    // Mirrors ArchiveXL (WorldStreaming/Config.cpp, LoadYAML with ParseSubDeletions / ParseSubMutations).
    private static List<XlNodeDeletion> ReadEntries(YamlMappingNode sector, string key, bool isMutation)
    {
        var list = new List<XlNodeDeletion>();
        if (Child(sector, key) is not YamlSequenceNode nodes)
        {
            return list;
        }

        foreach (var node in nodes.OfType<YamlMappingNode>())
        {
            if (Int(node, "index") is not { } index || Scalar(node, "type") is not { Length: > 0 } type)
            {
                continue;
            }

            list.Add(isMutation ? ReadMutation(node, index, type) : ReadDeletion(node, index, type));
        }

        return list;
    }

    // ParseSubDeletions: missing or invalid expected*, or any invalid or out-of-range single index, clears the singles
    // and the node is removed as a whole (ExpectedElements = -1 marks that). Actors are read before instances.
    private static XlNodeDeletion ReadDeletion(YamlMappingNode node, int index, string type)
    {
        foreach (var (listKey, countKey, kind) in new[]
                 {
                     ("actorDeletions", "expectedActors", SectorElementKind.Actor),
                     ("instanceDeletions", "expectedInstances", SectorElementKind.Instance),
                 })
        {
            if (Child(node, listKey) is not YamlSequenceNode singles)
            {
                continue;
            }

            if (Int(node, countKey) is { } expected && expected > 0 &&
                DeletionElements(singles) is { } elements && elements.All(e => e >= 0 && e < expected))
            {
                var shapes = kind == SectorElementKind.Actor
                    ? singles.Children.OfType<YamlSequenceNode>().Select(pair =>
                        (int.Parse(((YamlScalarNode)pair.Children[0]).Value!, CultureInfo.InvariantCulture),
                         int.Parse(((YamlScalarNode)pair.Children[1]).Value!, CultureInfo.InvariantCulture))).ToArray()
                    : null;
                if (shapes != null)
                    elements = singles.Children.OfType<YamlScalarNode>()
                        .Select(value => int.Parse(value.Value!, CultureInfo.InvariantCulture)).ToList();
                return new XlNodeDeletion(index, type, kind, expected, elements, Shapes: shapes);
            }

            return new XlNodeDeletion(index, type, SectorElementKind.None, -1, Array.Empty<int>());
        }

        return new XlNodeDeletion(index, type, SectorElementKind.None, 0, Array.Empty<int>());
    }

    // "[0, 2]" or "[[3, 1]]" (an actor and one of its shapes): the element index; null when one isn't valid
    // (ArchiveXL wants exactly two numbers in a pair).
    private static List<int>? DeletionElements(YamlSequenceNode list)
    {
        var elements = new List<int>();
        foreach (var item in list)
        {
            var text = item switch
            {
                YamlScalarNode scalar => scalar.Value,
                YamlSequenceNode { Children.Count: 2 } pair when pair.Children[1] is YamlScalarNode sub &&
                                                                 int.TryParse(sub.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
                    => (pair.Children[0] as YamlScalarNode)?.Value,
                _ => null,
            };
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                return null;
            }
            elements.Add(value);
        }
        return elements;
    }

    // WorldStreaming/Extension.cpp checks the base classes too (e.g. destructible meshes are mesh nodes).
    internal static (bool Resource, bool Appearance) SupportedFields(string className)
    {
        if (!className.StartsWith("world", StringComparison.Ordinal) ||
            className.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
        {
            return (false, false);
        }

        var type = typeof(worldNode).Assembly.GetType($"WolvenKit.RED4.Types.{className}");
        for (; type is not null && type != typeof(worldNode); type = type.BaseType)
        {
            switch (type.Name)
            {
                case nameof(worldMeshNode):
                case nameof(worldInstancedMeshNode):
                case nameof(worldCookedStaticMeshNode):
                case nameof(worldCookedGenericProxyMeshNode):
                case nameof(worldEntityNode):
                case nameof(worldPhysicalDestructionNode):
                case nameof(worldFoliageNode):
                    return (true, true);
                case nameof(worldPopulationSpawnerNode):
                    return (false, true);
                case nameof(worldCookedStaticDecalNode):
                case nameof(worldCookedAcousticSectorNode):
                case nameof(worldEffectNode):
                case nameof(worldStaticDecalNode):
                case nameof(worldStaticOccluderMeshNode):
                case nameof(worldInstancedOccluderNode):
                case nameof(worldTerrainMeshNode):
                    return (true, false);
            }
        }

        return (false, false);
    }

    internal static bool SupportsProxyDelta(string type) =>
        type is nameof(worldPrefabProxyMeshNode) or nameof(worldCookedGenericProxyMeshNode);

    private static bool CheckMutationFields(YamlMappingNode node, string type, List<string> issues)
    {
        var applicable = false;
        var fields = SupportedFields(type);
        foreach (var (key, value) in node.Children)
        {
            if (key is not YamlScalarNode { Value: { } name })
            {
                continue;
            }

            if (name is "position" or "orientation" or "scale")
            {
                // Transform sizes and values have already been checked.
                applicable = true;
                continue;
            }

            if (name == "nbNodesUnderProxyDiff")
            {
                if (!SupportsProxyDelta(type))
                    issues.Add($"ArchiveXL ignores {name} on {type}");
                else if (Int(node, name) is not > 0)
                    issues.Add($"{name} needs a positive integer");
                else
                    applicable = true;
                continue;
            }

            bool? supported = name switch
            {
                "resource" or "mesh" or "meshRef" or "material" or "effect" or "entityTemplate" => fields.Resource,
                "appearance" or "appearanceName" or "meshAppearance" => fields.Appearance,
                _ => null
            };
            if (supported == false)
            {
                issues.Add($"ArchiveXL ignores {name} on {type}");
            }
            else if (supported == true && value is not YamlScalarNode { Value.Length: > 0 })
            {
                issues.Add($"{name} needs a scalar value");
            }
            else if (supported == true)
            {
                applicable = true;
            }
        }
        return applicable;
    }

    // LoadYAML / ParseSubMutations: a malformed position (3 or 4 numbers), orientation (4) or scale (3) skips the
    // whole entry. Singles are maps with an index and a transform (position: 3 or 4 numbers); without a valid expected*
    // there are none and the node is mutated as a whole; an invalid or out-of-range single is skipped on its own.
    private static XlNodeDeletion ReadMutation(YamlMappingNode node, int index, string type)
    {
        var malformed = new[] { ("position", new[] { 3, 4 }), ("orientation", new[] { 4 }), ("scale", new[] { 3 }) }
            .Where(t => Child(node, t.Item1) is { } value && !HasNumbers(value, t.Item2))
            .Select(t => t.Item1)
            .ToList();
        if (malformed.Count > 0)
        {
            return new XlNodeDeletion(index, type, SectorElementKind.None, 0, Array.Empty<int>(),
                $"malformed {string.Join(", ", malformed)}; ArchiveXL skips this mutation");
        }

        var kind = SectorElementKind.None;
        var expected = 0;
        var elements = new List<int>();
        var skipped = 0;
        foreach (var (listKey, countKey, elementKind) in new[]
                 {
                     ("actorMutations", "expectedActors", SectorElementKind.Actor),
                     ("instanceMutations", "expectedInstances", SectorElementKind.Instance),
                 })
        {
            if (Child(node, listKey) is not YamlSequenceNode singles ||
                Int(node, countKey) is not { } count || count <= 0)
            {
                continue;
            }

            kind = elementKind;
            expected = count;
            foreach (var single in singles)
            {
                if (single is YamlMappingNode map && Int(map, "index") is { } i && i >= 0 && i < count &&
                    IsValidSingleTransform(map))
                {
                    elements.Add(i);
                }
                else
                {
                    skipped++;
                }
            }
        }

        var issues = new List<string>();
        var applicable = CheckMutationFields(node, type, issues);
        if (skipped > 0)
        {
            issues.Add($"{skipped} single {(kind == SectorElementKind.Actor ? "actor" : "instance")} mutation(s) invalid or out of range; ArchiveXL skips them");
        }
        var problem = issues.Count == 0 ? null : string.Join("; ", issues);
        return new XlNodeDeletion(index, type, elements.Count > 0 ? kind : SectorElementKind.None, elements.Count > 0 ? expected : 0, elements, problem, applicable || elements.Count > 0);
    }

    private static bool IsValidSingleTransform(YamlMappingNode map)
    {
        var any = false;
        foreach (var (name, sizes) in new[] { ("position", new[] { 3, 4 }), ("orientation", new[] { 4 }), ("scale", new[] { 3 }) })
        {
            if (Child(map, name) is not { } value)
            {
                continue;
            }
            if (!HasNumbers(value, sizes))
            {
                return false;
            }
            any = true;
        }
        return any;
    }

    private static bool HasNumbers(YamlNode node, int[] sizes) =>
        node is YamlSequenceNode list && sizes.Contains(list.Children.Count) &&
        list.Children.All(c => c is YamlScalarNode { Value: { } v } &&
                               float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _));

    private static void CheckEntry(XlCheckResult result, XlNodeDeletion entry, IReadOnlyList<SectorObject> objects, bool isMutation)
    {
        var label = isMutation ? "mutation" : "removal";
        if (entry.Index < 0 || entry.Index >= objects.Count)
        {
            result.Problems.Add($"#{entry.Index} ({entry.Type}): no such nodeData entry ({label}).");
            return;
        }

        var o = objects[entry.Index];
        string? problem = null;

        if (!string.Equals(o.ClassName, entry.Type, StringComparison.Ordinal))
        {
            // checked first: with another class ArchiveXL leaves the node alone, whatever else the entry says
            problem = $"is {o.ClassName}, the file expects {entry.Type}";
        }
        else if (entry.ExpectedElements < 0)
        {
            problem = "expected* missing or a single index is invalid or out of range; ArchiveXL drops the singles and removes the whole node";
        }
        else if (entry.ElementKind != SectorElementKind.None &&
                 (entry.ElementKind != o.ElementKind || entry.ExpectedElements != o.Elements.Count))
        {
            var what = entry.ElementKind == SectorElementKind.Actor ? "actors" : "instances";
            problem = $"has {o.Elements.Count} {what}, the file expects {entry.ExpectedElements}";
        }

        if (problem is null && entry.Shapes is { Count: > 0 } shapes)
        {
            var invalid = shapes.Where(pair => !o.Elements[pair.Actor].ShapeCountKnown ||
                pair.Shape < 0 || pair.Shape >= o.Elements[pair.Actor].Shapes.Count).ToArray();
            if (invalid.Length > 0)
                problem = "shape index out of range or shape data unavailable: " +
                          string.Join(", ", invalid.Select(pair => $"[{pair.Actor}, {pair.Shape}]"));
        }

        if (isMutation && problem is null && (entry.ParseProblem is null || entry.HasApplicableMutation))
        {
            result.Mutated.Add(entry.Index);
        }

        problem ??= entry.ParseProblem;
        if (problem is not null)
        {
            result.RowProblems[entry.Index] = problem;
            result.Problems.Add($"#{entry.Index} {o.Name} ({label}): {problem}.");
        }

        // removals as ArchiveXL applies them: dropped singles mean the whole node
        if (!isMutation && (problem is null || entry.ExpectedElements < 0) &&
            string.Equals(o.ClassName, entry.Type, StringComparison.Ordinal))
        {
            result.AddRemoval(entry.ExpectedElements < 0
                ? entry with { ExpectedElements = 0, Elements = Array.Empty<int>() }
                : entry);
        }
    }

    private static YamlNode? Child(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(new YamlScalarNode(key), out var child) ? child : null;

    private static string? Scalar(YamlMappingNode node, string key) => (Child(node, key) as YamlScalarNode)?.Value;

    private static int? Int(YamlMappingNode node, string key) =>
        int.TryParse(Scalar(node, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string Normalize(string path) => path.Trim().Replace('/', '\\').TrimStart('\\').ToUpperInvariant();

    private static string FileName(string path)
    {
        var slash = path.LastIndexOfAny(['\\', '/']);
        return slash >= 0 ? path[(slash + 1)..] : path;
    }
}
