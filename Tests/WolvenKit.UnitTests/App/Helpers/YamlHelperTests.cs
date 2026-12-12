using System;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WolvenKit.App.Helpers;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace WolvenKit.UnitTests.App.Helpers;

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
}
