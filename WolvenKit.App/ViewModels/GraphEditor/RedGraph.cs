using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Msagl.Core.Geometry.Curves;
using Microsoft.Msagl.Core.Layout;
using Microsoft.Msagl.Core.Routing;
using Microsoft.Msagl.Layout.Layered;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Splat;
using WolvenKit.App.ViewModels.Documents;
using WolvenKit.App.ViewModels.GraphEditor.Nodes;
using WolvenKit.App.ViewModels.GraphEditor.Nodes.Quest;
using WolvenKit.App.ViewModels.GraphEditor.Nodes.Quest.Internal;
using WolvenKit.App.ViewModels.GraphEditor.Nodes.Scene.Internal;
using WolvenKit.Core.Interfaces;
using WolvenKit.RED4.Types;
using WolvenKit.App.Services;
using WolvenKit.Common.Services;

namespace WolvenKit.App.ViewModels.GraphEditor;

public enum RedGraphType
{
    Invalid,
    Quest,
    Scene,
    Behavior
}

public partial class RedGraph : IDisposable
{
    private IRedType _data;

    private uint _currentSceneNodeId;
    private readonly object _currentQuestLock = new();
    private ushort _currentQuestNodeId;

    private ushort CurrentQuestNodeId
    {
        get { lock (_currentQuestLock) { return _currentQuestNodeId; } }
        set { lock (_currentQuestLock) { _currentQuestNodeId = value; } }
    }

    /// <summary>
    /// Atomically raises the node-id high-water mark.
    /// Callers in parallel loops must use this.
    /// </summary>
    private void RaiseCurrentQuestNodeId(ushort candidate)
    {
        lock (_currentQuestLock)
        {
            if (candidate > _currentQuestNodeId)
            {
                _currentQuestNodeId = candidate;
            }
        }
    }

    private bool _allowGraphSave = false;

    public RedGraphType GraphType { get; } = RedGraphType.Invalid;

    public string Title { get; }
    public ObservableCollection<object> CanvasItems { get; } = new();
    public ObservableCollection<NodeViewModel> Nodes { get; } = new();
    public ObservableCollection<ConnectionViewModel> Connections { get; } = new();
    public ObservableCollection<GraphCommentViewModel> Comments { get; } = new();
    public PendingConnectionViewModel PendingConnection { get; }

    public ICommand ConnectCommand { get; }
    public ICommand DisconnectCommand { get; }
    public ICommand ItemsDragCompletedCommand { get; }
    public ICommand RemoveCommentCommand { get; }

    public Nodify.NodifyEditor? Editor { get; set; }

    public RedDocumentViewModel? DocumentViewModel { get; set; }

    public string StateParents { get; set; } = "";

    private static ILoggerService? _loggerService;
    private RedTypeTemplateService _templateService;

    static RedGraph()
    {
        GenerateQuestWrapperMap();
    }

    public RedGraph(string title, IRedType data)
    {
        _data = data;
        if (_data is graphGraphDefinition)
        {
            GraphType = RedGraphType.Quest;
        }
        else if (_data is scnSceneResource)
        {
            GraphType = RedGraphType.Scene;
        }
        else if (_data is AIbehaviorResource)
        {
            GraphType = RedGraphType.Behavior;
        }

        Title = title;
        PendingConnection = new PendingConnectionViewModel();

        ConnectCommand = new RelayCommand(Connect);
        DisconnectCommand = new RelayCommand<BaseConnectorViewModel>(Disconnect);
        ItemsDragCompletedCommand = new RelayCommand(ItemsDragCompleted);
        RemoveCommentCommand = new RelayCommand<GraphCommentViewModel>(RemoveComment);

        _loggerService = Locator.Current.GetService<ILoggerService>();
        _templateService = Locator.Current.GetService<RedTypeTemplateService>()!;

        Comments.CollectionChanged += CommentsOnCollectionChanged;
        Nodes.CollectionChanged += NodesOnCollectionChanged;
    }

