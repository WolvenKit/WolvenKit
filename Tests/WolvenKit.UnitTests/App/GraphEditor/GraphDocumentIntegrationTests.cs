using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using WolvenKit.App.Factories;
using WolvenKit.App.Services;
using WolvenKit.App.ViewModels.Documents;
using WolvenKit.App.ViewModels.GraphEditor;
using WolvenKit.App.ViewModels.GraphEditor.Nodes.Quest;
using WolvenKit.App.ViewModels.GraphEditor.Nodes.Quest.Internal;
using WolvenKit.App.ViewModels.GraphEditor.Nodes.Scene;
using WolvenKit.App.ViewModels.GraphEditor.Nodes.Scene.Internal;
using WolvenKit.RED4.Types;
using WolvenKit.UnitTests.App.GraphEditor.Shared;
using Point = System.Windows.Point;

namespace WolvenKit.UnitTests.App.GraphEditor;

[TestClass]
[DoNotParallelize]
public class GraphDocumentIntegrationTests
{
    [TestMethod]
    public void QuestGraphMutationsMarkDocumentDirty()
    {
        using var fixture = new GraphDocumentTestFixture("mod\\test.questphase");
        var start = new questStartNodeDefinition { Id = 1 };
        GraphTestHelpers.AddQuestSocket(start, "Out", Enums.questSocketType.Output);
        var end = new questEndNodeDefinition { Id = 2 };
        GraphTestHelpers.AddQuestSocket(end, "In", Enums.questSocketType.Input);
        var graphData = GraphTestHelpers.CreateQuestGraph(start, end);
        using var graph = RedGraph.GenerateQuestGraph("test.questphase", graphData, Mock.Of<INodeWrapperFactory>());
        AttachDocument(graph, fixture.Document);

        graph.CreateQuestNode(typeof(questFactsDBManagerNodeDefinition), new Point());
        Assert.IsTrue(fixture.Document.IsDirty);

        fixture.Document.SetIsDirty(false);
        graph.PendingConnection.Source = graph.Nodes.OfType<questStartNodeDefinitionWrapper>().Single().Output.Single();
        graph.PendingConnection.Target = graph.Nodes.OfType<questEndNodeDefinitionWrapper>().Single().Input.Single();
        graph.Connect();
        Assert.IsTrue(fixture.Document.IsDirty);

        fixture.Document.SetIsDirty(false);
        graph.RemoveQuestConnectionPublic(graph.Connections.Cast<QuestConnectionViewModel>().Single());
        Assert.IsTrue(fixture.Document.IsDirty);

        fixture.Document.SetIsDirty(false);
        graph.RemoveNode(graph.Nodes.OfType<questFactsDBManagerNodeDefinitionWrapper>().Single());
        Assert.IsTrue(fixture.Document.IsDirty);
    }

    [TestMethod]
    public void QuestGraphRenumberingUsesCanvasOrderAndRemapsMarkerIds()
    {
        using var fixture = new GraphDocumentTestFixture("mod\\test.questphase");
        var start = new questStartNodeDefinition { Id = 10 };
        var output = GraphTestHelpers.AddQuestSocket(start, "Out", Enums.questSocketType.Output);
        var end = new questEndNodeDefinition { Id = 5 };
        var input = GraphTestHelpers.AddQuestSocket(end, "In", Enums.questSocketType.Input);
        GraphTestHelpers.ConnectQuestSockets(output, input);
        var marker = new questDeletionMarkerNodeDefinition { Id = 20 };
        marker.DeletedNodeIds.Add(10);
        marker.DeletedNodeIds.Add(999);
        var graphData = GraphTestHelpers.CreateQuestGraph(start, end, marker);
        using var graph = RedGraph.GenerateQuestGraph("test.questphase", graphData, Mock.Of<INodeWrapperFactory>());
        AttachDocument(graph, fixture.Document);

        graph.Nodes.Single(node => ReferenceEquals(node.Data, start)).Location = new Point(50, 20);
        graph.Nodes.Single(node => ReferenceEquals(node.Data, end)).Location = new Point(50, 10);
        graph.Nodes.Single(node => ReferenceEquals(node.Data, marker)).Location = new Point(80, 0);

        var renumbered = graph.RenumberNodeIds();

        Assert.AreEqual(3, renumbered);
        Assert.AreEqual((ushort)2, (ushort)start.Id);
        Assert.AreEqual((ushort)1, (ushort)end.Id);
        Assert.AreEqual((ushort)3, (ushort)marker.Id);
        Assert.AreEqual((ushort)2, (ushort)marker.DeletedNodeIds[0]);
        Assert.AreEqual((ushort)999, (ushort)marker.DeletedNodeIds[1]);
        Assert.AreEqual((uint)2, graph.Connections.Single().Source.OwnerId);
        Assert.AreEqual((uint)1, graph.Connections.Single().Target.OwnerId);
        Assert.AreEqual("[2]", graph.Nodes.Single(node => ReferenceEquals(node.Data, start)).NodeIdText);
        Assert.IsTrue(fixture.Document.IsDirty);
        fixture.Document.SetIsDirty(false);
        Assert.AreEqual(0, graph.RenumberNodeIds());
        Assert.IsFalse(fixture.Document.IsDirty);
        Assert.AreEqual(4u, graph.CreateQuestNode(typeof(questFactsDBManagerNodeDefinition), new Point()));
    }

