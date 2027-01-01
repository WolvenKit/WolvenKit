using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WolvenKit.App.Helpers;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace WolvenKit.UnitTests.App.Helpers;

/// <summary>
/// Tests the YAML helpers.
/// </summary>
[TestClass]
public class YamlHelperTests
{
    [TestMethod]
    public void ReplacesNestedEntryWithoutChangingOtherText()
    {
        const string input = "# header\r\nItems.Test:\r\n  # preceding\r\n  $value:\r\n    - old # inside\r\n  # next comment\r\n  other: 'don''t change' # inline\r\n# trailing\r\n";
        const string expected = "# header\r\nItems.Test:\r\n  # preceding\r\n  $value:\r\n    - new\r\n  # next comment\r\n  other: 'don''t change' # inline\r\n# trailing\r\n";
        WithFile(input, path =>
        {
            YamlHelper.ReplaceInYaml(path, new YamlSequenceNode("new"), "Items.Test", "$value");
            Assert.AreEqual(expected, File.ReadAllText(path));
        });
    }

    [TestMethod]
    public void ReplacesFlowValueAndRetainsOtherEntries()
    {
        const string input = "first: {a: 1, b: 2}\n# keep\nsecond: yes\n";
        WithFile(input, path =>
        {
            YamlHelper.ReplaceInYaml(path, new YamlScalarNode("hello: world"), "first");
            var result = File.ReadAllText(path);
            Assert.IsTrue(result.EndsWith("\n# keep\nsecond: yes\n", StringComparison.Ordinal));
            Assert.AreEqual("hello: world", ((YamlScalarNode)YamlHelper.ReadYamlAsNodes(path)!.Children["first"]).Value);
        });
    }

    [TestMethod]
    public void ReplacesTaggedSequenceWithoutRemovingQuotes()
    {
        const string input = "items:\n  - !append-once old\nnext: ok\n";
        WithFile(input, path =>
        {
            YamlHelper.ReplaceInYaml(path, new YamlSequenceNode(
                new YamlScalarNode("new item") { Tag = "!append-once" }), "items");
            var node = (YamlSequenceNode)YamlHelper.ReadYamlAsNodes(path)!.Children["items"];
            Assert.AreEqual("new item", ((YamlScalarNode)node.Children[0]).Value);
            Assert.IsTrue(File.ReadAllText(path).EndsWith("\nnext: ok\n", StringComparison.Ordinal));
        });
    }

    [TestMethod]
    public void MissingPathAndFlowParentDoNotChangeFile()
    {
        const string input = "record: {items: old}\n";
        WithFile(input, path =>
        {
            Assert.ThrowsException<System.Collections.Generic.KeyNotFoundException>(
                () => YamlHelper.ReplaceInYaml(path, new YamlScalarNode("new"), "missing"));
            Assert.ThrowsException<InvalidOperationException>(
                () => YamlHelper.ReplaceInYaml(path, new YamlScalarNode("new"), "record", "items"));
            Assert.AreEqual(input, File.ReadAllText(path));
        });
    }