    public void Connect()
    {
        // When dragging TO a node (Target), only create dynamic INPUT if the node supports it
        if (PendingConnection.Target is IDynamicInputNode dynIn)
        {
            PendingConnection.Target = dynIn.AddInput();
        }
        // If target is a node that doesn't support dynamic inputs, don't proceed with connection
        else if (PendingConnection.Target is IGraphProvider targetNode && PendingConnection.Source is BaseConnectorViewModel)
        {
            return;
        }

        if (PendingConnection is { Source: OutputConnectorViewModel output1, Target: InputConnectorViewModel input1 })
        {
            if (GraphType == RedGraphType.Quest)
            {
                ConnectQuest((QuestOutputConnectorViewModel)output1, (QuestInputConnectorViewModel)input1);
            }

            if (GraphType == RedGraphType.Scene)
            {
                ConnectScene((SceneOutputConnectorViewModel)output1, (SceneInputConnectorViewModel)input1);
            }

            var sourceNode = Nodes.FirstOrDefault(n => n.UniqueId == output1.OwnerId);
            sourceNode?.UpdateSocketVisibility();
            var targetNode = Nodes.FirstOrDefault(n => n.UniqueId == input1.OwnerId);
            targetNode?.UpdateSocketVisibility();
        }

        if (PendingConnection is { Source: InputConnectorViewModel input2, Target: OutputConnectorViewModel output2 })
        {
            if (GraphType == RedGraphType.Quest)
            {
                ConnectQuest((QuestOutputConnectorViewModel)output2, (QuestInputConnectorViewModel)input2);
            }

            if (GraphType == RedGraphType.Scene)
            {
                ConnectScene((SceneOutputConnectorViewModel)output2, (SceneInputConnectorViewModel)input2);
            }

            var sourceNode = Nodes.FirstOrDefault(n => n.UniqueId == output2.OwnerId);
            sourceNode?.UpdateSocketVisibility();
            var targetNode = Nodes.FirstOrDefault(n => n.UniqueId == input2.OwnerId);
            targetNode?.UpdateSocketVisibility();
        }
    }

    private void Disconnect(BaseConnectorViewModel? baseConnectorViewModel)
    {
        if (baseConnectorViewModel is OutputConnectorViewModel outputConnector)
        {
            for (var i = Connections.Count - 1; i >= 0; i--)
            {
                if (Connections[i].Source == outputConnector)
                {
                    if (GraphType == RedGraphType.Quest)
                    {
                        RemoveQuestConnection((QuestConnectionViewModel)Connections[i]);
                    }

                    if (GraphType == RedGraphType.Scene)
                    {
                        RemoveSceneConnection((SceneConnectionViewModel)Connections[i]);
                    }
                }
            }
            var sourceNode = Nodes.FirstOrDefault(n => n.UniqueId == outputConnector.OwnerId);
            sourceNode?.UpdateSocketVisibility();
        }

        if (baseConnectorViewModel is InputConnectorViewModel inputConnector)
        {
            for (var i = Connections.Count - 1; i >= 0; i--)
            {
                if (Connections[i].Target == inputConnector)
                {
                    if (GraphType == RedGraphType.Quest)
                    {
                        RemoveQuestConnection((QuestConnectionViewModel)Connections[i]);
                    }

                    if (GraphType == RedGraphType.Scene)
                    {
                        RemoveSceneConnection((SceneConnectionViewModel)Connections[i]);
                    }
                }
            }
            var targetNode = Nodes.FirstOrDefault(n => n.UniqueId == inputConnector.OwnerId);
            targetNode?.UpdateSocketVisibility();
        }
    }

    public void RemoveNode(NodeViewModel node)
    {
        if (!Nodes.Contains(node))
        {
            return;
        }

        if (GraphType == RedGraphType.Scene && node is BaseSceneViewModel sceneNode)
        {
            RemoveSceneNode(sceneNode);
        }

        if (GraphType == RedGraphType.Quest && node is BaseQuestViewModel questNode)
        {
            RemoveQuestNode(questNode);
        }

        GraphStateSave();

        // Mark document as dirty since we modified the data
        DocumentViewModel?.SetIsDirty(true);
    }

    /// <summary>
    /// Replace a quest node with a deletion marker (soft delete) or hard delete based on node type
    /// </summary>
    /// <param name="node">The quest node to replace or remove</param>
    public void ReplaceNodeWithQuestDeletionMarker(BaseQuestViewModel node)
    {
        if (GraphType != RedGraphType.Quest)
        {
            throw new InvalidOperationException("Cannot replace with quest deletion marker on non-quest graph");
        }

        // Check if this node type should use a deletion marker
        if (!ShouldUseDeletionMarker(node))
        {
            // Non-signal-stopping nodes get hard deleted
            RemoveQuestNode(node);
            GraphStateSave();
            DocumentViewModel?.SetIsDirty(true);
            return;
        }

        // Call the quest-specific implementation from the partial class
        ReplaceNodeWithQuestDeletionMarkerInternal(node);
    }

    public void DuplicateNode(NodeViewModel node)
    {
        if (!Nodes.Contains(node))
        {
            return;
        }

        if (GraphType == RedGraphType.Scene && node is BaseSceneViewModel sceneNode)
        {
            DuplicateSceneNode(sceneNode);
        }

        if (GraphType == RedGraphType.Quest && node is BaseQuestViewModel questNode)
        {
            DuplicateQuestNode(questNode);
        }

        // Mark document as dirty since we modified the data
        DocumentViewModel?.SetIsDirty(true);
    }

    /// <summary>
    /// Pastes a node from clipboard data at the specified location
    /// </summary>
    public void PasteNode(IRedType copiedData, System.Windows.Point location)
    {
        if (GraphType == RedGraphType.Scene)
        {
            PasteSceneNode(copiedData, location);
        }
        else if (GraphType == RedGraphType.Quest)
        {
            PasteQuestNode(copiedData, location);
        }

        // Mark document as dirty since we modified the data
        DocumentViewModel?.SetIsDirty(true);
    }