    [TestMethod]
    public void QuestRenumberingRejectsDuplicateIdsWithoutChangingNodes()
    {
        using var fixture = new GraphDocumentTestFixture("mod\\test.questphase");
        var first = new questStartNodeDefinition { Id = 7 };
        var second = new questEndNodeDefinition { Id = 7 };
        using var graph = RedGraph.GenerateQuestGraph("test.questphase",
            GraphTestHelpers.CreateQuestGraph(first, second), Mock.Of<INodeWrapperFactory>());
        AttachDocument(graph, fixture.Document);

        Assert.ThrowsException<InvalidOperationException>(() => graph.RenumberNodeIds());
        Assert.AreEqual((ushort)7, (ushort)first.Id);
        Assert.AreEqual((ushort)7, (ushort)second.Id);
        Assert.IsFalse(fixture.Document.IsDirty);
    }

    [TestMethod]
    public void SceneGraphMutationsMarkDocumentDirty()
    {
        using var fixture = new GraphDocumentTestFixture();
        var start = new scnStartNode { NodeId = new scnNodeId { Id = 1 } };
        GraphTestHelpers.AddSceneOutput(start);
        var end = new scnEndNode { NodeId = new scnNodeId { Id = 2 } };
        var resource = GraphTestHelpers.CreateSceneResource(start, end);
        using var graph = RedGraph.GenerateSceneGraph("test.scene", resource, fixture.Document);

        graph.CreateSceneNode(typeof(scnAndNode), new Point());
        Assert.IsTrue(fixture.Document.IsDirty);

        fixture.Document.SetIsDirty(false);
        graph.PendingConnection.Source = graph.Nodes.OfType<scnStartNodeWrapper>().Single().Output.Single();
        graph.PendingConnection.Target = graph.Nodes.OfType<scnEndNodeWrapper>().Single().Input.Single();
        graph.Connect();
        Assert.IsTrue(fixture.Document.IsDirty);

        fixture.Document.SetIsDirty(false);
        graph.RemoveSceneConnectionPublic(graph.Connections.Cast<SceneConnectionViewModel>().Single());
        Assert.IsTrue(fixture.Document.IsDirty);

        fixture.Document.SetIsDirty(false);
        graph.RemoveNode(graph.Nodes.OfType<scnAndNodeWrapper>().Single());
        Assert.IsTrue(fixture.Document.IsDirty);
    }

