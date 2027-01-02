using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WolvenKit.App.Helpers;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.Types;

namespace WolvenKit.UnitTests.App.Helpers;

[TestClass]
public class DialogueLineCleanupHelperTests
{
    private const string s_customWem = @"base\localization\en-us\vo\custom.wem";
    private const string s_vanillaWem = @"base\localization\en-us\vo\vanilla.wem";

    [TestMethod]
    public void CountsOnlyLocstringsOfLinesThatADialogEventPlays()
    {
        var (file, scene) = CreateScene(playedItemIds: [1], lines: [(1, 100), (257, 200)]);

        var played = DialogueLineCleanupHelper.GetPlayedLocstringIds(file, scene);

        CollectionAssert.AreEquivalent(new ulong[] { 100 }, played.ToArray());
    }

    [TestMethod]
    public void CountsLocstringsOfAllChoiceOptions()
    {
        var (file, scene) = CreateScene(playedItemIds: [1], lines: [(1, 100), (257, 200)]);
        scene.ScreenplayStore.Options.Add(new scnscreenplayChoiceOption
        {
            ItemId = new scnscreenplayItemId { Id = 2 }, LocstringId = new scnlocLocstringId { Ruid = 300 }
        });

        var played = DialogueLineCleanupHelper.GetPlayedLocstringIds(file, scene);

        CollectionAssert.AreEquivalent(new ulong[] { 100, 300 }, played.ToArray());
    }

    [TestMethod]
    public void KeepsALocstringThatAPlayedLineSharesWithAnUnplayedOne()
    {
        var (file, scene) = CreateScene(playedItemIds: [1], lines: [(1, 100), (257, 100)]);

        var played = DialogueLineCleanupHelper.GetPlayedLocstringIds(file, scene);

        CollectionAssert.AreEquivalent(new ulong[] { 100 }, played.ToArray());
    }

    [TestMethod]
    public void LeavesTheScreenplayStoreAlone()
    {
        var (file, scene) = CreateScene(playedItemIds: [1], lines: [(1, 100), (257, 200)]);

        DialogueLineCleanupHelper.GetPlayedLocstringIds(file, scene);

        CollectionAssert.AreEqual(new uint[] { 1, 257 }, scene.ScreenplayStore.Lines.Select(l => (uint)l.ItemId.Id).ToArray());
    }

    [TestMethod]
    public void RemovesVoiceMapEntriesThatNoPlayedLineUses()
    {
        var voiceMap = CreateVoiceMap((100, s_customWem), (200, s_customWem), (300, s_customWem));

        var unused = DialogueLineCleanupHelper.FindUnusedEntries(voiceMap, [100, 300], _ => false);

        Assert.AreEqual(1, unused.Count);
        Assert.AreEqual(200ul, (ulong)unused[0].StringId);
    }

    [TestMethod]
    public void KeepsVoiceMapEntriesThatPointToGameFiles()
    {
        var voiceMap = CreateVoiceMap((100, s_customWem), (200, s_vanillaWem));

        var unused = DialogueLineCleanupHelper.FindUnusedEntries(voiceMap, [], path => path == s_vanillaWem);

        Assert.AreEqual(1, unused.Count);
        Assert.AreEqual(100ul, (ulong)unused[0].StringId);
    }

    private static (CR2WFile File, scnSceneResource Scene) CreateScene(
        uint[] playedItemIds,
        (uint ItemId, ulong LocstringId)[] lines)
    {
        var node = new scnSectionNode();
        foreach (var itemId in playedItemIds)
        {
            node.Events.Add(new CHandle<scnSceneEvent>(new scnDialogLineEvent
            {
                ScreenplayLineId = new scnscreenplayItemId { Id = itemId }
            }));
        }

        var graph = new scnSceneGraph();
        graph.Graph.Add(new CHandle<scnSceneGraphNode>(node));

        var scene = new scnSceneResource { SceneGraph = new CHandle<scnSceneGraph>(graph) };
        foreach (var (itemId, locstringId) in lines)
        {
            scene.ScreenplayStore.Lines.Add(new scnscreenplayDialogLine
            {
                ItemId = new scnscreenplayItemId { Id = itemId },
                LocstringId = new scnlocLocstringId { Ruid = locstringId }
            });
        }

        return (new CR2WFile { RootChunk = scene }, scene);
    }

    private static locVoiceoverMap CreateVoiceMap(params (ulong StringId, string WemPath)[] entries)
    {
        var voiceMap = new locVoiceoverMap();
        foreach (var (stringId, wemPath) in entries)
        {
            voiceMap.Entries.Add(new locVoLineEntry
            {
                StringId = stringId,
                FemaleResPath = new CResourceAsyncReference<locVoResource>(wemPath, InternalEnums.EImportFlags.Soft),
                MaleResPath = new CResourceAsyncReference<locVoResource>(wemPath, InternalEnums.EImportFlags.Soft)
            });
        }

        return voiceMap;
    }
}