    public void RemoveNodes(IEnumerable<object> nodes)
    {
        var removableNodes = new List<NodeViewModel>();
        foreach (var node in nodes)
        {
            if (node is not NodeViewModel nvm)
            {
                throw new Exception();
            }

            removableNodes.Add(nvm);
        }

        foreach (var node in removableNodes)
        {
            RemoveNode(node);
        }
    }

    public void CenterOnSelectedNodes(IList<object> nodes)
    {
        if (Editor == null)
        {
            return;
        }

        var nvm = nodes.OfType<NodeViewModel>().FirstOrDefault();
        if (nvm == null)
        {
            return;
        }

        Editor.ViewportZoom = 1;
        Editor.ViewportLocation = new System.Windows.Point(
            nvm.Location.X - (Editor.ViewportSize.Width / 2) + (nvm.Size.Width / 2),
            nvm.Location.Y - (Editor.ViewportSize.Height / 2) + (nvm.Size.Height / 2)
        );
    }

    public void RecalculateSockets(IGraphProvider nodeViewModel)
    {
        if (nodeViewModel is BaseQuestViewModel)
        {
            RecalculateQuestSockets(nodeViewModel);
        }
    }

    public System.Windows.Rect ArrangeNodes(double xOffset = 0, double yOffset = 0)
    {
        var graph = new GeometryGraph();
        var msaglNodes = new Dictionary<uint, Node>();
        var commentClusters = GetCommentLayoutClusters();
        var clusteredNodes = commentClusters
            .SelectMany(cluster => cluster.Nodes)
            .ToHashSet();

        // Extra height for external node ID (font + margin + padding)
        const double nodeIdExtraHeight = 35;

        foreach (var cluster in commentClusters)
        {
            var bounds = cluster.Bounds;
            var msaglNode = new Node(CurveFactory.CreateRectangle(bounds.Width, bounds.Height, new Microsoft.Msagl.Core.Geometry.Point()))
            {
                UserData = cluster
            };

            foreach (var node in cluster.Nodes)
            {
                msaglNodes.Add(node.UniqueId, msaglNode);
            }

            graph.Nodes.Add(msaglNode);
        }

        foreach (var node in Nodes.Where(node => !clusteredNodes.Contains(node)))
        {
            var layoutHeight = node.Size.Height + nodeIdExtraHeight;
            var msaglNode = new Node(CurveFactory.CreateRectangle(node.Size.Width, layoutHeight, new Microsoft.Msagl.Core.Geometry.Point()))
            {
                UserData = node
            };

            msaglNodes.Add(node.UniqueId, msaglNode);
            graph.Nodes.Add(msaglNode);
        }

        foreach (var connection in Connections.Reverse())
        {
            var source = msaglNodes[connection.Source.OwnerId];
            var target = msaglNodes[connection.Target.OwnerId];
            if (!ReferenceEquals(source, target))
            {
                graph.Edges.Add(new Edge(source, target));
            }
        }

        var settings = new SugiyamaLayoutSettings
        {
            Transformation = PlaneTransformation.Rotation(Math.PI / 2),
            EdgeRoutingSettings = { EdgeRoutingMode = EdgeRoutingMode.Spline }
        };

        var layout = new LayeredLayout(graph, settings);
        layout.Run();

        double maxX = 0;
        double minX = 0;
        double maxY = 0;
        double minY = 0;

        foreach (var node in graph.Nodes)
        {
            if (node.UserData is CommentLayoutCluster cluster)
            {
                var bounds = cluster.Bounds;
                var arrangedLocation = new System.Windows.Point(
                    node.Center.X - graph.BoundingBox.Center.X - (bounds.Width / 2) + xOffset,
                    node.Center.Y - graph.BoundingBox.Center.Y - (bounds.Height / 2) + yOffset);
                var offset = arrangedLocation - bounds.Location;

                foreach (var comment in cluster.Comments)
                {
                    comment.Location += offset;
                }

                foreach (var childNode in cluster.Nodes)
                {
                    childNode.Location += offset;
                }

                maxX = Math.Max(maxX, arrangedLocation.X + bounds.Width);
                minX = Math.Min(minX, arrangedLocation.X);
                maxY = Math.Max(maxY, arrangedLocation.Y + bounds.Height);
                minY = Math.Min(minY, arrangedLocation.Y);
                continue;
            }

            var nvm = (NodeViewModel)node.UserData;
            // Offset the Y position to account for the extra height added for node ID spacing
            nvm.Location = new System.Windows.Point(
                node.Center.X - graph.BoundingBox.Center.X - (nvm.Size.Width / 2) + xOffset,
                node.Center.Y - graph.BoundingBox.Center.Y - (nvm.Size.Height / 2) + yOffset + (nodeIdExtraHeight / 2));

            // Calculate bounds including the node ID space
            maxX = Math.Max(maxX, nvm.Location.X + nvm.Size.Width);
            minX = Math.Min(minX, nvm.Location.X);
            maxY = Math.Max(maxY, nvm.Location.Y + nvm.Size.Height + nodeIdExtraHeight);
            minY = Math.Min(minY, nvm.Location.Y - nodeIdExtraHeight);
        }

        return new System.Windows.Rect(minX, minY, maxX - minX, maxY - minY);
    }

