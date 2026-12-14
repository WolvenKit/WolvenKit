using System;
using System.Collections.Generic;
using System.Linq;
using WolvenKit.App.Helpers;
using Xunit;

namespace Wolvenkit.Test.App.Helpers;

/// <summary>Reading an ArchiveXL sector removal and checking it against a sector, as ArchiveXL does.</summary>
public class SectorXlCheckTests
{
    private const string Xl = """
        streaming:
          sectors:
            - path: base\worlds\03_night_city\_compiled\default\interior_-25_30_0_0.streamingsector
              expectedNodes: 3
              nodeDeletions:
                - index: 0
                  type: worldCookedStaticMeshNode
                - index: 1
                  type: worldStaticMeshNode
                - index: 2
                  type: worldInstancedMeshNode
                  expectedInstances: 3
                  instanceDeletions: [0, 2]
                - index: 7
                  type: worldStaticMeshNode
            - path: base\worlds\other.streamingsector
              expectedNodes: 1
        """;

    private static SectorObject Row(int index, string className, SectorElementKind kind = SectorElementKind.None, int elements = 0) => new()
    {
        NodeDataIndex = index, NodeIndex = index, InnerIndex = -1, ClassName = className, Group = "g", Name = $"o{index}",
        Variant = 0, VariantName = "Persistent", ElementKind = kind,
        Elements = Enumerable.Range(0, elements).Select(i => new SectorObjectElement { Index = i, Text = $"instance {i}" }).ToList(),
    };

    [Fact]
    public void Parse_ReadsSectorsAndRemovals()
    {
        var blocks = SectorXlCheck.Parse(Xl);
        Assert.Equal(2, blocks.Count);
        Assert.Equal(3, blocks[0].ExpectedNodes);
        Assert.Equal(4, blocks[0].Deletions.Count);
        Assert.Equal(SectorElementKind.Instance, blocks[0].Deletions[2].ElementKind);
        Assert.Equal(3, blocks[0].Deletions[2].ExpectedElements);
        Assert.Equal(new[] { 0, 2 }, blocks[0].Deletions[2].Elements);
    }

    [Fact]
    public void FindBlocks_ByPath_ThenByFileName()
    {
        var blocks = SectorXlCheck.Parse(Xl);
        Assert.Same(blocks[0], Assert.Single(SectorXlCheck.FindBlocks(blocks, "base/worlds/03_night_city/_compiled/default/interior_-25_30_0_0.streamingsector")));
        Assert.Same(blocks[0], Assert.Single(SectorXlCheck.FindBlocks(blocks, "my_project_copy\\interior_-25_30_0_0.streamingsector")));
        Assert.Empty(SectorXlCheck.FindBlocks(blocks, "base\\worlds\\none.streamingsector"));
    }

    [Fact]
    public void Check_FlagsWhatArchiveXlRejects()
    {
        var block = SectorXlCheck.Parse(Xl)[0];
        var rows = new List<SectorObject>
        {
            Row(0, "worldCookedStaticMeshNode"),
            Row(1, "worldCookedStaticMeshNode"), // reordered by a patch: another class now
            Row(2, "worldInstancedMeshNode", SectorElementKind.Instance, 3),
        };

        var result = SectorXlCheck.Check(block, rows);

        Assert.False(result.SectorRejected);
        Assert.Equal(new[] { 0, 2 }, result.Valid.Keys.Order());
        Assert.Contains("the file expects worldStaticMeshNode", result.RowProblems[1], StringComparison.Ordinal);
        Assert.Contains(result.Problems, p => p.StartsWith("#7 ", StringComparison.Ordinal));

        rows.Add(Row(3, "worldStaticMeshNode"));
        Assert.True(SectorXlCheck.Check(block, rows).SectorRejected);
    }

    private const string XlEdgeCases = """
        streaming:
          sectors:
            - path: base\worlds\edge.streamingsector
              expectedNodes: 4
              nodeDeletions:
                - index: 0
                  type: worldInstancedMeshNode
                  instanceDeletions: [0]
                - index: 1
                  type: worldStaticMeshNode
                  expectedInstances: 2
                  instanceDeletions: [5]
                - index: 2
                  type: worldCollisionNode
                  expectedActors: 2
                  actorDeletions: [[1, 0], [0, 1, 2]]
              nodeMutations:
                - index: 3
                  type: worldInstancedMeshNode
                  position: [1, 2, 3]
                  expectedInstances: 3
                  instanceMutations:
                    - index: 0
                      position: [1, 2, 3, 0]
                    - index: 9
                      position: [1, 2, 3, 0]
                - index: 0
                  type: worldInstancedMeshNode
                  scale: [1, 1]
        """;