    [TestMethod]
    public void SceneGraphRenumberingUsesCanvasOrderAndRemapsSceneReferences()
    {
        using var fixture = new GraphDocumentTestFixture();
        var start = new scnStartNode { NodeId = new scnNodeId { Id = 9 } };
        var output = GraphTestHelpers.AddSceneOutput(start);
        var end = new scnEndNode { NodeId = new scnNodeId { Id = 5 } };
        GraphTestHelpers.ConnectSceneSocket(output, 5);
        var resource = GraphTestHelpers.CreateSceneResource(start, end);
        resource.SceneGraph.Chunk!.StartNodes.Add(new scnNodeId { Id = 9 });
        resource.SceneGraph.Chunk.EndNodes.Add(new scnNodeId { Id = 5 });
        resource.NotablePoints.Add(new scnNotablePoint { NodeId = new scnNodeId { Id = 5 } });
        using var graph = RedGraph.GenerateSceneGraph("test.scene", resource, fixture.Document);

        graph.Nodes.Single(node => ReferenceEquals(node.Data, start)).Location = new Point(50, 20);
        graph.Nodes.Single(node => ReferenceEquals(node.Data, end)).Location = new Point(50, 10);

        var renumbered = graph.RenumberNodeIds();

        Assert.AreEqual(2, renumbered);
        Assert.AreEqual(2u, (uint)start.NodeId.Id);
        Assert.AreEqual(1u, (uint)end.NodeId.Id);
        Assert.AreEqual(1u, (uint)output.Destinations.Single().NodeId.Id);
        Assert.AreEqual(2u, (uint)resource.SceneGraph.Chunk.StartNodes.Single().Id);
        Assert.AreEqual(1u, (uint)resource.SceneGraph.Chunk.EndNodes.Single().Id);
        Assert.AreEqual(2u, (uint)resource.EntryPoints.Single().NodeId.Id);
        Assert.AreEqual(1u, (uint)resource.ExitPoints.Single().NodeId.Id);
        Assert.AreEqual(1u, (uint)resource.NotablePoints.Single().NodeId.Id);
        Assert.AreEqual(2u, graph.Connections.Single().Source.OwnerId);
        Assert.AreEqual(1u, graph.Connections.Single().Target.OwnerId);
        Assert.IsTrue(fixture.Document.IsDirty);
        Assert.AreEqual(0, graph.RenumberNodeIds());
        Assert.AreEqual(3u, graph.CreateSceneNode(typeof(scnAndNode), new Point()));
    }

    [TestMethod]
    public void SceneRenumberingPreservesSharedReferencesAndCanvasStateAcrossReload()
    {
        using var fixture = new GraphDocumentTestFixture();
        fixture.EnableStateLoading();
        var first = new scnAndNode { NodeId = new scnNodeId { Id = 1 } };
        var second = new scnAndNode { NodeId = new scnNodeId { Id = 2 } };
        var third = new scnAndNode { NodeId = new scnNodeId { Id = 3 } };
        var output = GraphTestHelpers.AddSceneOutput(first);
        GraphTestHelpers.ConnectSceneSocket(output, 2);
        var resource = GraphTestHelpers.CreateSceneResource(first, second, third);
        resource.NotablePoints.Add(new scnNotablePoint { NodeId = first.NodeId });
        resource.SceneGraph.Chunk!.StartNodes.Add(first.NodeId);

        using (var graph = RedGraph.GenerateSceneGraph("test.scene", resource, fixture.Document))
        {
            graph.GraphStateLoad();
            var firstWrapper = graph.Nodes.Single(node => ReferenceEquals(node.Data, first));
            firstWrapper.Location = new Point(30, 0);
            graph.Nodes.Single(node => ReferenceEquals(node.Data, second)).Location = new Point(10, 100);
            graph.Nodes.Single(node => ReferenceEquals(node.Data, third)).Location = new Point(20, -100);
            var labelNotifications = 0;
            firstWrapper.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(firstWrapper.NodeIdText))
                {
                    labelNotifications++;
                }
            };