    private List<CommentLayoutCluster> GetCommentLayoutClusters()
    {
        if (Comments.Count == 0)
        {
            return [];
        }

        var parents = Enumerable.Range(0, Comments.Count).ToArray();

        int Find(int index)
        {
            while (parents[index] != index)
            {
                parents[index] = parents[parents[index]];
                index = parents[index];
            }

            return index;
        }

        void Union(int first, int second)
        {
            var firstRoot = Find(first);
            var secondRoot = Find(second);
            if (firstRoot != secondRoot)
            {
                parents[secondRoot] = firstRoot;
            }
        }

        for (var i = 0; i < Comments.Count; i++)
        {
            var firstBounds = GetCommentBounds(Comments[i]);
            for (var j = i + 1; j < Comments.Count; j++)
            {
                if (firstBounds.IntersectsWith(GetCommentBounds(Comments[j])))
                {
                    Union(i, j);
                }
            }
        }

        var clusters = Comments
            .Select((comment, index) => new { Comment = comment, Root = Find(index) })
            .GroupBy(item => item.Root)
            .Select(group => new CommentLayoutCluster(group.Select(item => item.Comment)))
            .ToList();

        foreach (var node in Nodes)
        {
            var nodeBounds = new System.Windows.Rect(node.Location, node.Size);
            var cluster = clusters.FirstOrDefault(candidate =>
                candidate.Comments.Any(comment => GetCommentBounds(comment).Contains(nodeBounds)));
            cluster?.Nodes.Add(node);
        }

        return clusters;
    }

    private static System.Windows.Rect GetCommentBounds(GraphCommentViewModel comment) =>
        new(comment.Location, new System.Windows.Size(comment.Width, comment.Height));

    private sealed class CommentLayoutCluster
    {
        public CommentLayoutCluster(IEnumerable<GraphCommentViewModel> comments)
        {
            Comments = comments.ToList();
            Bounds = Comments
                .Select(GetCommentBounds)
                .Aggregate(System.Windows.Rect.Union);
        }

        public List<GraphCommentViewModel> Comments { get; }

        public List<NodeViewModel> Nodes { get; } = [];

        public System.Windows.Rect Bounds { get; }
    }

    public GraphCommentViewModel AddComment(System.Windows.Point location, IEnumerable<object>? selectedItems = null)
    {
        const double padding = 60;
        const double headerPadding = 90;

        var selectedNodes = selectedItems?
            .OfType<NodeViewModel>()
            .ToList() ?? [];

        GraphCommentViewModel comment;
        if (selectedNodes.Count > 0)
        {
            var minX = selectedNodes.Min(node => node.Location.X);
            var minY = selectedNodes.Min(node => node.Location.Y);
            var maxX = selectedNodes.Max(node => node.Location.X + Math.Max(node.Size.Width, 260));
            var maxY = selectedNodes.Max(node => node.Location.Y + Math.Max(node.Size.Height, 120));

            comment = new GraphCommentViewModel
            {
                Location = new System.Windows.Point(minX - padding, minY - headerPadding),
                Width = maxX - minX + (padding * 2),
                Height = maxY - minY + headerPadding + padding
            };
        }
        else
        {
            comment = new GraphCommentViewModel
            {
                Location = location
            };
        }

        AddComment(comment);
        GraphCommentStateSave();

        return comment;
    }

    private void AddComment(GraphCommentViewModel comment)
    {
        comment.PropertyChanged += CommentOnPropertyChanged;
        Comments.Add(comment);
    }

    private void RemoveComment(GraphCommentViewModel? comment)
    {
        if (comment == null)
        {
            return;
        }

        comment.PropertyChanged -= CommentOnPropertyChanged;
        Comments.Remove(comment);
        GraphCommentStateSave();
    }

    private void ClearComments()
    {
        if (Comments.Count == 0)
        {
            return;
        }

        foreach (var comment in Comments)
        {
            comment.PropertyChanged -= CommentOnPropertyChanged;
        }

        Comments.Clear();
    }

