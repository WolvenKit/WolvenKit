using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Text;
using DynamicData;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;

namespace WolvenKit.App.Helpers;

public static class YamlHelper
{
    public static YamlMappingNode CreateLocalizationNode(string jsonRelPath) =>
        new() { { "onscreens", new YamlMappingNode { { "en-us", jsonRelPath } } } };

    public static YamlMappingNode CreateScopeNode(string scopeName, List<string> scopeValues)
    {
        var scopeNode = new YamlSequenceNode();
        foreach (var str in scopeValues)
        {
            scopeNode.Add(str);
        }

        return new YamlMappingNode
        {
            { "scope", new YamlMappingNode { { scopeName, scopeNode } } }
        };
    }

    public static YamlMappingNode EnsureNestedMapping(YamlMappingNode rootNode, params string[] names)
    {
        if (names.Length == 0)
        {
            return rootNode;
        }

        var currentNode = rootNode;
        foreach (var name in names)
        {
            if (!currentNode.Children.TryGetValue(name, out var child))
            {
                var newNode = new YamlMappingNode();
                currentNode.Add(name, newNode);
                currentNode = newNode;
            }
            else if (child is YamlMappingNode existingNode)
            {
                currentNode = existingNode;
            }
            else
            {
                throw new InvalidOperationException($"Node '{name}' exists but is not a mapping node.");
            }
        }

        return currentNode;
    }

    /// <summary>
    /// Replaces an existing mapping entry in place. Comments and formatting within that entry
    /// are replaced; text outside it is left unchanged. Paths contain mapping keys, not indexes.
    /// </summary>
    public static void ReplaceInYaml(string absolutePath, YamlNode replacement, params string[] names)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        if (names.Length == 0)
        {
            throw new ArgumentException("A YAML mapping path is required.", nameof(names));
        }

        string text;
        Encoding encoding;
        using (var reader = new StreamReader(absolutePath, new UTF8Encoding(false, true), true))
        {
            text = reader.ReadToEnd();
            encoding = reader.CurrentEncoding;
        }

