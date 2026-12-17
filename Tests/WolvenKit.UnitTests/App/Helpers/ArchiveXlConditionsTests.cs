using System;
using System.IO;
using WolvenKit.App.Helpers;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace Wolvenkit.Test.App.Helpers;

public class ArchiveXlConditionsTests
{
    [Theory]
    [InlineData(true, "expansion.mesh")]
    [InlineData(false, "base.mesh")]
    public void PatchMapOnlyContainsActiveSources(bool ep1, string expected)
    {
        var root = Load("""
            resource:
              patch:
                $game: ">=2.5.0"
                base.mesh: {$dlc: none, targets: [a.mesh]}
                expansion.mesh: {$dlc: ep1, targets: [b.mesh]}
            """);
        var context = new ArchiveXlConditions(new Version(2, 5, 1), ep1);
        Assert.True(context.Apply(root));
        var patches = Assert.IsType<YamlMappingNode>(root["resource"]["patch"]);
        var entry = Assert.Single(patches.Children);
        Assert.Equal(expected, entry.Key.ToString());
        Assert.False(((YamlMappingNode)entry.Value).Children.ContainsKey("$dlc"));
    }

    [Fact]
    public void PatchSequencePreservesOrderAndRejectsNonScalarConditions()
    {
        var root = Load("""
            resource:
              patch:
                - {source: a.mesh, targets: [x.mesh]}
                - {source: b.mesh, $dlc: [ep1], targets: [x.mesh]}
                - {source: c.mesh, $game: ">=2.5.1", targets: [x.mesh]}
            """);
        var context = new ArchiveXlConditions(new Version(2, 5, 1), true);
        Assert.True(context.Apply(root));
        var patches = Assert.IsType<YamlSequenceNode>(root["resource"]["patch"]);
        Assert.Collection(patches.Children,
            node => Assert.Equal("a.mesh", node["source"].ToString()),
            node => Assert.Equal("c.mesh", node["source"].ToString()));
    }

    private static YamlNode Load(string text)
    {
        var stream = new YamlStream();
        using var reader = new StringReader(text);
        stream.Load(reader);
        return stream.Documents[0].RootNode;
    }
}