    private void CommentsOnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdateCommentZIndices();
        ApplyCanvasDelta(e);
    }

    private void NodesOnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => ApplyCanvasDelta(e);

    /// <summary>
    /// Mirrors a <see cref="Nodes"/> or <see cref="Comments"/> change onto <see cref="CanvasItems"/>.
    /// </summary>
    /// <remarks>
    /// Only the delta is applied.
    /// </remarks>
    private void ApplyCanvasDelta(NotifyCollectionChangedEventArgs e)
    {
        // Apply just the delta.
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewItems is not null:
                foreach (var item in e.NewItems)
                {
                    AddCanvasItem(item);
                }

                return;

            case NotifyCollectionChangedAction.Remove when e.OldItems is not null:
                foreach (var item in e.OldItems)
                {
                    RemoveCanvasItem(item);
                }

                return;

            default:
                RebuildCanvasItems();
                return;
        }
    }

    private void AddCanvasItem(object item)
    {
        if (_pendingCanvasItems is { } pending)
        {
            pending.Add(item);
            return;
        }

        CanvasItems.Add(item);
    }

    private void RemoveCanvasItem(object item)
    {
        if (_pendingCanvasItems is { } pending && pending.Remove(item))
        {
            return;
        }

        CanvasItems.Remove(item);
    }

    private void RebuildCanvasItems()
    {
        if (_pendingCanvasItems is { } pending)
        {
            // Still realizing: everything goes back into the queue rather than onto the canvas.
            CanvasItems.Clear();
            pending.Clear();
            pending.AddRange(Comments);
            pending.AddRange(Nodes);
            return;
        }

        CanvasItems.Clear();

        foreach (var comment in Comments)
        {
            CanvasItems.Add(comment);
        }

        foreach (var node in Nodes)
        {
            CanvasItems.Add(node);
        }
    }

    #region progressive canvas realization

    /// <summary>
    /// How long a single realization frame should take.
    /// </summary>
    private const long CanvasRealizationFrameBudgetMs = 100;

    private const int MinCanvasRealizationBatchSize = 1;
    private const int MaxCanvasRealizationBatchSize = 64;

    /// <summary>
    /// Items held back from <see cref="CanvasItems"/>, or null when the canvas is live.
    /// </summary>
    private List<object>? _pendingCanvasItems;

    /// <summary>
    /// Bumped by every <see cref="DeferCanvasRealization"/> so an in-flight
    /// <see cref="RealizeCanvasAsync"/> can tell it has been superseded and bow out.
    /// </summary>
    private int _canvasGeneration;

    /// <summary>
    /// Empties the canvas and remembers its contents.
    /// </remarks>
    public void DeferCanvasRealization()
    {
        unchecked
        {
            _canvasGeneration++;
        }

        _pendingCanvasItems ??= new List<object>(Comments.Count + Nodes.Count);
        RebuildCanvasItems();
    }

    /// <summary>
    /// Puts the deferred items back on the canvasl, one batch at a time.
    /// </summary>
    /// <returns>
    /// True once the canvas holds everything; false if this run was cancelled or superseded by a
    /// later <see cref="DeferCanvasRealization"/>, in which case the caller owns nothing.
    /// </returns>
    public async Task<bool> RealizeCanvasAsync(
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (_pendingCanvasItems is not { } pending)
        {
            return true;
        }

        var generation = _canvasGeneration;
        var batchSize = 8;
        var realized = 0;

        while (pending.Count > 0)
        {
            var take = Math.Min(batchSize, pending.Count);
            for (var i = 0; i < take; i++)
            {
                CanvasItems.Add(pending[i]);
            }

            pending.RemoveRange(0, take);
            realized += take;
            progress?.Report(realized / (double)(realized + pending.Count));

            var frameSw = System.Diagnostics.Stopwatch.StartNew();
            await Dispatcher.Yield(DispatcherPriority.Background);
            var frameMs = frameSw.ElapsedMilliseconds;

            if (generation != _canvasGeneration || cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            if (frameMs > CanvasRealizationFrameBudgetMs)
            {
                batchSize = Math.Max(MinCanvasRealizationBatchSize, batchSize / 2);
            }
            else if (frameMs * 2 < CanvasRealizationFrameBudgetMs)
            {
                batchSize = Math.Min(MaxCanvasRealizationBatchSize, batchSize * 2);
            }
        }

        if (generation != _canvasGeneration)
        {
            return false;
        }

        _pendingCanvasItems = null;
        return true;
    }

    #endregion

    private void CommentOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GraphCommentViewModel.Text))
        {
            GraphCommentStateSave();
        }
        else if (e.PropertyName == nameof(GraphCommentViewModel.AccentColor))
        {
            GraphCommentStateSave();
        }
        else if (e.PropertyName is nameof(GraphCommentViewModel.Width) or nameof(GraphCommentViewModel.Height))
        {
            UpdateCommentZIndices();
        }
    }

    private void UpdateCommentZIndices()
    {
        var orderedComments = Comments
            .Select((comment, index) => new { Comment = comment, Index = index })
            .OrderByDescending(item => item.Comment.Width * item.Comment.Height)
            .ThenBy(item => item.Index)
            .ToList();

        for (var index = 0; index < orderedComments.Count; index++)
        {
            orderedComments[index].Comment.ZIndex = index - orderedComments.Count;
        }
    }

    public void GraphStateLoad() => GraphStateLoadFinish(GraphStateLoadLayout());

    /// <summary>
    /// Restores everything the saved layout can give us before the nodes are on screen: node
    /// locations, socket visibility and the viewport.
    /// </summary>
    /// <returns>True if a saved layout was applied.</returns>
    public bool GraphStateLoadLayout()
    {
        var loaded = false;
        _allowGraphSave = false;
        foreach (var node in Nodes)
        {
            node.IsInitialLoad = true;
        }

        if (DocumentViewModel != null)
        {
            var proj = DocumentViewModel.GetActiveProject();
            if (proj != null)
            {
                var statePath = GetGraphEditorStatePath(".json");
                if (statePath != null && File.Exists(statePath))
                {
                    var jsonData = JObject.Parse(File.ReadAllText(statePath));
                    var nodesArray = jsonData.SelectTokens("Nodes.[*]");
                    var nodesById = new Dictionary<uint, NodeViewModel>(Nodes.Count);

                    foreach (var node in Nodes)
                    {
                        nodesById[node.UniqueId] = node;
                    }

                    foreach (var nodeToken in nodesArray)
                    {
                        var nodeIDValue = nodeToken.SelectToken("NodeID") as JValue;
                        if (nodeIDValue == null) continue;

                        var nodeId = nodeIDValue.ToObject<uint>();
                        if (!nodesById.TryGetValue(nodeId, out var targetNode))
                            continue;

                        // Load Location
                        var nodeX = nodeToken.SelectToken("X") as JValue;
                        var nodeY = nodeToken.SelectToken("Y") as JValue;
                        if (nodeX != null && nodeY != null)
                        {
                            targetNode.Location = new System.Windows.Point(
                                nodeX.ToObject<double>(),
                                nodeY.ToObject<double>()
                            );
                        }

                        // Load ShowUnusedSockets state, defaulting to true if not present
                        var showUnusedSocketsValue = nodeToken.SelectToken("ShowUnusedSockets") as JValue;
                        targetNode.ShowUnusedSockets = showUnusedSocketsValue?.ToObject<bool>() ?? true;
                    }

                    // Update socket visibility after all nodes and connections are loaded
                    foreach (var node in Nodes)
                    {
                        node.UpdateSocketVisibility();
                    }

                    if (Editor != null)
                    {
                        var editorX = jsonData.SelectToken("EditorX") as JValue;
                        var editorY = jsonData.SelectToken("EditorY") as JValue;
                        var editorZ = jsonData.SelectToken("EditorZ") as JValue;
                        if (editorX != null && editorY != null && editorZ != null)
                        {
                            Editor.ViewportZoom = editorZ.ToObject<double>();
                            Editor.ViewportLocation = new System.Windows.Point(editorX.ToObject<double>(), editorY.ToObject<double>());
                        }
                    }

                    loaded = true;
                }
            }
        }

        return loaded;
    }

    /// <summary>
    /// Second half of <see cref="GraphStateLoadLayout"/>, run once the nodes are realized: auto
    /// arranges when there was no saved layout, loads comments and re-enables state saving.
    /// </summary>
    public void GraphStateLoadFinish(bool loaded)
    {
        if (!loaded)
        {
            var rect = ArrangeNodes();
            Editor?.FitToScreen(rect);
        }

        foreach (var node in Nodes)
        {
            node.IsInitialLoad = false;
        }

        ClearComments();
        GraphCommentStateLoad();
        _allowGraphSave = true;
    }

    private void ItemsDragCompleted()
    {
        GraphStateSave();
        GraphCommentStateSave();
    }

    /// <summary>
    /// Renumbers quest or scene nodes in canvas order (left-to-right, then top-to-bottom).
    /// Returns zero when IDs already match that order.
    /// </summary>
    public int RenumberNodeIds()
    {
        if (GraphType is not (RedGraphType.Quest or RedGraphType.Scene) || Nodes.Count == 0)
        {
            return 0;
        }

        var orderedNodes = Nodes
            .Select((node, index) => (Node: node, Index: index))
            .OrderBy(item => item.Node.Location.X)
            .ThenBy(item => item.Node.Location.Y)
            .ThenBy(item => item.Index)
            .ToList();

        return GraphType switch
        {
            RedGraphType.Quest => RenumberQuestNodeIds(orderedNodes),
            RedGraphType.Scene => RenumberSceneNodeIds(orderedNodes),
            RedGraphType.Invalid or RedGraphType.Behavior => 0,
            _ => 0
        };
    }

    private int RenumberQuestNodeIds(IReadOnlyList<(NodeViewModel Node, int Index)> orderedNodes)
    {
        if (_data is not graphGraphDefinition graphData || orderedNodes.Count > ushort.MaxValue)
        {
            throw new InvalidOperationException(
                "The quest graph cannot be renumbered because its node count exceeds the supported ID range.");
        }

        var nodeData = orderedNodes.Select(item => item.Node.Data as questNodeDefinition).ToList();
        if (nodeData.Any(node => node is null) || graphData.Nodes.Count != nodeData.Count ||
            graphData.Nodes.Any(handle =>
                handle.GetValue() is not questNodeDefinition data || !nodeData.Contains(data)))
        {
            throw new InvalidOperationException("The quest graph contains nodes that cannot be safely renumbered.");
        }

        var idMap = new Dictionary<ushort, ushort>();
        for (var index = 0; index < orderedNodes.Count; index++)
        {
            var oldId = nodeData[index]!.Id;
            if (!idMap.TryAdd(oldId, (ushort)(index + 1)))
            {
                throw new InvalidOperationException(
                    "The quest graph contains duplicate node IDs and cannot be safely renumbered.");
            }
        }

        if (idMap.All(pair => pair.Key == pair.Value))
        {
            return 0;
        }

        for (var index = 0; index < orderedNodes.Count; index++)
        {
            ((questNodeDefinition)orderedNodes[index].Node.Data).Id = (ushort)(index + 1);
        }

        foreach (var marker in nodeData.OfType<questDeletionMarkerNodeDefinition>())
        {
            for (var index = 0; index < marker.DeletedNodeIds.Count; index++)
            {
                if (idMap.TryGetValue(marker.DeletedNodeIds[index], out var newId))
                {
                    marker.DeletedNodeIds[index] = newId;
                }
            }
        }

        CurrentQuestNodeId = (ushort)orderedNodes.Count;
        NotifyRenumberedNodes(orderedNodes.Select(item => item.Node));
        DocumentViewModel?.SetIsDirty(true);
        GraphStateSave();
        return orderedNodes.Count;
    }

    private int RenumberSceneNodeIds(IReadOnlyList<(NodeViewModel Node, int Index)> orderedNodes)
    {
        if (_data is not scnSceneResource sceneResource || sceneResource.SceneGraph?.Chunk is not { } sceneGraph)
        {
            throw new InvalidOperationException("The scene graph cannot be safely renumbered.");
        }

        var sceneNodes = orderedNodes.Select(item => item.Node.Data as scnSceneGraphNode).ToList();
        if (sceneNodes.Any(node => node is null) || sceneGraph.Graph.Count != sceneNodes.Count ||
            sceneGraph.Graph.Any(handle =>
                handle.GetValue() is not scnSceneGraphNode data || !sceneNodes.Contains(data)))
        {
            throw new InvalidOperationException("The scene graph contains nodes that cannot be safely renumbered.");
        }

        var idMap = new Dictionary<uint, uint>();
        for (var index = 0; index < orderedNodes.Count; index++)
        {
            var oldId = sceneNodes[index]!.NodeId.Id;
            if (!idMap.TryAdd(oldId, (uint)index + 1))
            {
                throw new InvalidOperationException(
                    "The scene graph contains duplicate node IDs and cannot be safely renumbered.");
            }
        }

        if (idMap.All(pair => pair.Key == pair.Value))
        {
            return 0;
        }

        // Clear ID-keyed scene node property caches before changing their keys.
        foreach (var node in orderedNodes.Select(item => item.Node))
        {
            InvalidateConverterCacheForNode(node.UniqueId);
        }

        var remappedIds = new HashSet<scnNodeId>(ReferenceEqualityComparer.Instance);
        void Remap(scnNodeId? nodeId)
        {
            if (nodeId is not null && remappedIds.Add(nodeId) && idMap.TryGetValue(nodeId.Id, out var newId))
            {
                nodeId.Id = newId;
            }
        }

        foreach (var node in sceneNodes)
        {
            Remap(node!.NodeId);
        }

        foreach (var outputSocket in sceneNodes.SelectMany(node => node!.OutputSockets))
        {
            foreach (var destination in outputSocket.Destinations)
            {
                Remap(destination.NodeId);
            }
        }

        foreach (var nodeId in sceneGraph.StartNodes.Concat(sceneGraph.EndNodes))
        {
            Remap(nodeId);
        }

        foreach (var nodeId in sceneResource.EntryPoints.Select(point => point.NodeId)
                     .Concat(sceneResource.ExitPoints.Select(point => point.NodeId))
                     .Concat(sceneResource.NotablePoints.Select(point => point.NodeId)))
        {
            Remap(nodeId);
        }

        foreach (var symbol in sceneResource.DebugSymbols.SceneNodesDebugSymbols)
        {
            Remap(symbol.NodeId);
            Remap(symbol.EditorNodeId);
        }

        foreach (var symbol in sceneResource.DebugSymbols.SceneEventsDebugSymbols)
        {
            Remap(symbol.OriginNodeId);
        }

        _currentSceneNodeId = (uint)orderedNodes.Count;
        NotifyRenumberedNodes(orderedNodes.Select(item => item.Node));
        DocumentViewModel?.SetIsDirty(true);
        GraphStateSave();
        return orderedNodes.Count;
    }

    private static void NotifyRenumberedNodes(IEnumerable<NodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            node.NotifyNodeIdChanged();
        }
    }

    public void GraphStateSave()
    {
        if (DocumentViewModel != null && _allowGraphSave)
        {
            var proj = DocumentViewModel.GetActiveProject();
            if (proj != null)
            {
                var statePath = GetGraphEditorStatePath(".json");
                if (statePath == null)
                {
                    return;
                }

                EnsureGraphEditorStateFolder(statePath);

                if (File.Exists(statePath))
                {
                    File.Delete(statePath);
                }

                var jNodes = new JArray();
                foreach (var node in Nodes)
                {
                    uint nodeID = 0;
                    if (node.Data is scnSceneGraphNode n)
                    {
                        nodeID = n.NodeId.Id;
                    }
                    if (node.Data is questNodeDefinition q)
                    {
                        nodeID = q.Id;
                    }
                    if (nodeID == 0)
                    {
                        nodeID = node.UniqueId;
                    }

                    JObject newPerfSet = new(
                        new JProperty("NodeID", nodeID),
                        new JProperty("X", node.Location.X),
                        new JProperty("Y", node.Location.Y),
                        new JProperty("ShowUnusedSockets", node.ShowUnusedSockets)
                    );

                    jNodes.Add(newPerfSet);
                }

                var jRoot = new JObject
                {
                    new JProperty("EditorX", Editor != null ? Editor.ViewportLocation.X : 0),
                    new JProperty("EditorY", Editor != null ? Editor.ViewportLocation.Y : 0),
                    new JProperty("EditorZ", Editor != null ? Editor.ViewportZoom : 0),
                    new JProperty("Nodes", jNodes)
                };

                File.WriteAllText(statePath, JsonConvert.SerializeObject(jRoot));
            }
        }
    }

    private void GraphCommentStateLoad()
    {
        if (DocumentViewModel == null)
        {
            return;
        }

        var statePath = GetGraphEditorStatePath(".comments.json");
        if (statePath == null)
        {
            return;
        }

        if (!File.Exists(statePath))
        {
            return;
        }

        var state = JsonConvert.DeserializeObject<GraphCommentState>(File.ReadAllText(statePath));
        if (state == null)
        {
            return;
        }

        foreach (var comment in state.Comments ?? [])
        {
            if (comment.X is null || comment.Y is null || comment.Width is null || comment.Height is null)
            {
                continue;
            }

            AddComment(new GraphCommentViewModel
            {
                Id = string.IsNullOrWhiteSpace(comment.Id) ? Guid.NewGuid().ToString("N") : comment.Id,
                Text = string.IsNullOrWhiteSpace(comment.Text) ? "Comment" : comment.Text,
                AccentColor = string.IsNullOrWhiteSpace(comment.AccentColor) ? GraphCommentViewModel.DefaultAccentColor : comment.AccentColor,
                Location = new System.Windows.Point(comment.X.Value, comment.Y.Value),
                Width = comment.Width.Value,
                Height = comment.Height.Value
            });
        }
    }

    public void GraphCommentStateSave()
    {
        if (DocumentViewModel == null || !_allowGraphSave)
        {
            return;
        }

        var statePath = GetGraphEditorStatePath(".comments.json");
        if (statePath == null)
        {
            return;
        }

        if (Comments.Count == 0)
        {
            if (File.Exists(statePath))
            {
                File.Delete(statePath);
            }

            return;
        }

        EnsureGraphEditorStateFolder(statePath);

        var state = new GraphCommentState
        {
            Comments = Comments.Select(comment => new GraphCommentStateEntry
            {
                Id = comment.Id,
                Text = comment.Text,
                AccentColor = comment.AccentColor,
                X = comment.Location.X,
                Y = comment.Location.Y,
                Width = comment.Width,
                Height = comment.Height
            }).ToList()
        };

        File.WriteAllText(statePath, JsonConvert.SerializeObject(state));
    }

    private string? GetGraphEditorStatePath(string extension)
    {
        var proj = DocumentViewModel?.GetActiveProject();

        return proj == null
            ? null
            : Path.Combine(proj.ProjectDirectory, "GraphEditorStates", DocumentViewModel!.RelativePath + StateParents + extension);
    }

    private static void EnsureGraphEditorStateFolder(string statePath)
    {
        var parentFolder = Path.GetDirectoryName(statePath);

        if (parentFolder != null && !Directory.Exists(parentFolder))
        {
            Directory.CreateDirectory(parentFolder);
        }
    }

    private void NotifyNodesUpdated(params uint[] nodeIds)
    {
        foreach (var nodeId in nodeIds)
        {
            var nodeVm = Nodes.FirstOrDefault(n => n.UniqueId == nodeId);
            if (nodeVm != null)
            {
                NodePropertyUpdateService.NotifyPropertyUpdated((RedBaseClass)nodeVm.Data);
            }
        }
    }

    #region IDisposable

    private bool _disposedValue;

    ~RedGraph() => Dispose(false);

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!_disposedValue)
        {
            if (disposing)
            {
                Comments.CollectionChanged -= CommentsOnCollectionChanged;
                Nodes.CollectionChanged -= NodesOnCollectionChanged;

                foreach (var node in Nodes)
                {
                    node.Dispose();
                }

                ClearComments();
            }

            _disposedValue = true;
        }
    }

    #endregion IDisposable
}