    [TestMethod]
    public void PreservesUtf8BomAndMultilineScalarBoundary()
    {
        const string input = "record: |\n  old line\nnext: value\n";
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, input, new UTF8Encoding(true));
            YamlHelper.ReplaceInYaml(path, new YamlScalarNode("new"), "record");
            var bytes = File.ReadAllBytes(path);
            Assert.AreEqual((byte)0xef, bytes[0]);
            Assert.AreEqual((byte)0xbb, bytes[1]);
            Assert.AreEqual((byte)0xbf, bytes[2]);
            Assert.AreEqual("record: new\nnext: value\n", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ReplacesEmptyValueAfterNonBmpText()
    {
        const string input = "# \U0001f600\nrecord:\n  record: # old\n  next: keep\n";
        const string expected = "# \U0001f600\nrecord:\n  record: new\n  next: keep\n";
        WithFile(input, path =>
        {
            YamlHelper.ReplaceInYaml(path, new YamlScalarNode("new"), "record", "record");
            Assert.AreEqual(expected, File.ReadAllText(path));
        });
    }

    [TestMethod]
    public void RejectsReplacementThatLeavesAnUndefinedAlias()
    {
        const string input = "record: &shared old\nother: *shared\n";
        WithFile(input, path =>
        {
            Assert.ThrowsException<YamlDotNet.Core.AnchorNotFoundException>(
                () => YamlHelper.ReplaceInYaml(path, new YamlScalarNode("new"), "record"));
            Assert.AreEqual(input, File.ReadAllText(path));
        });
    }

    [TestMethod]
    public void DoesNotFollowAliasesIntoOtherEntries()
    {
        const string input = "first: &shared\n  items: old\nsecond: *shared\n";
        WithFile(input, path =>
        {
            Assert.ThrowsException<InvalidOperationException>(
                () => YamlHelper.ReplaceInYaml(path, new YamlScalarNode("new"), "second", "items"));
            Assert.AreEqual(input, File.ReadAllText(path));
        });
    }

    [TestMethod]
    public void PreservesReplacementMultilineScalarAtEndOfFile()
    {
        WithFile("record: old", path =>
        {
            var replacement = new YamlScalarNode("first\n\n") { Style = ScalarStyle.Literal };
            YamlHelper.ReplaceInYaml(path, replacement, "record");
            Assert.AreEqual("first\n\n", ((YamlScalarNode)YamlHelper.ReadYamlAsNodes(path)!.Children["record"]).Value);
        });
    }

    private static void WithFile(string contents, Action<string> action)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, contents);
            action(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

        private const string firstLipmap = @"mod\my_mod\localization\en-us\first.lipmap";
    private const string secondLipmap = @"mod\my_mod\localization\en-us\second.lipmap";

    [TestMethod]
    public void FindsANestedMapping()
    {
        var rootNode = ParseYaml("""
                                 localization:
                                   lipmaps:
                                     en-us: first.lipmap
                                 """);

        var lipmapsNode = YamlHelper.FindNestedMapping(rootNode, "localization", "lipmaps");

        Assert.IsNotNull(lipmapsNode);
        Assert.IsTrue(lipmapsNode.Children.ContainsKey("en-us"));
    }

    [TestMethod]
    public void FindsNoMappingWhereAKeyIsMissingOrHoldsAnotherNode()
    {
        var rootNode = ParseYaml("""
                                 localization:
                                   onscreens: onscreens.json
                                 """);

        Assert.IsNull(YamlHelper.FindNestedMapping(rootNode, "localization", "lipmaps"));
        Assert.IsNull(YamlHelper.FindNestedMapping(rootNode, "localization", "onscreens"));
        Assert.AreEqual(1, rootNode.Children.Count);
    }

    [TestMethod]
    public void AddsAMissingKeyAsASingleValue()
    {
        var mappingNode = new YamlMappingNode();

        Assert.IsTrue(YamlHelper.AddToScalarOrSequence(mappingNode, "en-us", firstLipmap, StringComparison.OrdinalIgnoreCase));

        Assert.AreEqual(firstLipmap, ((YamlScalarNode)mappingNode.Children["en-us"]).Value);
    }

    [TestMethod]
    public void TurnsAnotherSingleValueIntoASequenceHoldingBoth()
    {
        var mappingNode = new YamlMappingNode { { "en-us", firstLipmap } };

        Assert.IsTrue(YamlHelper.AddToScalarOrSequence(mappingNode, "en-us", secondLipmap, StringComparison.OrdinalIgnoreCase));

        CollectionAssert.AreEqual(new[] { firstLipmap, secondLipmap }, GetSequenceValues(mappingNode, "en-us"));
    }

    [TestMethod]
    public void AppendsToASequence()
    {
        var mappingNode = new YamlMappingNode { { "en-us", new YamlSequenceNode(new YamlScalarNode(firstLipmap)) } };

        Assert.IsTrue(YamlHelper.AddToScalarOrSequence(mappingNode, "en-us", secondLipmap, StringComparison.OrdinalIgnoreCase));

        CollectionAssert.AreEqual(new[] { firstLipmap, secondLipmap }, GetSequenceValues(mappingNode, "en-us"));
    }

    [TestMethod]
    public void DoesNotAddAValueTheKeyAlreadyHolds()
    {
        var singleValue = new YamlMappingNode { { "en-us", firstLipmap } };
        var sequence = new YamlMappingNode { { "en-us", new YamlSequenceNode(new YamlScalarNode(firstLipmap)) } };

        Assert.IsFalse(YamlHelper.AddToScalarOrSequence(
            singleValue, "en-us", firstLipmap.ToUpperInvariant(), StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(YamlHelper.AddToScalarOrSequence(
            sequence, "en-us", firstLipmap.ToUpperInvariant(), StringComparison.OrdinalIgnoreCase));

        Assert.IsInstanceOfType(singleValue.Children["en-us"], typeof(YamlScalarNode));
        Assert.AreEqual(1, ((YamlSequenceNode)sequence.Children["en-us"]).Children.Count);
    }

    [TestMethod]
    public void ThrowsForAKeyHoldingAMapping()
    {
        var mappingNode = new YamlMappingNode { { "en-us", new YamlMappingNode() } };

        Assert.ThrowsException<InvalidOperationException>(() =>
            YamlHelper.AddToScalarOrSequence(mappingNode, "en-us", firstLipmap, StringComparison.OrdinalIgnoreCase));
    }

    private static YamlMappingNode ParseYaml(string yaml)
    {
        var yamlStream = new YamlStream();
        yamlStream.Load(new StringReader(yaml));
        return (YamlMappingNode)yamlStream.Documents[0].RootNode;
    }

    private static string?[] GetSequenceValues(YamlMappingNode mappingNode, string key) =>
        ((YamlSequenceNode)mappingNode.Children[key]).Children
            .Select(node => ((YamlScalarNode)node).Value)
            .ToArray();

    [TestMethod]
    public void ReplacesNestedEntryWithoutChangingOtherText()
    {
        const string input = "# header\r\nItems.Test:\r\n  # preceding\r\n  $value:\r\n    - old # inside\r\n  # next comment\r\n  other: 'don''t change' # inline\r\n# trailing\r\n";
        const string expected = "# header\r\nItems.Test:\r\n  # preceding\r\n  $value:\r\n    - new\r\n  # next comment\r\n  other: 'don''t change' # inline\r\n# trailing\r\n";
        WithFile(input, path =>
        {
            YamlHelper.ReplaceInYaml(path, new YamlSequenceNode("new"), "Items.Test", "$value");
            Assert.AreEqual(expected, File.ReadAllText(path));
        });
    }

    [TestMethod]
    public void ReplacesFlowValueAndRetainsOtherEntries()
    {
        const string input = "first: {a: 1, b: 2}\n# keep\nsecond: yes\n";
        WithFile(input, path =>
        {
            YamlHelper.ReplaceInYaml(path, new YamlScalarNode("hello: world"), "first");
            var result = File.ReadAllText(path);
            Assert.IsTrue(result.EndsWith("\n# keep\nsecond: yes\n", StringComparison.Ordinal));
            Assert.AreEqual("hello: world", ((YamlScalarNode)YamlHelper.ReadYamlAsNodes(path)!.Children["first"]).Value);
        });
    }

    [TestMethod]
    public void ReplacesTaggedSequenceWithoutRemovingQuotes()
    {
        const string input = "items:\n  - !append-once old\nnext: ok\n";
        WithFile(input, path =>
        {
            YamlHelper.ReplaceInYaml(path, new YamlSequenceNode(
                new YamlScalarNode("new item") { Tag = "!append-once" }), "items");
            var node = (YamlSequenceNode)YamlHelper.ReadYamlAsNodes(path)!.Children["items"];
            Assert.AreEqual("new item", ((YamlScalarNode)node.Children[0]).Value);
            Assert.IsTrue(File.ReadAllText(path).EndsWith("\nnext: ok\n", StringComparison.Ordinal));
        });
    }

    [TestMethod]
    public void MissingPathAndFlowParentDoNotChangeFile()
    {
        const string input = "record: {items: old}\n";
        WithFile(input, path =>
        {
            Assert.ThrowsException<System.Collections.Generic.KeyNotFoundException>(
                () => YamlHelper.ReplaceInYaml(path, new YamlScalarNode("new"), "missing"));
            Assert.ThrowsException<InvalidOperationException>(
                () => YamlHelper.ReplaceInYaml(path, new YamlScalarNode("new"), "record", "items"));
            Assert.AreEqual(input, File.ReadAllText(path));
        });
    }

    [TestMethod]
    public void PreservesUtf8BomAndMultilineScalarBoundary()
    {
        const string input = "record: |\n  old line\nnext: value\n";
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, input, new UTF8Encoding(true));
            YamlHelper.ReplaceInYaml(path, new YamlScalarNode("new"), "record");
            var bytes = File.ReadAllBytes(path);
            Assert.AreEqual((byte)0xef, bytes[0]);
            Assert.AreEqual((byte)0xbb, bytes[1]);
            Assert.AreEqual((byte)0xbf, bytes[2]);
            Assert.AreEqual("record: new\nnext: value\n", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ReplacesEmptyValueAfterNonBmpText()
    {
        const string input = "# \U0001f600\nrecord:\n  record: # old\n  next: keep\n";
        const string expected = "# \U0001f600\nrecord:\n  record: new\n  next: keep\n";
        WithFile(input, path =>
        {
            YamlHelper.ReplaceInYaml(path, new YamlScalarNode("new"), "record", "record");
            Assert.AreEqual(expected, File.ReadAllText(path));
        });
    }

    [TestMethod]
    public void RejectsReplacementThatLeavesAnUndefinedAlias()
    {
        const string input = "record: &shared old\nother: *shared\n";
        WithFile(input, path =>
        {
            Assert.ThrowsException<YamlDotNet.Core.AnchorNotFoundException>(
                () => YamlHelper.ReplaceInYaml(path, new YamlScalarNode("new"), "record"));
            Assert.AreEqual(input, File.ReadAllText(path));
        });
    }

    [TestMethod]
    public void DoesNotFollowAliasesIntoOtherEntries()
    {
        const string input = "first: &shared\n  items: old\nsecond: *shared\n";
        WithFile(input, path =>
        {
            Assert.ThrowsException<InvalidOperationException>(
                () => YamlHelper.ReplaceInYaml(path, new YamlScalarNode("new"), "second", "items"));
            Assert.AreEqual(input, File.ReadAllText(path));
        });
    }

    [TestMethod]
    public void PreservesReplacementMultilineScalarAtEndOfFile()
    {
        WithFile("record: old", path =>
        {
            var replacement = new YamlScalarNode("first\n\n") { Style = ScalarStyle.Literal };
            YamlHelper.ReplaceInYaml(path, replacement, "record");
            Assert.AreEqual("first\n\n", ((YamlScalarNode)YamlHelper.ReadYamlAsNodes(path)!.Children["record"]).Value);
        });
    }

    [TestMethod]
    public void LeavesOutItemsUsedAsBaseInAnyFile()
    {
        const string bases = "Items.Base:\n  $base: Items.GameItem\nItems.Single:\n  $base: Items.GameItem\n";
        const string items = "Items.Shirt_$(color):\n  $base: Items.Base\n  $instances:\n    - { color: red }\n    - { color: blue }\n";
        WithFile(bases, basePath => WithFile(items, itemPath =>
        {
            var records = YamlHelper.GetItemRecordsFromYaml(basePath, itemPath);

            CollectionAssert.AreEquivalent(new[] { "Items.Single", "Items.Shirt_$(color)" }, records.Keys);
            CollectionAssert.AreEqual(new[] { "" }, records["Items.Single"]);
            CollectionAssert.AreEqual(new[] { "Items.Shirt_red", "Items.Shirt_blue" }, records["Items.Shirt_$(color)"]);
        }));
    }

    [TestMethod]
    public void LeavesOutOnlyTheInstancesUsedAsBase()
    {
        const string input = "Items.Base_$(color):\n  $type: Clothing\n  $instances:\n    - { color: red }\n    - { color: blue }\n" +
                             "Items.Shirt_$(color):\n  $base: Items.Base_$(color)\n  $instances:\n    - { color: red }\n";
        WithFile(input, path =>
        {
            var records = YamlHelper.GetItemRecordsFromYaml(path);

            CollectionAssert.AreEqual(new[] { "Items.Base_blue" }, records["Items.Base_$(color)"]);
            CollectionAssert.AreEqual(new[] { "Items.Shirt_red" }, records["Items.Shirt_$(color)"]);
        });
    }

    [TestMethod]
    public void KeepsAnItemThatNamesItselfAsBase()
    {
        WithFile("Items.Shirt:\n  $base: Items.Shirt\n", path =>
            Assert.IsTrue(YamlHelper.GetItemRecordsFromYaml(path).ContainsKey("Items.Shirt")));
    }

    private static void WithFile(string contents, Action<string> action)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, contents);
            action(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
