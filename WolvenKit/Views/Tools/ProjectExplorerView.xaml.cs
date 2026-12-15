using DynamicData;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Data;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Messaging;
using HandyControl.Data;
using MahApps.Metro.Controls;
using ReactiveUI;
using Splat;
using Syncfusion.Data;
using Syncfusion.UI.Xaml.Grid;
using Syncfusion.UI.Xaml.TreeGrid;
using WolvenKit.App.Extensions;
using WolvenKit.App.Helpers;
using WolvenKit.App.Interaction;
using WolvenKit.App.Models;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.App.Services;
using WolvenKit.App.ViewModels.Dialogs;
using WolvenKit.App.ViewModels.Documents;
using WolvenKit.App.ViewModels.Tools;
using WolvenKit.Core.Exceptions;
using WolvenKit.Core.Interfaces;
using WolvenKit.Services;
using WolvenKit.Views.Dialogs;
using WolvenKit.Views.Dialogs.Windows;
using WolvenKit.Helpers;
using WolvenKit.RED4.Types;
using WolvenKit.Views.Others;
using WolvenKit.Views.Templates;
using RowColumnIndex = Syncfusion.UI.Xaml.ScrollAxis.RowColumnIndex;

namespace WolvenKit.Views.Tools
{
    /// <summary>
    /// Interaction logic for ProjectExplorerView.xaml
    /// </summary>
    public partial class ProjectExplorerView :
        IRecipient<ChalkboardService.WillStartLoadingProjectFiles>,
        IRecipient<ChalkboardService.DidFinishLoadingProjectFiles>
    {
        #region fields

        private readonly IMessenger _messenger;

        private readonly ILoggerService _loggerService;

        private List<IDisposable> _disposables = [];

        /// <summary>Identifies the <see cref="TreeItemSource"/> dependency property.</summary>
        public static readonly DependencyProperty TreeItemSourceProperty =
            DependencyProperty.Register(nameof(TreeItemSource), typeof(ObservableCollection<FileSystemModel>),
                typeof(ProjectExplorerView), new PropertyMetadata(null));

        public ObservableCollection<FileSystemModel> TreeItemSource
        {
            get => (ObservableCollection<FileSystemModel>)GetValue(TreeItemSourceProperty);
            set => SetValue(TreeItemSourceProperty, value);
        }

        public static readonly DependencyProperty FlatItemSourceProperty =
            DependencyProperty.Register(nameof(FlatItemSource), typeof(ObservableCollection<FileSystemModel>),
                typeof(ProjectExplorerView), new PropertyMetadata(null));

        public ObservableCollection<FileSystemModel> FlatItemSource
        {
            get => (ObservableCollection<FileSystemModel>)GetValue(FlatItemSourceProperty);
            set => SetValue(FlatItemSourceProperty, value);
        }

        private string _currentFolderQuery = "";
        private bool _automatic;
        private HashSet<string> _searchVisiblePaths;

        // Folders that contain search matches; filled by RebuildSearchVisiblePaths.
        private readonly List<FileSystemModel> _searchDirsToExpand = [];

        // Query the tree was last expanded for. While the user keeps typing (query only gets longer),
        // matches are a subset of the previous ones and no new folders need opening.
        // Reset whenever the tree's expansion may have changed under us.
        private string _lastExpandedQuery;

        private static readonly string s_archivePrefix = "archive" + Path.DirectorySeparatorChar;
        private static readonly string s_rawPrefix = "raw" + Path.DirectorySeparatorChar;
        private static readonly string s_resourcesPrefix = "resources" + Path.DirectorySeparatorChar;

        private readonly DispatcherTimer _searchDebounceTimer;
        private bool _isDragging;
        private CancellationTokenSource _deferRefreshTokenSource = new();

        private int _deferDepth;
        private readonly CancellableRowDragDropController _rowDragDropController;

        /// <summary>
        /// When true, NodeExpanded/NodeCollapsed must not persist expansion state or write
        /// FileSystemModel.IsExpanded via the ViewModel. Used for search-driven expand/restore
        /// so bulk view operations do not dirtily rewrite the project tree state.
        /// </summary>
        private bool _suppressExpansionPersistence;

        /// <summary>
        /// True after search auto-expanded ancestors so clearing the query can restore
        /// ExpansionStateDictionary without re-touching an untouched tree.
        /// </summary>
        private bool _searchMutatedExpansion;

        private ProjectExplorerViewModel.LoadingMode _loadingMode = ProjectExplorerViewModel.LoadingMode.Ready;

        private bool _isShowingLoadingIndicator = true;

        #endregion fields

        #region Constructor

        public ProjectExplorerView()
        {
            InitializeComponent();

            _messenger = WeakReferenceMessenger.Default;
            _messenger.RegisterAll(this);

            _loggerService = Locator.Current.GetService<ILoggerService>();

            // Debounce for live search
            _searchDebounceTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };

            _searchDebounceTimer.Tick += SearchDebounceTimer_Tick;
            WolvenKit.Helpers.SearchInput.Connect(PESearchBar, SubmitSearch, QueueSearch);

            _rowDragDropController = new CancellableRowDragDropController();

            TreeGrid.ItemsSourceChanged += TreeGrid_ItemsSourceChanged;
            TreeGridFlat.ItemsSourceChanged += TreeGridFlat_ItemsSourceChanged;

            TreeGrid.RowDragDropController = _rowDragDropController;
            TreeGrid.RowDragDropController.DragStart += RowDragDropController_DragStart;
            TreeGrid.RowDragDropController.DragOver += RowDragDropController_DragOver;
            TreeGrid.RowDragDropController.Drop += RowDragDropController_Drop;
            TreeGrid.RowDragDropController.Dropped += RowDragDropController_Dropped;
            TreeGrid.RowDragDropController.CanAutoExpand = true;

            tabControl.SelectedIndexChanged += TabControl_SelectedIndexChanged;

            // PropertyName has to match the MappingName of the sorted column, or the comparer is never
            // consulted and the grid falls back to a plain string sort on the cell value.
            TreeGrid.SortComparers.Clear();
            TreeGrid.SortComparers.Add(new() { Comparer = new FileComparer.Nodes(), PropertyName = "Name" });
            TreeGridFlat.SortComparers.Add(new() { Comparer = new FileComparer.Nodes(), PropertyName = "Name" });
            TreeGridFlat.SortComparers.Add(new() { Comparer = new FileComparer.Paths(), PropertyName = "GameRelativePath" });
            TreeGridFlat.SortComparers.Add(new() { Comparer = new FileComparer.Sizes(), PropertyName = "FileSizeStr" });

            // Folders on top or all by name (Settings > Interface), applied again when the setting changes
            if (Locator.Current.GetService<ISettingsManager>() is { } settings)
            {
                FileComparer.Nodes.FoldersOnTop = settings.ProjectExplorerSortOrder == ProjectExplorerSortOrder.FoldersOnTop;
                settings.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ISettingsManager.ProjectExplorerSortOrder))
                    {
                        _ = Dispatcher.InvokeAsync(() => ApplySortOrder(settings.ProjectExplorerSortOrder));
                    }
                };
            }

            TreeGrid.NodeExpanding += TreeGrid_OnNodeExpanding;
            TreeGrid.NodeExpanded += TreeGrid_OnNodeExpanded;
            TreeGrid.NodeCollapsing += TreeGrid_OnNodeCollapsing;
            TreeGrid.NodeCollapsed += TreeGrid_OnNodeCollapsed;

            TreeGrid.NotificationSubscriptionMode = NotificationSubscriptionMode.CollectionChange;

            // AllowDataShaping makes nodes added at runtime (drag & drop, paste, import, watcher events)
            // land in their sorted position instead of being appended to the end of their parent.
            // Bulk project loading is not affected: it runs inside the DeferRefresh bracket opened by
            // Receive(WillStartLoadingProjectFiles), which suppresses shaping until the load finishes.
            TreeGrid.LiveNodeUpdateMode = LiveNodeUpdateMode.AllowDataShaping;
            TreeGridFlat.LiveDataUpdateMode = LiveDataUpdateMode.AllowDataShaping;

            this.WhenActivated(disposables =>
            {
                if (DataContext is ProjectExplorerViewModel vm)
                {
                    SetCurrentValue(ViewModelProperty, vm);
                    vm.OnProjectChanged += ResetUiElements;
                }

                AddKeyUpEvent();

                Interactions.DeleteFiles = _ =>
                {
                    var result = AdonisUI.Controls.MessageBox.Show(
                    "The selected item(s) will be moved to the Recycle Bin.",
                    "WolvenKit",
                    AdonisUI.Controls.MessageBoxButton.OKCancel,
                    AdonisUI.Controls.MessageBoxImage.Information,
                    AdonisUI.Controls.MessageBoxResult.OK);

                    return result == AdonisUI.Controls.MessageBoxResult.OK;
                };

                Interactions.ShowDeleteOrMoveFilesList = (args) =>
                {
                    var list = args.files.Order(new FileComparer.PathStrings());
                    var dialog = new DeleteOrMoveFilesListDialogView(args.title, list.ToList(), args.currentProject);

                    if (dialog.ShowDialog(Application.Current.MainWindow) != true ||
                        dialog.ViewModel is not DeleteOrMoveFilesListDialogViewModel viewModel)
                    {
                        return ([], null);
                    }

                    return (viewModel.Files, viewModel.MoveToPath);
                };

                Interactions.ShowDictionaryAsCopyableList = (args) =>
                {
                    var comparer = new FileComparer.Paths();
                    var dialog = new ShowDictionaryForCopyDialogView(args);
                    return dialog.ShowDialog(Application.Current.MainWindow) == true;
                };

                Interactions.RenameAndRefactor = input =>
                {
                    var result = ShowRenameDialog(input.currentPath, input.showCheckbox);
                    return new Tuple<string, bool>(result.Text, result.EnableRefactoring);
                };

                Interactions.Rename = input => ShowRenameDialog(input).Text;

                Interactions.AskForTextInput = (args) =>
                {
                    var dialog = new InputDialogView(args.Item1, args.Item2);

                    if (dialog.ViewModel is not InputDialogViewModel innerVm
                        || dialog.ShowDialog(Application.Current.MainWindow) != true)
                    {
                        return "";
                    }

                    return innerVm.Text;
                };

                Interactions.AskForSceneInput = (parameters) =>
                {
                    var dialog = new SceneInputDialogView(parameters);
                    var result = dialog.ShowDialog();
                    return result == true ? (dialog.PrimaryInput, dialog.EnableSecondaryInput, dialog.SecondaryInput, dialog.DropdownValue) : (null, false, null, null);
                };

                Interactions.ShowDialogueImport = (parameters) =>
                {
                    var dialog = new DialogueImportDialogView(parameters);

                    return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.ViewModel : null;
                };

                Interactions.AskForFolderPathInput = (args) =>
                {
                    var dialog = new FolderPathInputDialogView(args.Item2, args.Item1);

                    if (dialog.ViewModel is not FolderPathInputDialogViewModel innerVm
                        || dialog.ShowDialog(Application.Current.MainWindow) != true)
                    {
                        return "";
                    }

                    return innerVm.Text;
                };

                Interactions.AskForDropdownOption = (args) =>
                {
                    var dialog = new SelectDropdownEntryWindow(args.options, args.title, args.text,
                        args.helpLink ?? "",
                        args.buttonText ?? "",
                        args.showInputBar ?? false);

                    if (dialog.ViewModel is not SelectDropdownEntryDialogViewModel innerVm
                        || dialog.ShowDialog(Application.Current.MainWindow) != true)
                    {
                        return "";
                    }

                    return innerVm.SelectedOption;
                };

                //EventBindings
                Observable
                    .FromEventPattern(TreeGrid, nameof(TreeGrid.CellDoubleTapped))
                    .Subscribe(p => OnCellDoubleTapped(p.Sender, p.EventArgs as TreeGridCellDoubleTappedEventArgs))
                    .DisposeWith(disposables);

                Observable
                    .FromEventPattern(TreeGridFlat, nameof(TreeGridFlat.CellDoubleTapped))
                    .Subscribe(p => OnFlatCellDoubleTapped(p.Sender, p.EventArgs as GridCellDoubleTappedEventArgs))
                    .DisposeWith(disposables);

                this.BindCommand(ViewModel,
                        viewModel => viewModel.ToggleFlatModeCommand,
                        view => view.ToggleFlatModeButton)
                    .DisposeWith(disposables);

                this.BindCommand(ViewModel,
                    viewModel => viewModel.OpenRootFolderCommand,
                    view => view.OpenFolderButton);
                this.BindCommand(ViewModel,
                    viewModel => viewModel.RefreshCommand,
                    view => view.RefreshButton);

                this.OneWayBind(ViewModel,
                        viewModel => viewModel.FileTree,
                        view => view.TreeGrid.ItemsSource)
                    .DisposeWith(disposables);

                this.OneWayBind(ViewModel,
                        viewModel => viewModel.FileList,
                        view => view.TreeGridFlat.ItemsSource)
                    .DisposeWith(disposables);

                ViewModel.OnFileMaterialized += RevealMaterializedModel;
                Disposable
                    .Create(() => ViewModel.OnFileMaterialized -= RevealMaterializedModel)
                    .DisposeWith(disposables);

                ViewModel.OnToggleFlatMode += OnToggleFlatMode;
                ViewModel.OnSetLoading += SetLoading;
                ViewModel.BeginDeferredRefreshContext = BeginDeferredRefreshContext;

                ViewModel.WhenAnyValue(x => x.IsFlatModeEnabled)
                    .Subscribe(_ => UpdatePaneVisibility())
                    .DisposeWith(disposables);
            });

            this.ExecuteWhenLoaded(() => IndicateProjectLoading());
        }

        /// <summary>The Name column sorted again with the Project Explorer sort order setting.</summary>
        private void ApplySortOrder(ProjectExplorerSortOrder order)
        {
            FileComparer.Nodes.FoldersOnTop = order == ProjectExplorerSortOrder.FoldersOnTop;

            // the grids sort again when their sort descriptions are set again
            var tree = TreeGrid.SortColumnDescriptions.ToList();
            TreeGrid.SortColumnDescriptions.Clear();
            tree.ForEach(TreeGrid.SortColumnDescriptions.Add);

            var flat = TreeGridFlat.SortColumnDescriptions.ToList();
            TreeGridFlat.SortColumnDescriptions.Clear();
            flat.ForEach(TreeGridFlat.SortColumnDescriptions.Add);
        }

        #endregion

        #region Project_Loading

        private bool ShouldStartLoadingProject(ProjectExplorerViewModel.LoadingMode mode)
        {
            return mode == ProjectExplorerViewModel.LoadingMode.LoadingNewProject
                   || mode == ProjectExplorerViewModel.LoadingMode.ReloadingSameProject;
        }

        private bool ShouldStopLoading(ProjectExplorerViewModel.LoadingMode mode)
        {
            return mode == ProjectExplorerViewModel.LoadingMode.Ready;
        }

        private bool ShouldStopTemporaryLoading(ProjectExplorerViewModel.LoadingMode mode)
        {
            return mode == ProjectExplorerViewModel.LoadingMode.Ready;
        }

        private bool ShouldStartTemporaryLoading(ProjectExplorerViewModel.LoadingMode mode)
        {
            return mode == ProjectExplorerViewModel.LoadingMode.ShowLoadingDuringOperation;
        }

        private bool IsFreshLoad(ProjectExplorerViewModel.LoadingMode mode)
        {
            return mode == ProjectExplorerViewModel.LoadingMode.LoadingNewProject;
        }

        private bool AlreadyLoadingProject()
        {
            return _loadingMode == ProjectExplorerViewModel.LoadingMode.LoadingNewProject
                   || _loadingMode == ProjectExplorerViewModel.LoadingMode.ReloadingSameProject;
        }

        private bool AlreadyTemporaryLoading()
        {
            return _loadingMode == ProjectExplorerViewModel.LoadingMode.ShowLoadingDuringOperation;
        }

        private bool Ready()
        {
            return _loadingMode == ProjectExplorerViewModel.LoadingMode.Ready;
        }

        /// <summary>
        /// Called by the ViewModel when the View should show "Loading" on the file pane.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void SetLoading(object sender, ProjectExplorerViewModel.LoadingMode mode)
        {
            if (ShouldStartLoadingProject(mode) && Ready())
            {
                ResetCurrentFolderQuerySearchFilter();

                if (IsFreshLoad(mode))
                {
                    IndicateProjectLoading();
                }
            }
            else if (ShouldStopLoading(mode) && AlreadyLoadingProject())
            {
                IndicateProjectNotLoading();
            }
            else if (ShouldStopTemporaryLoading(mode) && AlreadyTemporaryLoading())
            {
                IndicateProjectNotLoading();
            }
            else if (ShouldStartTemporaryLoading(mode) && Ready())
            {
                IndicateProjectLoading();
            }
            else if (Ready())
            {
                IndicateProjectNotLoading();
            }

            _loadingMode = mode;
        }

        private void IndicateProjectLoading() => Dispatcher.Invoke(() =>
        {
            _isShowingLoadingIndicator = true;
            UpdatePaneVisibility();
        });

        private void IndicateProjectNotLoading()
        {
            _isShowingLoadingIndicator = false;
            UpdatePaneVisibility();
        }

        private void UpdatePaneVisibility()
        {
            var isFlat = ViewModel?.IsFlatModeEnabled ?? false;
            var isLoading = _isShowingLoadingIndicator;

            LoadingText.SetCurrentValue(VisibilityProperty, ToVisibility(isLoading));
            TreeGrid.SetCurrentValue(VisibilityProperty, ToVisibility(!isLoading && !isFlat));
            TreeGridFlat.SetCurrentValue(VisibilityProperty, ToVisibility(!isLoading && isFlat));

            static Visibility ToVisibility(bool isVisible) => isVisible ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion Project_Loading

        #region refresh

        public void Receive(ChalkboardService.WillStartLoadingProjectFiles msg)
        {
            DispatcherHelper.RunOnMainThread(() =>
            {
                if (TreeGridFlat.View is { } flatView)
                {
                    _disposables.Add(flatView.DeferRefresh());
                }

                if (TreeGrid.View is { } treeView)
                {
                    _disposables.Add(treeView.DeferRefresh(TreeViewRefreshMode.DeferRefresh));
                }

                _deferDepth++;
            });
        }

        public void Receive(ChalkboardService.DidFinishLoadingProjectFiles msg) =>
            DispatcherHelper.RunOnMainThread(() =>
            {
                _disposables.ForEach(d => d.Dispose());
                _disposables.Clear();

                if (_deferDepth > 0)
                {
                    _deferDepth--;
                }

                if (TreeGrid.View is { } treeView)
                {
                    RestoreExpansionRecursive(treeView.Nodes);
                }
            });

        private void ResetCurrentFolderQuerySearchFilter()
        {
            _currentFolderQuery = "";
            _searchVisiblePaths = null;
            _lastExpandedQuery = null;
            PESearchBar?.SetCurrentValue(System.Windows.Controls.TextBox.TextProperty, "");
        }

        // Run inside Dispatcher to avoid exception on startup
        private void ResetUiElements() => Dispatcher.Invoke(() =>
        {
            // Hide loading text
            LoadingText.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);

            _currentFolderQuery = "";
            // Set search bar to empty if it wasn't
            PESearchBar?.SetCurrentValue(System.Windows.Controls.TextBox.TextProperty, "");

            // now handle the grids
            if (TreeGridFlat.View is not null)
            {
                TreeGridFlat.ClearFilters();
                TreeGridFlat.ClearSelections(false);
            }

            if (TreeGrid.View is not null)
            {
                TreeGrid.ClearFilters();
                TreeGrid.ClearSelections(false);
            }
        });

        private async Task BeginDeferredRefreshContext(Func<Task> doBeforeRefresh)
        {
            _deferDepth++;

            CompositeDisposable disposables =
            [
                TreeGridFlat.View.DeferRefresh(),
                TreeGrid.View.DeferRefresh(TreeViewRefreshMode.DeferRefresh),
                Disposable.Create(() => _deferDepth--)
            ];

            using (disposables)
            {
                await doBeforeRefresh();
                DispatcherHelper.PostOnMainThread(() =>
                {
                    TreeGridFlat.View.Filter = IsFileInFlat;
                    TreeGridFlat.View.Refresh();

                    Task.Run(() =>
                    {
                        DispatcherHelper.DelayOnMainThread(() =>
                        {
                            Dispatcher.BeginInvoke(() =>
                            {
                                if (TreeGridFlat.IsVisible)
                                {
                                    RefreshFlatColumnWidths(TreeGridFlat);
                                }

                                PESearchBar.AppendText("");

                                if (TreeGrid.View is { } treeView)
                                {
                                    RestoreExpansionRecursive(treeView.Nodes);
                                }
                            }, DispatcherPriority.ApplicationIdle);
                        }, 10);
                    });
                }, DispatcherPriority.ContextIdle);
            }
        }

        /// <summary>
        /// Needed to prevent a mysterious gray bar from
        /// hiding part of the view.
        /// </summary>
        /// <param name="grid"></param>
        private static void RefreshColumnWidths(SfTreeGrid grid)
        {
            if (grid.ActualWidth <= 0)
            {
                return;
            }

            grid.TreeGridColumnSizer?.Refresh();
        }

        private static void RefreshFlatColumnWidths(SfDataGrid grid)
        {
            if (grid.ActualWidth <= 0)
                return;
            grid.GridColumnSizer?.Refresh();
        }

        #endregion refresh

        #region menus & toggles

        private static (string Text, bool EnableRefactoring) ShowRenameDialog(string input, bool showCheckbox = false)
        {
            var dialog = new RenameDialog(showCheckbox);
            if (dialog.ViewModel is not null)
            {
                dialog.ViewModel.Text = input;
                dialog.ViewModel.Title = "Enter new file name";
            }

            if (dialog.ViewModel is not RenameDialogViewModel innerVm
                || dialog.ShowDialog(Application.Current.MainWindow) != true)
            {
                return (string.Empty, false);
            }

            return (innerVm.Text, innerVm.EnableRefactoring == true);
        }

        private void OnToggleFlatMode(object sender, EventArgs e)
        {
            if (sender is not ProjectExplorerViewModel model)
            {
                return;
            }

            UpdatePaneVisibility();

            if (model.IsFlatModeEnabled)
            {
                TreeGrid.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
                TreeGridFlat.SetCurrentValue(VisibilityProperty, Visibility.Visible);
            }
            else
            {
                TreeGrid.SetCurrentValue(VisibilityProperty, Visibility.Visible);
                TreeGridFlat.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
            }

            ReapplyCurrentSearchFilter(expandAllForSearch: !string.IsNullOrWhiteSpace(_currentFolderQuery));
        }

        private void OnContextMenuOpen(object sender, ContextMenuEventArgs e)
        {
            ViewModel?.ModifierStateService.RefreshModifierStates();
        }

        #endregion

        #region expand/collapse

        private void TreeGrid_OnNodeExpanding(object sender, NodeExpandingEventArgs e)
        {
            if (ViewModel is null || _automatic || !ModifierViewStateService.IsCtrlBeingHeld)
            {
                return;
            }

            _automatic = true;

            ExpandAllNodes(e.Node);

            _automatic = false;
        }

        private void ExpandAllNodes(TreeNode node)
        {
            TreeGrid.ExpandAllNodes(node);

            // Child nodes only exist once expanded, so record the state after expanding.
            SaveSubtreeExpansionState(node, true);
        }

        private void CollapseAllNodes(TreeNode node)
        {
            // Record before collapsing, while the child nodes are still populated.
            SaveSubtreeExpansionState(node, false);

            TreeGrid.CollapseAllNodes(node);
        }

        /// <summary>
        /// Persists the expansion state of <paramref name="node"/> itself and every folder below it.
        /// The node itself matters: restore stops at the first collapsed folder, so if e.g. "archive"
        /// isn't recorded as expanded, nothing below it gets reopened.
        /// Goes through SaveNodeExpansionState so the state is marked dirty and actually written to disk.
        /// </summary>
        private void SaveSubtreeExpansionState(TreeNode node, bool isExpanded)
        {
            // While searching, expansion is temporary and gets reverted when the search is cleared.
            if (ViewModel is not { } vm || !string.IsNullOrEmpty(_currentFolderQuery))
            {
                return;
            }

            Save(node);

            void Save(TreeNode current)
            {
                if (current.Item is not FileSystemModel { IsDirectory: true } model)
                {
                    return;
                }

                vm.SaveNodeExpansionState(model.RawRelativePath, isExpanded);

                foreach (var child in current.ChildNodes)
                {
                    Save(child);
                }
            }
        }

        private void TreeGrid_OnNodeExpanded(object sender, NodeExpandedEventArgs e)
        {
            if (ViewModel is null
                || _suppressExpansionPersistence
                || !string.IsNullOrEmpty(_currentFolderQuery)
                || e.Node.Item is not FileSystemModel fileSystemModel)
            {
                return;
            }

            ViewModel.SaveNodeExpansionState(fileSystemModel.RawRelativePath, true);
        }

        private void TreeGrid_OnNodeCollapsing(object sender, NodeCollapsingEventArgs e)
        {
            if (ViewModel is null || _automatic)
            {
                return;
            }

            if (ModifierViewStateService.IsCtrlBeingHeld && e.Node.HasChildNodes)
            {
                _automatic = true;
                e.Cancel = true;

                var state = e.Node.ChildNodes[0].IsExpanded;
                foreach (var childNode in e.Node.ChildNodes)
                {
                    if (ModifierViewStateService.IsShiftBeingHeld)
                    {
                        if (state)
                        {
                            CollapseAllNodes(childNode);
                        }
                        else
                        {
                            ExpandAllNodes(childNode);
                        }
                    }
                    else
                    {
                        if (state)
                        {
                            TreeGrid.CollapseNode(childNode);
                        }
                        else
                        {
                            TreeGrid.ExpandNode(childNode);
                        }
                    }
                }

                _automatic = false;
                return;
            }

            if (!ModifierViewStateService.IsShiftBeingHeld)
            {
                return;
            }

            _automatic = true;

            CollapseAllNodes(e.Node);

            _automatic = false;
        }

        private void TreeGrid_OnNodeCollapsed(object sender, NodeCollapsedEventArgs e)
        {
            if (ViewModel is null
                || _suppressExpansionPersistence
                || !string.IsNullOrEmpty(_currentFolderQuery)
                || e.Node.Item is not FileSystemModel fileSystemModel)
            {
                return;
            }

            ViewModel.SaveNodeExpansionState(fileSystemModel.RawRelativePath, false);
        }

        private void ExpandChildren_OnClick(object sender, RoutedEventArgs e)
        {
            if (ViewModel is null)
            {
                return;
            }

            if (GetSelectedTreeNode() is not { } node)
            {
                return;
            }

            ExpandAllNodes(node);
        }

        private void CollapseChildren_OnClick(object sender, RoutedEventArgs e)
        {
            if (ViewModel is null)
            {
                return;
            }

            if (GetSelectedTreeNode() is not { } node)
            {
                return;
            }

            CollapseAllNodes(node);

            // The selected folder itself stays open, only everything below it is collapsed.
            TreeGrid.ExpandNode(node);
            if (node.Item is FileSystemModel { IsDirectory: true } model && string.IsNullOrEmpty(_currentFolderQuery))
            {
                ViewModel.SaveNodeExpansionState(model.RawRelativePath, true);
            }
        }

        /// <summary>
        /// Tree node of the selected item, found by walking down its parent chain from the root,
        /// the same way search and reveal do. Null if nothing is selected or the node isn't found,
        /// instead of passing null on to ExpandAllNodes / CollapseAllNodes.
        /// </summary>
        private TreeNode GetSelectedTreeNode() =>
            ViewModel?.SelectedItem is { } model && TreeGrid?.View is not null
                ? FindNodeIgnoringFilter(model)
                : null;

        private void ExpandAll_OnClick(object sender, RoutedEventArgs e)
        {
            foreach (var viewNode in TreeGrid.View.Nodes)
            {
                if (viewNode.Item is not FileSystemModel || IsFileIn(viewNode.Item))
                {
                    ExpandAllNodes(viewNode);
                }
            }
        }

        private void CollapseAll_OnClick(object sender, RoutedEventArgs e)
        {
            foreach (var viewNode in TreeGrid.View.Nodes)
            {
                if (viewNode.Item is not FileSystemModel || IsFileIn(viewNode.Item))
                {
                    CollapseAllNodes(viewNode);
                }
            }
        }

        private void RestoreExpansionRecursive(IEnumerable<TreeNode> nodes)
        {
            // Folders opened for the search may get closed here, so the next search must re-open them.
            _lastExpandedQuery = null;

            if (ViewModel is null || nodes is null)
            {
                return;
            }

            foreach (var node in nodes)
            {
                if (node.Item is not FileSystemModel { IsDirectory: true } model)
                {
                    continue;
                }

                // Paths never recorded stay collapsed after search (search may have opened them).
                var desired = ViewModel.GetExpansionStateOrNull(model.RawRelativePath) is true;

                if (desired)
                {
                    if (!node.IsExpanded)
                    {
                        TreeGrid.ExpandNode(node);
                    }

                    if (node.ChildNodes is { Count: > 0 })
                    {
                        RestoreExpansionRecursive(node.ChildNodes);
                    }
                }
                else if (node.IsExpanded)
                {
                    TreeGrid.CollapseNode(node);
                }
            }
        }

        private void ExpandParent(TreeNode activeFileNode)
        {
            if (activeFileNode.ParentNode is null)
            {
                TreeGrid?.ExpandNode(activeFileNode);
                return;
            }

            ExpandParent(activeFileNode.ParentNode);
            TreeGrid?.ExpandNode(activeFileNode.ParentNode);
        }

        #endregion expand/collapse

        #region grid responders

        private void ScrollToOpenFile_OnClick(object sender, RoutedEventArgs e)
        {
            if (ViewModel?.GetActiveEditorFile() is not IDocumentViewModel activeFile)
            {
                e.Handled = true;
                return;
            }

            var activeFileNode =
                TreeGrid.View.Nodes.FirstOrDefault(node => node.Item is FileSystemModel model && model.FullName == activeFile.FilePath);
            activeFileNode ??= GetTreeNode(activeFile.FilePath, TreeGrid.View.Nodes.FirstOrDefault());

            if (activeFileNode is null)
            {
                e.Handled = true;
                return;
            }

            ExpandParent(activeFileNode);

            TreeGrid.SetCurrentValue(Syncfusion.UI.Xaml.Grid.SfGridBase.SelectedItemProperty, activeFileNode);

            ViewModel.SelectedItem = activeFileNode.Item as FileSystemModel;

            var rowIndex = TreeGrid.ResolveToRowIndex(activeFileNode);
            var columnIndex = TreeGrid.ResolveToStartColumnIndex();
            TreeGrid.ScrollInView(new RowColumnIndex(rowIndex, columnIndex));
            TreeGrid.View.MoveCurrentToPosition(rowIndex);
        }

        private static TreeNode GetTreeNode(string filePath, TreeNode node)
        {
            if (node.Item is FileSystemModel model && model.FullName == filePath)
            {
                return node;
            }

            return node.ChildNodes.Aggregate<TreeNode, TreeNode>(null,
                (current, nodeChildNode) => current ?? GetTreeNode(filePath, nodeChildNode));
        }

        private void TreeGrid_ItemsSourceChanged(object sender, TreeGridItemsSourceChangedEventArgs e)
        {
            if (TreeGrid?.View is null)
            {
                return;
            }

            TreeGrid.View.NodeCollectionChanged += View_OnNodeCollectionChanged;

            // New view, new nodes: nothing the search expanded before is open any more.
            _lastExpandedQuery = null;

            TreeGrid.View.Filter = IsFileIn;
            TreeGrid.View.RefreshFilter();
        }

        private void View_OnNodeCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (ViewModel is null)
            {
                return;
            }

            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null)
            {
                foreach (var item in e.NewItems)
                {
                    if (item is not TreeNode { Item: FileSystemModel { IsDirectory: true } fileSystemModel } treeNode)
                    {
                        continue;
                    }

                    if (ViewModel.GetExpansionStateOrNull(fileSystemModel.RawRelativePath) is true or null)
                    {
                        TreeGrid.ExpandNode(treeNode);
                    }
                }
            }

            if (e.Action != NotifyCollectionChangedAction.Remove || e.OldItems == null || !string.IsNullOrEmpty(_currentFolderQuery))
            {
                return;
            }

            foreach (var item in e.OldItems)
            {
                if (item is not TreeNode { Item: FileSystemModel { IsDirectory: true } fileSystemModel })
                {
                    continue;
                }

                ViewModel.ExpansionStateDictionary.Remove(fileSystemModel.RawRelativePath);
            }
        }

        private void TreeGridFlat_ItemsSourceChanged(object sender, GridItemsSourceChangedEventArgs e)
        {
            if (TreeGridFlat?.View is null)
            {
                return;
            }

            ReapplyCurrentSearchFilter(false);
        }

        private void TreeGridFlat_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (TreeGridFlat.IsVisible)
            {
                RefreshFlatColumnWidths(TreeGridFlat);
            }
        }

        private void OnCellDoubleTapped(object sender, TreeGridCellDoubleTappedEventArgs e)
        {
            if (e?.Node?.Item is not FileSystemModel model)
            {
                return;
            }

            if (!model.IsDirectory)
            {
                ViewModel?.GetAppViewModel().OpenFileCommand.SafeExecute(model);
                return;
            }

            if (sender is not SfTreeGrid { Name: nameof(TreeGrid) })
            {
                return;
            }

            if (e.Node.IsExpanded)
            {
                TreeGrid.CollapseNode(e.Node);
            }
            else
            {
                TreeGrid.ExpandNode(e.Node);
            }
        }

        private void OnFlatCellDoubleTapped(object sender, GridCellDoubleTappedEventArgs e)
        {
            if (e?.Record is not FileSystemModel model || model.IsDirectory)
            {
                return;
            }

            ViewModel?.GetAppViewModel().OpenFileCommand.SafeExecute(model);
        }

        private void TreeIcon_Loaded(object sender, RoutedEventArgs e)
        {
            // NOTE: Margin="0" is not applied using XAML. This is likely due
            //       to the use of virtualization and DataTemplate. This
            //       workaround to define expected values after view is loaded.
            var view = sender as IconBox;

            view.SetCurrentValue(IconBox.MarginProperty, new Thickness(0));
            view.SetResourceReference(IconBox.SizeProperty, "WolvenKitIconNano");
        }

        private void OnTreeGridSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!e.WidthChanged) return;
            RefreshColumnWidths(TreeGrid);
        }

        #endregion grid responders

        #region search/filter

        private bool IsFileIn(object o)
        {
            if (tabControl == null || o is not FileSystemModel fm)
            {
                return false;
            }

            // Search filter: keep the node if it is a match or an ancestor of a match.
            // Without this, matching leaves under non-matching folders are unreachable.
            if (_searchVisiblePaths is not null
                && !_searchVisiblePaths.Contains(fm.RawRelativePath))
            {
                return false;
            }

            return tabControl.SelectedIndex switch
            {
                0 => true,
                1 => IsFileInInternal("archive", s_archivePrefix),
                2 => IsFileInInternal("raw", s_rawPrefix),
                3 => IsFileInInternal("resources", s_resourcesPrefix),
                _ => true
            };

            // Called for every node on every filter refresh: no string building here.
            bool IsFileInInternal(string folder, string folderPrefix)
            {
                return fm.RawRelativePath == folder ||
                       fm.RawRelativePath.StartsWith(folderPrefix, StringComparison.Ordinal);
            }
        }

        // the search as the Asset Browser's (CyberSearch): words in order, !exclude, a|b, .ext, > refines, h:hash
        private string _searchMatcherQuery; // no nullable context in this file: null until the first search
        private Func<FileSystemModel, bool> _searchMatcher = static _ => true;

        private bool MatchesSearchQuery(FileSystemModel fm)
        {
            if (string.IsNullOrWhiteSpace(_currentFolderQuery))
            {
                return true;
            }

            if (_searchMatcherQuery != _currentFolderQuery)
            {
                _searchMatcher = CyberSearch.Compile<FileSystemModel>(_currentFolderQuery, m => m.RawRelativePath, m => m.Hash);
                _searchMatcherQuery = _currentFolderQuery;
            }

            return _searchMatcher(fm);
        }

        private void RebuildSearchVisiblePaths()
        {
            _searchDirsToExpand.Clear();

            if (string.IsNullOrWhiteSpace(_currentFolderQuery) || ViewModel is null)
            {
                _searchVisiblePaths = null;
                return;
            }

            var visible = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var fm in ViewModel.FileList)
            {
                if (!MatchesSearchQuery(fm))
                {
                    continue;
                }

                for (var p = fm; p is not null; p = p.Parent)
                {
                    // Once an ancestor is already present, higher ones are too — stop walking.
                    if (!visible.Add(p.RawRelativePath))
                    {
                        break;
                    }

                    // Every folder on the way up holds a match, so the tree has to open it.
                    // Collected here so ExpandAncestorsOfSearchMatches doesn't walk FileList again.
                    if (p.IsDirectory)
                    {
                        _searchDirsToExpand.Add(p);
                    }
                }
            }

            _searchVisiblePaths = visible;
        }

        private bool IsFileInFlat(object o) => tabControl != null && o is FileSystemModel fm && IsFileIn(o) && !fm.IsDirectory;

        private void TabControl_SelectedIndexChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (TreeGrid?.View is null)
            {
                return;
            }

            if (ViewModel?.IsFlatModeEnabled == true)
            {
                TreeGridFlat.View.Filter = IsFileInFlat;
                TreeGridFlat.View.RefreshFilter();
            }
            else
            {
                TreeGrid.View.Filter = IsFileIn;
                TreeGrid.View.RefreshFilter();
            }
        }

        private void SearchDebounceTimer_Tick(object sender, EventArgs e)
        {
            _searchDebounceTimer.Stop();

            // File changes also restart this timer. In manual mode keep the submitted query.
            if (Locator.Current.GetService<ISettingsManager>()?.LiveSearch != false
                && !CyberSearchBehavior.IsCommand(PESearchBar, includePrefixes: true))
            {
                _currentFolderQuery = PESearchBar.Text;
            }

            ReapplyCurrentSearchFilter(expandAllForSearch: !string.IsNullOrWhiteSpace(_currentFolderQuery));
        }

        private void SubmitSearch()
        {
            _searchDebounceTimer.Stop();
            _currentFolderQuery = PESearchBar.Text;
            ReapplyCurrentSearchFilter(expandAllForSearch: !string.IsNullOrWhiteSpace(_currentFolderQuery));
        }

        private void QueueSearch()
        {
            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Start();
        }

        private void ReapplyCurrentSearchFilter(bool expandAllForSearch)
        {
            bool searchBarHadFocus = PESearchBar != null && PESearchBar.IsKeyboardFocused;
            var hasQuery = !string.IsNullOrWhiteSpace(_currentFolderQuery);

            if (!hasQuery)
            {
                _lastExpandedQuery = null;
            }

            // Must run before RefreshFilter so IsFileIn sees the up-to-date ancestor set.
            RebuildSearchVisiblePaths();

            // Only re-filter the grid that is on screen. The hidden one gets re-filtered when the user
            // switches over (OnToggleFlatMode calls this method again), so it never shows stale results.
            var isFlat = ViewModel?.IsFlatModeEnabled ?? false;

            if (isFlat && TreeGridFlat?.View is not null)
            {
                TreeGridFlat.View.Filter = IsFileInFlat;
                TreeGridFlat.View.RefreshFilter();
            }

            if (!isFlat && TreeGrid?.View is not null)
            {
                TreeGrid.View.Filter = IsFileIn;
                // Filter first so only relevant hierarchy is considered for expand.
                TreeGrid.View.RefreshFilter();

                if (expandAllForSearch && hasQuery)
                {
                    ExpandAncestorsOfSearchMatches();
                }
                else if (!hasQuery && _searchMutatedExpansion)
                {
                    RestoreExpansionStateAfterSearch();
                    _searchMutatedExpansion = false;
                }
            }

            if (searchBarHadFocus)
            {
                DispatcherHelper.RunOnMainThread(() =>
                {
                    if (PESearchBar == null || PESearchBar.IsKeyboardFocused)
                        return;

                    Keyboard.Focus(PESearchBar);
                    PESearchBar.Focus();
                    PESearchBar.CaretIndex = PESearchBar.Text?.Length ?? 0;
                }, DispatcherPriority.ContextIdle);
            }
        }

        /// <summary>
        /// Expands only directory ancestors of nodes that match the current search
        /// (and matching directories themselves). Avoids ExpandAllNodes, which walks the
        /// entire project and storms IsExpanded / expansion persistence.
        /// </summary>
        private void ExpandAncestorsOfSearchMatches()
        {
            if (ViewModel is null || TreeGrid?.View is null || string.IsNullOrWhiteSpace(_currentFolderQuery))
            {
                return;
            }

            // The query only got longer (user typed more): every match is also a match of the previous query,
            // so all folders it needs are already open. Skip the expand pass entirely.
            if (_lastExpandedQuery is not null
                && _currentFolderQuery.Contains(_lastExpandedQuery, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // Collected by RebuildSearchVisiblePaths in the same pass that builds the visible set.
            if (_searchDirsToExpand.Count == 0)
            {
                _lastExpandedQuery = _currentFolderQuery;
                return;
            }

            _suppressExpansionPersistence = true;

            try
            {
                // Parents before children, so a child's node exists when we look it up.
                _searchDirsToExpand.Sort((a, b) =>
                {
                    var byLength = a.RawRelativePath.Length.CompareTo(b.RawRelativePath.Length);
                    return byLength != 0
                        ? byLength
                        : string.Compare(a.RawRelativePath, b.RawRelativePath, StringComparison.OrdinalIgnoreCase);
                });

                foreach (var dir in _searchDirsToExpand)
                {
                    var node = FindNodeIgnoringFilter(dir);
                    if (node is { IsExpanded: false })
                    {
                        TreeGrid.ExpandNode(node);
                    }
                }

                _searchMutatedExpansion = true;
                _lastExpandedQuery = _currentFolderQuery;
            }
            finally
            {
                _suppressExpansionPersistence = false;
            }
        }

        private void RevealMaterializedModel(FileSystemModel model)
        {
            // Called from the file watcher thread, so touch view state only on the UI thread.
            DispatcherHelper.PostOnMainThread(() =>
            {
                // A new file may have landed in a folder the current search hasn't opened yet.
                _lastExpandedQuery = null;

                // While searching, the visible-path set predates this file, so the filter would hide it
                // even if it matches. Re-run the search; the debounce timer coalesces a burst of new files.
                if (!string.IsNullOrWhiteSpace(_currentFolderQuery))
                {
                    QueueSearch();
                }

                RevealMaterializedModelCore(model);
            }, DispatcherPriority.Background);
        }

        private void RevealMaterializedModelCore(FileSystemModel model)
        {
            if (ViewModel is null || TreeGrid?.View is null || _deferDepth > 0)
            {
                return;
            }

            if (!string.IsNullOrEmpty(_currentFolderQuery))
            {
                return;
            }

            var chain = new Stack<FileSystemModel>();

            for (var dir = model.IsDirectory ? model : model.Parent; dir is not null; dir = dir.Parent)
            {
                if (dir.Name != FileSystemModel.ProjectDirName)
                {
                    chain.Push(dir);
                }
            }

            while (chain.Count > 0)
            {
                var node = FindNodeIgnoringFilter(chain.Pop());

                if (node is null)
                {
                    return;
                }

                if (!node.IsExpanded)
                {
                    TreeGrid.ExpandNode(node);
                }
            }
        }

        /// <summary>
        /// Resolves the TreeNode for a model by walking parent-to-child from the root nodes.
        /// <see cref="TreeNodeCollection.GetNode"/> only returns visible (unfiltered) nodes,
        /// so right after a full view rebuild — where every recreated node starts out
        /// filtered — it returns null for everything and no ancestor chain can be expanded.
        /// Expanding shallowest-first keeps each parent's ChildNodes populated before its
        /// children are looked up.
        /// </summary>
        private TreeNode FindNodeIgnoringFilter(FileSystemModel model)
        {
            var chain = new Stack<FileSystemModel>();
            for (var p = model; p is not null; p = p.Parent)
            {
                chain.Push(p);
            }

            var level = TreeGrid.View.Nodes.RootNodes;
            TreeNode node = null;
            while (chain.Count > 0)
            {
                var check = chain.Pop();

                // If we hit "source" directory then keep going.
                if (check.Name == FileSystemModel.ProjectDirName)
                {
                    continue;
                }

                node = level.GetNode(check);

                if (node is null)
                {
                    return null;
                }

                level = node.ChildNodes;
            }

            return node;
        }

        /// <summary>
        /// After clearing search, put expansion back to ExpansionStateDictionary so
        /// folders that were only opened to reveal hits do not stay permanently open.
        /// </summary>
        private void RestoreExpansionStateAfterSearch()
        {
            if (ViewModel is null || TreeGrid?.View is null)
            {
                return;
            }

            _suppressExpansionPersistence = true;
            try
            {
                RestoreExpansionRecursive(TreeGrid.View.Nodes);
            }
            finally
            {
                _suppressExpansionPersistence = false;
            }
        }

        #endregion search/filter

        #region drag & drop

        private void RowDragDropController_DragStart(object sender, TreeGridRowDragStartEventArgs e)
        {
            _isDragging = true;

            if (ViewModel is not { } vm)
            {
                return;
            }

            vm.IsDragging = true;

            var draggingItems = e.DraggingNodes.Select(node => node.Item).OfType<FileSystemModel>().ToList();

            if (draggingItems.Count == 0)
            {
                return;
            }

            // Whatever is dragged becomes the selection.
            vm.TreeSelectedItems ??= [];

            if (!IsSameSelection(vm.TreeSelectedItems, draggingItems))
            {
                vm.TreeSelectedItems.Clear();
                vm.TreeSelectedItems.AddRange(draggingItems);
            }

            // keep the current item as the primary one if it is part of the drag
            if (vm.SelectedItem is not { } selectedItem || !draggingItems.Contains(selectedItem))
            {
                vm.SelectedItem = draggingItems[0];
            }
        }

        private static bool IsSameSelection(ICollection<object> selection, List<FileSystemModel> draggingItems) =>
            selection.Count == draggingItems.Count && draggingItems.All(selection.Contains);

        /// <summary>
        /// Shows the drop indicator only where the drop would actually do something.
        /// </summary>
        private void RowDragDropController_DragOver(object sender, TreeGridRowDragOverEventArgs e)
        {
            if (ViewModel is not { } vm || e.TargetNode?.Item is not FileSystemModel targetItem)
            {
                e.Handled = true;
                return;
            }

            var plan = PlanDrop(vm, e.Data, targetItem);

            e.ShowDragUI = plan.IsActionable;

            // A drop that does nothing  has to stay unhandled,
            // or CanAutoExpand never gets to open that folder up.
            e.Handled = plan.Rejection is ProjectExplorerDropHelper.DropRejection.ProjectRoot
                or ProjectExplorerDropHelper.DropRejection.DirectoryIntoOwnDescendant;
        }

        /// <summary>
        /// Drag and drop only exists on the tree grid, so always read that grid's selection.
        /// </summary>
        private static ProjectExplorerDropHelper.DropPlan PlanDrop(
            ProjectExplorerViewModel vm, IDataObject dropData, FileSystemModel targetItem) =>
            ProjectExplorerDropHelper.PlanDrop(
                targetItem,
                ProjectExplorerDropHelper.GetDroppedPayload<TreeNode>(dropData, node => node.Item),
                vm.TreeSelectedItems?.OfType<FileSystemModel>().ToList() ?? [],
                ModifierViewStateService.IsCtrlBeingHeld);

        private async void RowDragDropController_Drop(object sender, TreeGridRowDropEventArgs e)
        {
            try
            {
                _rowDragDropController.CancelPendingAutoExpand();
                e.Handled = _isDragging;

                if (e.TargetNode?.Item is not FileSystemModel targetItem || ViewModel is not { } vm)
                {
                    e.Handled = true;
                    return;
                }

                var plan = PlanDrop(vm, e.Data, targetItem);

                ReportRefusals(plan);

                if (plan is not { IsActionable: true, TargetDirectory: { } targetDirectory })
                {
                    e.Handled = true;
                    return;
                }

                DispatcherHelper.PostOnMainThread(() => vm.ProcessFileAction(plan.Files, targetDirectory));
            }
            catch (Exception error)
            {
                e.Handled = true;
                _loggerService?.Error($"Drag and drop failed: {error.Message}");
            }
        }

        /// <summary>
        /// Tell the user in logs about any attempted drag-and-drop that got refused.
        /// </summary>
        private void ReportRefusals(ProjectExplorerDropHelper.DropPlan plan)
        {
            foreach (var refused in plan.RefusedDirectories)
            {
                _loggerService?.Warning($"Can't move {refused} inside itself - skipped.");
            }

            if (plan.Rejection == ProjectExplorerDropHelper.DropRejection.ProjectRoot)
            {
                _loggerService?.Warning(
                    "Can't drop files in the project root, choombatta. Use the archive, raw, or resources folder.");
            }
        }

        private void RowDragDropController_Dropped(object sender, TreeGridRowDroppedEventArgs e)
        {
            _isDragging = false;

            if (ViewModel is not { } vm)
            {
                return;
            }

            vm.IsDragging = false;
        }

        #endregion drag & drop

        #region keyboard responders

        private void Main_OnKeystateChanged(object sender, KeyEventArgs e) => ViewModel?.OnKeyStateChanged(e);

        /// <summary>
        /// Called from view on key down event. Handles search bar and rename/delete commands.
        /// </summary>
        private void OnKeyUp(object sender, KeyEventArgs e)
        {
            if (PESearchBar.IsFocused)
            {
                return;
            }
            if (e.Key == Key.F2)
            {
                ViewModel?.RenameFileCommand.SafeExecute(null);
                return;
            }

            if (e.Key == Key.Delete)
            {
                ViewModel?.DeleteFileCommand.SafeExecute(null);
            }
        }

        private void AddKeyUpEvent()
        {
            if (ViewModel is null || ViewModel.IsKeyUpEventAssigned)
            {
                return;
            }

            // register to KeyUp because KeyDown doesn't forward "F2"
            KeyUp += OnKeyUp;
            ViewModel.IsKeyUpEventAssigned = true;
        }

        private void ContextMenu_OnKeyStateChanged(object sender, KeyEventArgs e)
        {
            ViewModel?.ModifierStateService.OnKeystateChanged(e);
            ViewModel?.ModifierStateService.RefreshModifierStates();
        }

        #endregion keyboard responders
    }
}