            Assert.AreEqual(3, graph.RenumberNodeIds());
            Assert.AreEqual(3u, (uint)first.NodeId.Id);
            Assert.AreEqual(1u, (uint)second.NodeId.Id);
            Assert.AreEqual(2u, (uint)third.NodeId.Id);
            Assert.AreEqual(1u, (uint)output.Destinations.Single().NodeId.Id);
            Assert.AreEqual(3u, (uint)resource.NotablePoints.Single().NodeId.Id);
            Assert.AreEqual(3u, (uint)resource.SceneGraph.Chunk.StartNodes.Single().Id);
            Assert.AreEqual("[3]", firstWrapper.NodeIdText);
            Assert.IsTrue(labelNotifications > 0);
        }

        using var restored = RedGraph.GenerateSceneGraph("test.scene", resource, fixture.Document);
        restored.GraphStateLoad();
        Assert.AreEqual(new Point(30, 0), restored.Nodes.Single(node => ReferenceEquals(node.Data, first)).Location);
        Assert.AreEqual(new Point(10, 100), restored.Nodes.Single(node => ReferenceEquals(node.Data, second)).Location);
        Assert.AreEqual(new Point(20, -100), restored.Nodes.Single(node => ReferenceEquals(node.Data, third)).Location);
    }

    [TestMethod]
    public void SceneGraphGenerationAndRefreshDoNotMarkDocumentDirty()
    {
        using var fixture = new GraphDocumentTestFixture();
        var start = new scnStartNode { NodeId = new scnNodeId { Id = 1 } };
        GraphTestHelpers.AddSceneOutput(start);
        var resource = GraphTestHelpers.CreateSceneResource(start);

        using var graph = RedGraph.GenerateSceneGraph("test.scene", resource, fixture.Document);

        Assert.IsFalse(fixture.Document.IsDirty);

        graph.Nodes.Single().RefreshFromData();

        Assert.IsFalse(fixture.Document.IsDirty);
    }

    [TestMethod]
    public void GraphStateRoundTripRestoresNodeAndCommentMetadata()
    {
        using var fixture = new GraphDocumentTestFixture();
        fixture.EnableStateLoading();
        var node = new scnAndNode { NodeId = new scnNodeId { Id = 1 } };
        GraphTestHelpers.AddSceneOutput(node);
        var resource = GraphTestHelpers.CreateSceneResource(node);

        using (var graph = RedGraph.GenerateSceneGraph("test.scene", resource, fixture.Document))
        {
            graph.GraphStateLoad();
            graph.Nodes.Single().Location = new Point(120, 340);
            graph.Nodes.Single().ShowUnusedSockets = false;
            var comment = graph.AddComment(new Point(20, 40));
            comment.Text = "Stateful comment";
            comment.AccentColor = "#FFFF8800";
            comment.Width = 640;
            comment.Height = 360;
            graph.GraphStateSave();
            graph.GraphCommentStateSave();
        }

        fixture.Document.SetIsDirty(false);
        using var restored = RedGraph.GenerateSceneGraph("test.scene", resource, fixture.Document);
        restored.GraphStateLoad();

        Assert.AreEqual(new Point(120, 340), restored.Nodes.Single().Location);
        Assert.IsFalse(restored.Nodes.Single().ShowUnusedSockets);
        var restoredComment = restored.Comments.Single();
        Assert.AreEqual("Stateful comment", restoredComment.Text);
        Assert.AreEqual("#FFFF8800", restoredComment.AccentColor);
        Assert.AreEqual(new Point(20, 40), restoredComment.Location);
        Assert.AreEqual(640, restoredComment.Width);
        Assert.AreEqual(360, restoredComment.Height);
        Assert.IsFalse(fixture.Document.IsDirty);
    }

    [TestMethod]
    public void StateParentsKeepNestedGraphStateSeparate()
    {
        using var fixture = new GraphDocumentTestFixture("mod\\test.questphase");
        fixture.EnableStateLoading();
        fixture.EnableStateLoading(".phase_7");

        SaveGraphLocation(fixture, "", new Point(10, 20));
        SaveGraphLocation(fixture, ".phase_7", new Point(70, 80));

        Assert.AreEqual(new Point(10, 20), LoadGraphLocation(fixture, ""));
        Assert.AreEqual(new Point(70, 80), LoadGraphLocation(fixture, ".phase_7"));
    }

    [TestMethod]
    public void DisposingGraphUnsubscribesFromNodePropertyUpdates()
    {
        using var fixture = new GraphDocumentTestFixture();
        var start = new scnStartNode { NodeId = new scnNodeId { Id = 1 } };
        GraphTestHelpers.AddSceneOutput(start);
        var resource = GraphTestHelpers.CreateSceneResource(start);
        var graph = RedGraph.GenerateSceneGraph("test.scene", resource, fixture.Document);
        var wrapper = graph.Nodes.Single();
        var notifications = 0;
        wrapper.PropertyChanged += (_, _) => notifications++;

        NodePropertyUpdateService.NotifyPropertyUpdated(wrapper.Data);
        Assert.IsTrue(notifications > 0);

        graph.Dispose();
        notifications = 0;
        NodePropertyUpdateService.NotifyPropertyUpdated(wrapper.Data);

        Assert.AreEqual(0, notifications);
    }

    [TestMethod]
    public void RemovingQuestNodeUnsubscribesFromNodePropertyUpdates()
    {
        using var fixture = new GraphDocumentTestFixture("mod\\test.questphase");
        var graphData = GraphTestHelpers.CreateQuestGraph(new questStartNodeDefinition { Id = 1 });
        using var graph = RedGraph.GenerateQuestGraph("test.questphase", graphData, Mock.Of<INodeWrapperFactory>());
        AttachDocument(graph, fixture.Document);
        var wrapper = graph.Nodes.Single();

        AssertMutationUnsubscribesNode(wrapper, () => graph.RemoveNode(wrapper));
    }

    [TestMethod]
    public void RemovingSceneNodeUnsubscribesFromNodePropertyUpdates()
    {
        using var fixture = new GraphDocumentTestFixture();
        var resource = GraphTestHelpers.CreateSceneResource(new scnStartNode { NodeId = new scnNodeId { Id = 1 } });
        using var graph = RedGraph.GenerateSceneGraph("test.scene", resource, fixture.Document);
        var wrapper = graph.Nodes.Single();

        AssertMutationUnsubscribesNode(wrapper, () => graph.RemoveNode(wrapper));
    }

    [TestMethod]
    public void ReplacingQuestNodeUnsubscribesOriginalWrapperFromNodePropertyUpdates()
    {
        using var fixture = new GraphDocumentTestFixture("mod\\test.questphase");
        var graphData = GraphTestHelpers.CreateQuestGraph(new questSwitchNodeDefinition { Id = 1 });
        using var graph = RedGraph.GenerateQuestGraph("test.questphase", graphData, Mock.Of<INodeWrapperFactory>());
        AttachDocument(graph, fixture.Document);
        var wrapper = graph.Nodes.OfType<BaseQuestViewModel>().Single();

        AssertMutationUnsubscribesNode(wrapper, () => graph.ReplaceNodeWithQuestDeletionMarker(wrapper));
    }

    [TestMethod]
    public void ReplacingSceneNodeUnsubscribesOriginalWrapperFromNodePropertyUpdates()
    {
        using var fixture = new GraphDocumentTestFixture();
        var resource = GraphTestHelpers.CreateSceneResource(new scnAndNode { NodeId = new scnNodeId { Id = 1 } });
        using var graph = RedGraph.GenerateSceneGraph("test.scene", resource, fixture.Document);
        var wrapper = graph.Nodes.OfType<BaseSceneViewModel>().Single();

        AssertMutationUnsubscribesNode(wrapper, () => graph.ReplaceNodeWithDeletionMarker(wrapper));
    }

    [TestMethod]
    public void DisposingDocumentDisposesOwnedGraphTabs()
    {
        using var fixture = new GraphDocumentTestFixture();
        var tab = new DisposableGraphTab(fixture.Document);
        fixture.Document.TabItemViewModels.Add(tab);

        fixture.Document.Dispose();

        Assert.IsTrue(tab.IsDisposed);
    }

    private static void AttachDocument(RedGraph graph, WolvenKit.App.ViewModels.Documents.RedDocumentViewModel document)
    {
        graph.DocumentViewModel = document;
        foreach (var node in graph.Nodes)
        {
            node.DocumentViewModel = document;
        }
    }

    private static void AssertMutationUnsubscribesNode(WolvenKit.App.ViewModels.GraphEditor.NodeViewModel wrapper, Action mutation)
    {
        var notifications = 0;
        wrapper.PropertyChanged += (_, _) => notifications++;

        NodePropertyUpdateService.NotifyPropertyUpdated(wrapper.Data);
        Assert.IsTrue(notifications > 0);

        mutation();
        notifications = 0;
        NodePropertyUpdateService.NotifyPropertyUpdated(wrapper.Data);

        Assert.AreEqual(0, notifications);
    }

    private static void SaveGraphLocation(GraphDocumentTestFixture fixture, string stateParents, Point location)
    {
        var node = new questStartNodeDefinition { Id = 1 };
        var graphData = GraphTestHelpers.CreateQuestGraph(node);
        using var graph = RedGraph.GenerateQuestGraph("test.questphase", graphData, Mock.Of<INodeWrapperFactory>());
        AttachDocument(graph, fixture.Document);
        graph.StateParents = stateParents;
        graph.GraphStateLoad();
        graph.Nodes.Single().Location = location;
        graph.GraphStateSave();
    }

    private static Point LoadGraphLocation(GraphDocumentTestFixture fixture, string stateParents)
    {
        var node = new questStartNodeDefinition { Id = 1 };
        var graphData = GraphTestHelpers.CreateQuestGraph(node);
        using var graph = RedGraph.GenerateQuestGraph("test.questphase", graphData, Mock.Of<INodeWrapperFactory>());
        AttachDocument(graph, fixture.Document);
        graph.StateParents = stateParents;
        graph.GraphStateLoad();
        return graph.Nodes.Single().Location;
    }

    private sealed class DisposableGraphTab(RedDocumentViewModel parent) : RedDocumentTabViewModel(parent, "Graph"), IDisposable
    {
        public bool IsDisposed { get; private set; }

        public override ERedDocumentItemType DocumentItemType => ERedDocumentItemType.Editor;

        public void Dispose() => IsDisposed = true;
    }

}