        var stream = new YamlStream();
        stream.Load(new StringReader(text));
        if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode mapping)
        {
            throw new InvalidOperationException("The YAML file must contain one document with a mapping root.");
        }

        YamlScalarNode? key = null;
        YamlNode? value = null;
        for (var i = 0; i < names.Length; i++)
        {
            if (mapping.Style == MappingStyle.Flow)
            {
                throw new InvalidOperationException("Replacing an entry inside a flow mapping is not supported.");
            }

            var entry = mapping.Children.FirstOrDefault(pair => pair.Key is YamlScalarNode scalar && scalar.Value == names[i]);
            if (entry.Key is not YamlScalarNode foundKey)
            {
                throw new KeyNotFoundException($"YAML mapping key '{names[i]}' was not found.");
            }

            key = foundKey;
            value = entry.Value;
            if (value.Start.Index < key.End.Index)
            {
                throw new InvalidOperationException("Replacing or traversing an alias is not supported.");
            }
            if (i < names.Length - 1)
            {
                mapping = value as YamlMappingNode
                    ?? throw new InvalidOperationException($"YAML mapping key '{names[i]}' is not a mapping.");
            }
        }

        var start = checked((int)key!.Start.Index);
        var lineStart = text.LastIndexOf('\n', Math.Max(0, start - 1)) + 1;
        var indentation = text[lineStart..start];
        if (indentation.Any(c => c != ' '))
        {
            throw new InvalidOperationException("Replacing an entry that does not start on its own line is not supported.");
        }

        var parser = new Parser(new StringReader(text));
        var found = false;
        var depth = 0;
        var end = start;
        while (parser.MoveNext())
        {
            var current = parser.Current ?? throw new InvalidOperationException("The YAML parser returned no event.");
            if (!found)
            {
                if (current.Start.Index != value!.Start.Index ||
                    !((value is YamlScalarNode && current is Scalar) ||
                      (value is YamlMappingNode && current is MappingStart) ||
                      (value is YamlSequenceNode && current is SequenceStart)))
                {
                    continue;
                }

                found = true;
            }

            depth += current.NestingIncrease;
            if (current.End.Index > current.Start.Index || current is Scalar)
            {
                end = Math.Max(end, checked((int)current.End.Index));
            }
            else if (current.Start.Index < text.Length &&
                     ((current is MappingEnd && text[checked((int)current.Start.Index)] == '}') ||
                      (current is SequenceEnd && text[checked((int)current.Start.Index)] == ']')))
            {
                end = Math.Max(end, checked((int)current.Start.Index + 1));
            }

            if (depth == 0)
            {
                break;
            }
        }

        if (!found || end <= start)
        {
            throw new InvalidOperationException("Could not locate the YAML entry in the source text.");
        }

        var lineEnd = text.IndexOfAny(['\r', '\n'], end);
        if (lineEnd < 0)
        {
            lineEnd = text.Length;
        }
        if (text[end..lineEnd].TrimStart().StartsWith('#'))
        {
            end = lineEnd;
        }

        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var serializer = new SerializerBuilder().WithIndentedSequences().Build();
        var serialized = serializer.Serialize(new YamlMappingNode { { key, replacement } })
            .Replace("\r\n", "\n");
        if (serialized.EndsWith('\n'))
        {
            serialized = serialized[..^1];
        }
        serialized = serialized.Replace("\n", newline + indentation);
        if ((end > 0 && text[end - 1] == '\n') || end == text.Length)
        {
            serialized += newline;
        }

        var result = text[..start] + serialized + text[end..];
        var validated = new YamlStream();
        validated.Load(new StringReader(result));
        using var writer = new StreamWriter(absolutePath, false, encoding);
        writer.Write(result);
    }


    /// <summary>
    /// Finds an existing nested mapping without modifying the YAML tree.
    /// </summary>
    /// <returns>The mapping, or <see langword="null"/> if the path is missing or invalid.</returns>
    public static YamlMappingNode? FindNestedMapping(YamlMappingNode rootNode, params string[] names)
    {
        var currentNode = rootNode;
        foreach (var name in names)
        {
            if (!currentNode.Children.TryGetValue(name, out var child) || child is not YamlMappingNode childMapping)
            {
                return null;
            }

            currentNode = childMapping;
        }

        return currentNode;
    }

    /// <summary>
    /// Adds a unique value to an ArchiveXL scalar-or-sequence field.
    /// </summary>
    /// <remarks>A different scalar is converted into a sequence containing both values.</remarks>
    /// <returns>Whether the mapping changed.</returns>
    /// <exception cref="InvalidOperationException">The key holds neither a scalar nor a sequence node.</exception>
    public static bool AddToScalarOrSequence(
        YamlMappingNode mappingNode,
        string key,
        string value,
        StringComparison comparisonType)
    {
        if (!mappingNode.Children.TryGetValue(key, out var existingNode) ||
            existingNode is YamlScalarNode { Value: null or "" })
        {
            mappingNode.Children[key] = new YamlScalarNode(value);
            return true;
        }

        if (existingNode is YamlSequenceNode sequence)
        {
            if (sequence.Children.Any(HoldsValue))
            {
                return false;
            }

            sequence.Add(value);
            return true;
        }

        if (existingNode is not YamlScalarNode scalar)
        {
            throw new InvalidOperationException($"Node '{key}' exists but is neither a scalar nor a sequence node.");
        }

        if (HoldsValue(scalar))
        {
            return false;
        }

        mappingNode.Children[key] = new YamlSequenceNode(scalar, new YamlScalarNode(value));
        return true;

        bool HoldsValue(YamlNode node) =>
            node is YamlScalarNode { Value: { } nodeValue } && string.Equals(nodeValue, value, comparisonType);
    }

    /// <summary>
    /// Finds an existing nested mapping without modifying the YAML tree.
    /// </summary>
    /// <returns>The mapping, or <see langword="null"/> if the path is missing or invalid.</returns>
    public static YamlMappingNode? FindNestedMapping(YamlMappingNode rootNode, params string[] names)
    {
        var currentNode = rootNode;
        foreach (var name in names)
        {
            if (!currentNode.Children.TryGetValue(name, out var child) || child is not YamlMappingNode childMapping)
            {
                return null;
            }

            currentNode = childMapping;
        }

        return currentNode;
    }

    /// <summary>
    /// Adds a unique value to an ArchiveXL scalar-or-sequence field.
    /// </summary>
    /// <remarks>A different scalar is converted into a sequence containing both values.</remarks>
    /// <returns>Whether the mapping changed.</returns>
    /// <exception cref="InvalidOperationException">The key holds neither a scalar nor a sequence node.</exception>
    public static bool AddToScalarOrSequence(
        YamlMappingNode mappingNode,
        string key,
        string value,
        StringComparison comparisonType)
    {
        if (!mappingNode.Children.TryGetValue(key, out var existingNode) ||
            existingNode is YamlScalarNode { Value: null or "" })
        {
            mappingNode.Children[key] = new YamlScalarNode(value);
            return true;
        }

        if (existingNode is YamlSequenceNode sequence)
        {
            if (sequence.Children.Any(HoldsValue))
            {
                return false;
            }

            sequence.Add(value);
            return true;
        }

        if (existingNode is not YamlScalarNode scalar)
        {
            throw new InvalidOperationException($"Node '{key}' exists but is neither a scalar nor a sequence node.");
        }

        if (HoldsValue(scalar))
        {
            return false;
        }

        mappingNode.Children[key] = new YamlSequenceNode(scalar, new YamlScalarNode(value));
        return true;

        bool HoldsValue(YamlNode node) =>
            node is YamlScalarNode { Value: { } nodeValue } && string.Equals(nodeValue, value, comparisonType);
    }

    /// <summary>
    /// Appending to parsed yaml will not preserve comments, and also wreak havoc with formatting by trimming all whitespaces.
    /// For that reason, we're parsing first and appending later.
    /// </summary>
    public static void RemoveInExistingFileAndAppend(string absolutePath, string recordName, YamlMappingNode rootNode,
        string[]? prependingFileComment = null)
    {
        if (Path.GetDirectoryName(absolutePath) is string path && !Directory.Exists(path))
        {
            Directory.CreateDirectory(path);
        }

        List<string> existingFileContents = [];

        // If the file exists, remove the record's data
        if (File.Exists(absolutePath) && File.ReadAllLines(absolutePath) is var fileContent)
        {
            if (!fileContent.Any(l => l.Contains($"{recordName}:")))
            {
                existingFileContents.AddRange(fileContent);
            }
            else
            {
                var isInExistingRecord = false;
                existingFileContents.AddRange(fileContent
                    .Where(f =>
                    {
                        if (f.Contains($"{recordName}:"))
                        {
                            isInExistingRecord = true;
                        }

                        // remove comments that contain the record name, since they'll be regenerated
                        if (f.StartsWith('#') && f.Contains($"{recordName.Replace("$(base_color)", "")}"))
                        {
                            return false;
                        }

                        if (isInExistingRecord && !f.Contains(recordName) && !f.StartsWith(' '))
                        {
                            isInExistingRecord = false;
                        }

                        return !isInExistingRecord;
                    })
                );
                while (existingFileContents.Count > 0 && string.IsNullOrEmpty(existingFileContents[0].Trim()))
                {
                    existingFileContents.RemoveAt(0);
                }

                existingFileContents.AddRange([string.Empty, string.Empty], 0);
            }
        }


        var serializer = new SerializerBuilder().WithDefaultScalarStyle(ScalarStyle.Folded).WithIndentedSequences()
            .Build();
        var yaml = serializer.Serialize(rootNode).Replace("'", "");

        // Append record at end of file
        if (!string.IsNullOrWhiteSpace(existingFileContents.Last()))
        {
            existingFileContents.Add("");
        }

        existingFileContents.AddRange(yaml.Split(Environment.NewLine));

        if (prependingFileComment is not null && prependingFileComment.Length > 0)
        {
            existingFileContents.AddRange(prependingFileComment.Select(s => s.StartsWith("# ") ? s : $"# {s}"), 0);
            existingFileContents.AddRange([""], prependingFileComment.Length);
        }

        File.WriteAllLines(absolutePath, existingFileContents);
    }

    public static void WriteYaml(string absolutePath, YamlMappingNode rootNode, string[]? prependingFileComment = null)
    {
        if (Path.GetDirectoryName(absolutePath) is string path && !Directory.Exists(path))
        {
            Directory.CreateDirectory(path);
        }

        var serializer = new SerializerBuilder().WithIndentedSequences().Build();
        var yaml = serializer.Serialize(rootNode);

        using var writer = new StreamWriter(absolutePath);
        writer.Write(yaml.Replace("'", ""));
        writer.Close();

        if (prependingFileComment is null || prependingFileComment.Length == 0)
        {
            return;
        }

        var fileContents = File.ReadAllLines(absolutePath).ToList();
        fileContents.AddRange(prependingFileComment.Select(s => s.StartsWith("# ") ? s : $"# {s}"), 0);
        File.WriteAllLines(absolutePath, fileContents);
    }

    public static void WriteYaml(string absolutePath, ExpandoObject rootNode, string[]? prependingFileComment = null)
    {
        if (Path.GetDirectoryName(absolutePath) is string path && !Directory.Exists(path))
        {
            Directory.CreateDirectory(path);
        }
        var serializer = new Serializer();
        var yamlString = serializer.Serialize(rootNode);
        var filePath = Path.Join(absolutePath);
        File.WriteAllText(filePath, yamlString);

        if (prependingFileComment is null || prependingFileComment.Length == 0)
        {
            return;
        }

        var fileContents = File.ReadAllLines(absolutePath).ToList();
        fileContents.AddRange(prependingFileComment.Select(s => s.StartsWith("# ") ? s : $"# {s}"), 0);
        File.WriteAllLines(absolutePath, fileContents);
    }

    public static ExpandoObject? ReadYamlAsObject(string absolutePath)
    {
        if (!File.Exists(absolutePath))
        {
            return null;
        }

        var yamlText = File.ReadAllText(absolutePath);
        var jsonText = Modkit.Resources.YamlHelper.YamlToJson(yamlText);
        return JsonConvert.DeserializeObject<ExpandoObject>(jsonText, new ExpandoObjectConverter());
    }

    public static YamlMappingNode? ReadYamlAsNodes(string absolutePath)
    {
        if (!File.Exists(absolutePath))
        {
            return null;
        }

        var yamlText = File.ReadAllText(absolutePath);
        var yamlStream = new YamlStream();
        using (var reader = new StringReader(yamlText))
        {
            yamlStream.Load(reader);
        }

        if (yamlStream.Documents.Count == 0)
        {
            return null;
        }

        return yamlStream.Documents[0].RootNode as YamlMappingNode;
    }

    public static void AddPropertyRecursive(IDictionary<string, object> dict, object property, params string[] names)
    {
        if (names.Length == 0)
        {
            return;
        }

        while (names.Length > 1)
        {
            var name = names[0];
            names = names.Skip(1).ToArray();
            if (!dict.TryGetValue(name, out var value))
            {
                dict.Add(name, new Dictionary<string, object>());
            }

            if (dict[name] is IDictionary<string, object> child)
            {
                dict = child;
            }
        }

        dict[names[0]] = property;
    }

    public static object? GetPropertyRecursive(IDictionary<string, object> dict, params string[] names)
    {
        if (names.Length == 0)
        {
            return null;
        }

        while (names.Length > 1)
        {
            var name = names[0];
            names = names.Skip(1).ToArray();
            if (!dict.TryGetValue(names[0], out var value))
            {
                return null;
            }

            if (dict[name] is IDictionary<string, object> child)
            {
                dict = child;
            }
        }

        return dict[names[0]];
    }

    public static Dictionary<string, List<string>> GetItemRecordsFromYaml(string absolutePath)
    {
        Dictionary<string, List<string>> ret = [];
        if (ReadYamlAsObject(absolutePath) is not ExpandoObject yaml || yaml.AsReadOnly() is not { } yamlDict ||
            yamlDict.Count == 0)
        {
            return ret;
        }


        foreach (var itemKey in yamlDict.Keys.Where(key => key.StartsWith("Items.")))
        {
            if (!yamlDict.TryGetValue(itemKey, out var itemValue) || itemValue is not ExpandoObject value ||
                value.AsReadOnly() is not { } itemDict || itemDict.Count == 0)
            {
                continue;
            }

            ret.TryAdd(itemKey, []);

            if (!itemDict.TryGetValue("$instances", out var inst) || inst is not List<Object> instances)
            {
                ret[itemKey].Add("");
                continue;
            }

            foreach (var i in instances.OfType<ExpandoObject>().Select(i => i.AsReadOnly()))
            {
                var itemName = itemKey.Replace('{', '(').Replace('}', ')');
                foreach (var iKey in i.Keys)
                {
                    itemName = itemName.Replace($"$({iKey})", $"{i[iKey]}");
                }

                ret[itemKey].Add(itemName);
            }
        }

        return ret;
    }

    public static void AddResourcePatchEntry(string xlAbsolutePath, string patchSource,
        HashSet<string> patchlings)
    {
        if (!File.Exists(xlAbsolutePath))
        {
            return;
        }

        var rootNode = ReadYamlAsNodes(xlAbsolutePath) ?? new YamlMappingNode();


        var resourceNode = EnsureNestedMapping(rootNode, "resource");
        var patchNode = EnsureNestedMapping(rootNode, "resource", "patch");

        if (patchlings.Count == 0)
        {
            resourceNode.Children.Remove(new YamlScalarNode(patchSource));
            return;
        }

        foreach (var patchling in patchlings.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            AddToScalarOrSequence(patchNode, patchSource, patchling, StringComparison.OrdinalIgnoreCase);
        }

        WriteYaml(xlAbsolutePath, rootNode);
    }


    public static YamlNode ToSequenceNode(List<string> existingItems, string tag)
    {
        if (!tag.StartsWith($"!"))
        {
            tag = $"!{tag}";
        }

        return new YamlSequenceNode(existingItems.Distinct()
            .Select(i => i.Replace(tag, "").Replace(tag.Replace("!", ""), "").Trim())
            .Select(i => new YamlScalarNode(i) { Tag = tag }));
    }

    public static List<string> FromSequenceNode(YamlSequenceNode sequenceNode) => sequenceNode.Children
        .OfType<YamlScalarNode>().Select(x => x.Value).OfType<string>()
        .Select(x => x.Split(" ").Last()) // remove tags
        .ToList();
}
