using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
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
    private sealed class TaggedMappingEmitter(IEmitter emitter) : IEmitter
    {
        public void Emit(ParsingEvent @event)
        {
            if (@event is MappingStart mapping && !mapping.Tag.IsEmpty)
            {
                @event = new MappingStart(mapping.Anchor, mapping.Tag, false, mapping.Style);
            }

            emitter.Emit(@event);
        }
    }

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
    /// Replaces the record in place, or appends it to the end of the file if it doesn't exist yet.
    /// The order matters: TweakXL can only clone records that come earlier in the file.
    /// Works on the file's text, because writing parsed yaml drops comments and formatting.
    /// </summary>
    public static void ReplaceOrAppendRecord(string absolutePath, string recordName, YamlMappingNode rootNode,
        string[]? prependingFileComment = null, bool preserveQuotes = false)
    {
        if (Path.GetDirectoryName(absolutePath) is string path && !Directory.Exists(path))
        {
            Directory.CreateDirectory(path);
        }

        List<string> linesBefore = [];
        List<string> linesAfter = [];

        if (File.Exists(absolutePath))
        {
            var fileContent = File.ReadAllLines(absolutePath);
            var recordStart = Array.FindIndex(fileContent, l => IsRecordStart(l, recordName));
            if (recordStart < 0)
            {
                linesBefore.AddRange(fileContent);
            }
            else
            {
                var recordEnd = FindRecordEnd(fileContent, recordStart);
                linesBefore.AddRange(fileContent[..recordStart].Where(IsNotGeneratedComment));
                linesAfter.AddRange(fileContent[recordEnd..].Where(IsNotGeneratedComment)
                    .SkipWhile(string.IsNullOrWhiteSpace));
            }
        }

        while (linesBefore.Count > 0 && string.IsNullOrWhiteSpace(linesBefore[^1]))
        {
            linesBefore.RemoveAt(linesBefore.Count - 1);
        }

        string yaml;
        if (preserveQuotes)
        {
            using var writer = new StringWriter();
            var settings = new EmitterSettings().WithIndentedSequences();
            new YamlStream(new YamlDocument(rootNode)).Save(new TaggedMappingEmitter(new Emitter(writer, settings)), false);
            yaml = writer.ToString();
            if (yaml.StartsWith("---" + Environment.NewLine))
            {
                yaml = yaml[("---" + Environment.NewLine).Length..];
            }
            if (yaml.EndsWith("..." + Environment.NewLine))
            {
                yaml = yaml[..^("..." + Environment.NewLine).Length];
            }
        }
        else
        {
            var serializer = new SerializerBuilder().WithDefaultScalarStyle(ScalarStyle.Folded).WithIndentedSequences()
                .Build();
            yaml = serializer.Serialize(rootNode).Replace("'", "");
        }

        List<string> recordLines = [];
        if (prependingFileComment is { Length: > 0 })
        {
            recordLines.AddRange(prependingFileComment.Select(s => s.StartsWith("# ") ? s : $"# {s}"));
            recordLines.Add("");
        }

        recordLines.AddRange(yaml.TrimEnd().Split(Environment.NewLine));

        if (linesBefore.Count > 0)
        {
            linesBefore.Add("");
        }

        if (linesAfter.Count > 0)
        {
            recordLines.Add("");
        }

        File.WriteAllLines(absolutePath, [.. linesBefore, .. recordLines, .. linesAfter]);
        return;

        bool IsNotGeneratedComment(string line) =>
            !IsGeneratedComment(line, recordName, prependingFileComment ?? []);
    }

    private static bool IsRecordStart(string line, string recordName) =>
        line.Replace("\"", "").Replace("'", "").StartsWith($"{recordName}:");

    /// <summary>
    /// A record ends after its last indented line. Blank lines and comments between indented lines belong to it.
    /// </summary>
    private static int FindRecordEnd(string[] lines, int recordStart)
    {
        var recordEnd = recordStart + 1;
        for (var i = recordEnd; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]) || lines[i].StartsWith('#'))
            {
                continue;
            }

            if (!lines[i].StartsWith(' '))
            {
                break;
            }

            recordEnd = i + 1;
        }

        return recordEnd;
    }

    /// <summary>
    /// Item codes for the record, which will be regenerated. For records with $(base_color), the variants may have
    /// changed, so this matches the start of the record name.
    /// </summary>
    private static bool IsGeneratedComment(string line, string recordName, string[] newComments) =>
        line.StartsWith('#') &&
        (newComments.Contains(line.TrimStart('#', ' ')) ||
         (recordName.Contains("$(base_color)") && line.Contains(recordName.Replace("$(base_color)", ""))));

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
        var serializer = new SerializerBuilder().WithIndentedSequences().Build();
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


}
