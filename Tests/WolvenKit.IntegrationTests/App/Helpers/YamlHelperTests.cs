using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using WolvenKit.App.Helpers;
using Xunit;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace WolvenKit.IntegrationTests.App.Helpers;

public class YamlHelperTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IndentsSequenceItemsAndPreservesExistingRecords(bool preserveQuotes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"wolvenkit-yaml-{Guid.NewGuid():N}.yaml");
        try
        {
            File.WriteAllText(path, "# Existing record\nItems.other:\n  value: unchanged\n");
            var modifier = new YamlMappingNode
            {
                Tag = "!append",
                Children = { { "statType", "BaseStats.DPS" }, { "value", "1.0" } }
            };
            var record = new YamlMappingNode
            {
                { "description", new YamlScalarNode("Don't change: this") { Style = ScalarStyle.DoubleQuoted } },
                { "statModifiers", new YamlSequenceNode(modifier) },
                { "nested", new YamlMappingNode { { "items", new YamlSequenceNode("first", "second") } } }
            };
            YamlHelper.RemoveInExistingFileAndAppend(path, "Items.test",
                new YamlMappingNode { { "Items.test", record } }, preserveQuotes: preserveQuotes);

            var lines = File.ReadAllLines(path);
            Assert.Contains("  statModifiers:", lines);
            Assert.Contains(lines, line => line.StartsWith("    - ", StringComparison.Ordinal));
            Assert.Contains("    items:", lines);
            Assert.Contains("      - first", lines);
            Assert.Contains("# Existing record", lines);
            var parsed = YamlHelper.ReadYamlAsNodes(path)!;
            var output = Assert.IsType<YamlMappingNode>(parsed.Children["Items.test"]);
            var modifiers = Assert.IsType<YamlSequenceNode>(output.Children["statModifiers"]);
            var entry = Assert.Single(modifiers.Children);
            if (preserveQuotes)
            {
                Assert.Equal("!append", entry.Tag.ToString());
                Assert.Equal("Don't change: this", output.Children["description"].ToString());
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void IndentsSequencesInObjectYaml()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wolvenkit-yaml-{Guid.NewGuid():N}.yaml");
        try
        {
            IDictionary<string, object> root = new ExpandoObject();
            root["items"] = new[] { "first", "second" };
            YamlHelper.WriteYaml(path, (ExpandoObject)root);
            var lines = File.ReadAllLines(path);
            Assert.Contains("items:", lines);
            Assert.Contains("  - first", lines);
            Assert.Contains("  - second", lines);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Replaces a record in a file without blank lines. The next record's name starts with the same text,
    /// and must survive together with its comment.
    /// </summary>
    [Fact]
    public void ReplacingARecordPreservesRecordsWithTheSamePrefix()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wolvenkit-yaml-{Guid.NewGuid():N}.yaml");
        try
        {
            File.WriteAllText(path,
                "Items.test:\n  value: old\n\n# inside the record\n  other: old\n" +
                "# Code for Items.test_red\nItems.test_red:\n  value: unchanged\n");
            YamlHelper.RemoveInExistingFileAndAppend(path, "Items.test",
                new YamlMappingNode { { "Items.test", new YamlMappingNode { { "value", "new" } } } },
                preserveQuotes: true);

            var parsed = YamlHelper.ReadYamlAsNodes(path)!;
            var expected = new YamlMappingNode
            {
                { "Items.test", new YamlMappingNode { { "value", "new" } } },
                { "Items.test_red", new YamlMappingNode { { "value", "unchanged" } } }
            };
            Assert.Equal(expected, parsed);
            Assert.Contains("# Code for Items.test_red", File.ReadAllLines(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RepeatedUpdatesPreserveOtherRecordsAndTaggedSequences()
    {
        var path = Path.Combine(Path.GetTempPath(), $"wolvenkit-yaml-{Guid.NewGuid():N}.yaml");
        try
        {
            File.WriteAllText(path, "# Unrelated record\nItems.other:\n  value: unchanged\n");
            var modifier = new YamlMappingNode
            {
                Tag = "!append",
                Children = { { "statType", "BaseStats.DPS" }, { "value", "1.0" } }
            };
            var mod = new YamlMappingNode
            {
                { "$base", "Items.IconicMeleeWeaponModBase" },
                { "statModifiers", new YamlSequenceNode(modifier) }
            };
            var weapon = new YamlMappingNode
            {
                { "$base", "Items.BaseWeapon" },
                { "slots", new YamlSequenceNode("Items.test_mod") }
            };

            YamlHelper.RemoveInExistingFileAndAppend(path, "Items.test_mod",
                new YamlMappingNode { { "Items.test_mod", mod } }, preserveQuotes: true);
            YamlHelper.RemoveInExistingFileAndAppend(path, "Items.test",
                new YamlMappingNode { { "Items.test", weapon } }, preserveQuotes: true);
            YamlHelper.RemoveInExistingFileAndAppend(path, "Items.test_mod",
                new YamlMappingNode { { "Items.test_mod", mod } }, preserveQuotes: true);
            YamlHelper.RemoveInExistingFileAndAppend(path, "Items.test",
                new YamlMappingNode { { "Items.test", weapon } }, preserveQuotes: true);

            var parsed = YamlHelper.ReadYamlAsNodes(path)!;
            var outputMod = Assert.IsType<YamlMappingNode>(parsed.Children["Items.test_mod"]);
            var outputWeapon = Assert.IsType<YamlMappingNode>(parsed.Children["Items.test"]);
            Assert.Equal("Items.IconicMeleeWeaponModBase", outputMod.Children["$base"].ToString());
            Assert.Equal("Items.BaseWeapon", outputWeapon.Children["$base"].ToString());
            var modifiers = Assert.IsType<YamlSequenceNode>(outputMod.Children["statModifiers"]);
            Assert.Equal("!append", Assert.Single(modifiers.Children).Tag.ToString());
            Assert.Contains("# Unrelated record", File.ReadAllLines(path));
            Assert.Equal("unchanged", ((YamlMappingNode)parsed.Children["Items.other"]).Children["value"].ToString());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