    [Fact]
    public void Removals_DropSinglesLikeArchiveXl()
    {
        var deletions = SectorXlCheck.Parse(XlEdgeCases)[0].Deletions;

        // no expectedInstances: whole node
        Assert.Equal(-1, deletions[0].ExpectedElements);
        // index out of range: whole node
        Assert.Equal(-1, deletions[1].ExpectedElements);
        // a pair needs exactly two numbers: whole node
        Assert.Equal(-1, deletions[2].ExpectedElements);
    }

    [Fact]
    public void Mutations_SkipInvalidSinglesOnly()
    {
        var mutations = SectorXlCheck.Parse(XlEdgeCases)[0].Mutations;

        Assert.Equal(SectorElementKind.Instance, mutations[0].ElementKind);
        Assert.Equal(new[] { 0 }, mutations[0].Elements);
        Assert.Contains("1 single instance mutation", mutations[0].ParseProblem, StringComparison.Ordinal);
        Assert.Contains("malformed scale", mutations[1].ParseProblem, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_TypeFirst_WholeNodeRemovalOnlyForTheRightClass()
    {
        var block = SectorXlCheck.Parse(XlEdgeCases)[0];
        var rows = new List<SectorObject>
        {
            Row(0, "worldInstancedMeshNode", SectorElementKind.Instance, 3),
            Row(1, "worldInstancedMeshNode", SectorElementKind.Instance, 2), // another class than the file says
            Row(2, "worldCollisionNode", SectorElementKind.Actor, 2),
            Row(3, "worldInstancedMeshNode", SectorElementKind.Instance, 3),
        };

        var result = SectorXlCheck.Check(block, rows);

        Assert.Equal(new[] { 0, 2 }, result.Valid.Keys.Order());
        Assert.Empty(result.Valid[0].Elements);
        Assert.Contains("the file expects worldStaticMeshNode", result.RowProblems[1], StringComparison.Ordinal);
        Assert.Contains("ArchiveXL skips them", result.RowProblems[3], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<=2.5.0", false)]
    [InlineData(">=2.5.1 <2.6.0", true)]
    [InlineData("2.3.1 || 2.5.1", true)]
    [InlineData("> 2.5.1", false)]
    [InlineData("invalid", false)]
    public void GameConditionAppliesToWholeDocument(string range, bool active)
    {
        var conditions = new ArchiveXlConditions(new Version(2, 5, 1), false);
        var blocks = SectorXlCheck.Parse($"$game: '{range}'\n{Xl}", conditions);
        Assert.Equal(active ? 2 : 0, blocks.Count);
    }

    [Fact]
    public void CheckOnlyActiveEntriesAndKeepOtherBlocksWhenOneCountDiffers()
    {
        const string yaml = """
            streaming:
              $game: ">=2.5.0"
              sectors:
                - {path: a, $game: "<2.5.1", expectedNodes: 5}
                - {path: a, expectedNodes: 3}
                - path: a
                  expectedNodes: 1
                  $dlc: ep1
                  nodeDeletions:
                    - {index: 0, type: mesh, expectedInstances: 3, instanceDeletions: [0]}
                    - {index: 9, type: mesh, $dlc: none}
                - path: a
                  expectedNodes: 1
                  nodeDeletions:
                    - {index: 0, type: mesh, expectedInstances: 3, instanceDeletions: [2]}
                  nodeMutations:
                    - {index: 8, type: mesh, $game: "2.5.0"}
            """;
        var conditions = new ArchiveXlConditions(new Version(2, 5, 1), true);
        var blocks = SectorXlCheck.FindBlocks(SectorXlCheck.Parse(yaml, conditions), "a");
        Assert.Equal(3, blocks.Count);
        Assert.Equal(3, conditions.Skipped);
        var result = SectorXlCheck.CheckBlocks(blocks, [Row(0, "mesh", SectorElementKind.Instance, 3)]);
        Assert.Single(result.Problems);
        Assert.Equal(1, result.RejectedBlocks);
        Assert.Equal(new[] { 0, 2 }, result.Valid[0].Elements);
    }

    [Fact]
    public void MissingContextKeepsUnconditionalBlocksAndReportsSkippedConditions()
    {
        var context = new ArchiveXlConditions(null, null);
        var blocks = SectorXlCheck.Parse(Xl.Replace("- path: base", "- $dlc: ep1\n      path: base", StringComparison.Ordinal), context);
        Assert.Empty(blocks);
        Assert.True(context.ContextMissing);
        Assert.Equal(2, SectorXlCheck.Parse(Xl, context).Count);
    }

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(false, true, null)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, null)]
    [InlineData(true, true, null)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void ConditionalCopiesRoundTripAndLeaveEntriesAlone(bool mutation, bool game, bool? ep1)
    {
        var conditions = new ArchiveXlConditions(game ? new Version(2, 5, 1) : null, ep1);
        var rows = new[] { Row(0, "mesh") };
        string Copy(bool entriesOnly) => mutation
            ? SectorObjectList.BuildXlMutation("x", 1, rows, entriesOnly, conditions)
            : SectorObjectList.BuildXlRemoval("x", 1, rows, entriesOnly, conditions);

        var yaml = Copy(false);
        Assert.StartsWith("streaming:", yaml);
        Assert.DoesNotContain("# Game version:", yaml);
        Assert.Equal(game, yaml.Contains("$game:", StringComparison.Ordinal));
        Assert.Equal(ep1.HasValue, yaml.Contains("$dlc:", StringComparison.Ordinal));
        var entries = Copy(true);
        Assert.DoesNotContain("$game", entries);
        Assert.DoesNotContain("$dlc", entries);
        Assert.DoesNotContain("streaming:", entries);
        Assert.EndsWith(entries, yaml);
        var block = Assert.Single(SectorXlCheck.Parse(yaml, conditions));
        Assert.Single(mutation ? block.Mutations : block.Deletions);
        Assert.Equal(game, SectorXlCheck.Parse(yaml, new ArchiveXlConditions(new Version(2, 5, 0), ep1)).Count == 0);
        Assert.Equal(ep1.HasValue, SectorXlCheck.Parse(yaml, new ArchiveXlConditions(conditions.GameVersion, ep1 != true)).Count == 0);
    }

    [Theory]
    [InlineData("worldEntityNode", "appearance: burrito", true)]
    [InlineData("worldInstancedDestructibleMeshNode", "meshAppearance: red", true)]
    [InlineData("worldPopulationSpawnerNode", "appearanceName: crowd", true)]
    [InlineData("worldPopulationSpawnerNode", "resource: test.ent", false)]
    [InlineData("worldCookedStaticDecalNode", "material: logo.mi", true)]
    [InlineData("worldStaticDecalNode", "appearance: red", false)]
    [InlineData("worldCookedCollisionNode", "resource: logo.mesh", false)]
    [InlineData("worldCookedCollisionNode", "# appearance: red", true)]
    [InlineData("worldMeshNode", "mesh: [one, two]", false)]
    [InlineData("worldEntityNode", "appearance: {name: one}", false)]
    public void CheckActiveMutationFieldsByNodeType(string type, string field, bool valid)
    {
        var yaml = $"""
            streaming:
              sectors:
                - path: x
                  expectedNodes: 1
                  nodeMutations:
                    - index: 0
                      type: {type}
                      position: [1, 2, 3]
                      {field}
            """;
        var result = SectorXlCheck.Check(Assert.Single(SectorXlCheck.Parse(yaml)), [Row(0, type)]);
        Assert.Contains(0, result.Mutated); // The position still applies.
        Assert.Equal(!valid, result.RowProblems.ContainsKey(0));
        Assert.Equal(valid ? 0 : 1, result.Problems.Count);
    }

    [Fact]
    public void UnsupportedAppearanceAloneDoesNotMarkNodeAsMutated()
    {
        const string yaml = """
            streaming:
              sectors:
                - path: x
                  expectedNodes: 1
                  nodeMutations:
                    - {index: 0, type: worldCollisionNode, appearance: red}
            """;
        var result = SectorXlCheck.Check(Assert.Single(SectorXlCheck.Parse(yaml)), [Row(0, "worldCollisionNode")]);
        Assert.Empty(result.Mutated);
        Assert.Contains("ignores appearance", result.RowProblems[0]);
    }
}
