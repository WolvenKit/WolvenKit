using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DynamicData;
using Microsoft.EntityFrameworkCore;
using WolvenKit.App.Controllers;
using WolvenKit.App.Extensions;
using WolvenKit.App.Helpers;
using WolvenKit.App.Interaction;
using WolvenKit.App.Models;
using WolvenKit.App.Models.Docking;
using WolvenKit.App.Services;
using WolvenKit.App.ViewModels.HomePage;
using WolvenKit.App.ViewModels.Shell;
using WolvenKit.Common;
using WolvenKit.Common.Interfaces;
using WolvenKit.Common.Model;
using WolvenKit.Common.Model.Database;
using WolvenKit.Common.Services;
using WolvenKit.Core.Exceptions;
using WolvenKit.Core.Extensions;
using WolvenKit.Core.Interfaces;
using WolvenKit.Core.Services;
using WolvenKit.RED4.Archive;
using Task = System.Threading.Tasks.Task;

namespace WolvenKit.App.ViewModels.Tools;

public partial class AssetBrowserViewModel : ToolViewModel
{
    #region constants

    /// <summary>
    /// Identifies the <see ref="ContentId"/> of this tool window.
    /// </summary>
    public const string ToolContentId = "AssetBrowser_Tool";

    /// <summary>
    /// Identifies the caption string used for this tool window.
    /// </summary>
    public const string ToolTitle = "Asset Browser";

    public enum ESearchKeys
    {
        Hash,
        Kind,
        Name,
        Limit,
    }

    public const int SearchLimit = 1000;


    #endregion constants

    #region fields

    private readonly INotificationService _notificationService;
    private readonly IGameControllerFactory _gameController;
    private readonly IAppArchiveManager _archiveManager;
    private readonly ISettingsManager _settings;
    private readonly IProjectManager _projectManager;
    private readonly IProgressService<double> _progressService;
    private readonly ILoggerService _loggerService;
    private readonly IPluginService _pluginService;
    private readonly AppViewModel _appViewModel;
    private readonly ProjectResourceTools _projectResourceTools;

    internal readonly ReadOnlyObservableCollection<RedFileSystemModel> _boundRootNodes;

    private bool _manuallyLoading;
    private readonly IArchiveManagerLoader _archiveManagerLoader;

    #endregion fields

    #region ctor

    public AssetBrowserViewModel(
        AppViewModel appViewModel,
        IProjectManager projectManager,
        INotificationService notificationService,
        IGameControllerFactory gameController,
        IAppArchiveManager archiveManager,
        ISettingsManager settings,
        IProgressService<double> progressService,
        ILoggerService loggerService,
        IPluginService pluginService,
        ProjectResourceTools projectResourceTools,
        IArchiveManagerLoader archiveManagerLoader) : base(ToolTitle)
    {
        _projectManager = projectManager;
        _notificationService = notificationService;
        _gameController = gameController;
        _archiveManager = archiveManager;
        _settings = settings;
        _progressService = progressService;
        _pluginService = pluginService;
        _loggerService = loggerService;
        _appViewModel = appViewModel;
        _projectResourceTools = projectResourceTools;
        _archiveManagerLoader = archiveManagerLoader;

        ContentId = ToolContentId;

        State = DockState.Dock;
        SideInDockedMode = DockSide.Tabbed;

        IsModBrowserEnabled = false;

        archiveManager.ConnectGameRoot()
            .Bind(out _boundRootNodes)
            .Subscribe(OnNext);

        _settings.PropertyChanged += Settings_PropertyChanged;
        if (!_archiveManager.IsManagerLoaded)
        {
            _archiveManager.PropertyChanged += ArchiveManager_PropertyChanged;
        }

        ProjectLoaded = _projectManager.IsProjectLoaded;
        _projectManager.PropertyChanged += ProjectManager_PropertyChanged;

        CheckView();
    }

    private string[] IgnoredArchives =>
        _settings.ArchiveNamesExcludeFromScan.Split(",", StringSplitOptions.RemoveEmptyEntries)
            .Select(archiveName => archiveName.Replace(".archive", "")).ToArray();


    private void OnNext(IChangeSet<RedFileSystemModel> obj) =>
        DispatcherHelper.RunOnMainThread(() => LeftItems = new ObservableCollection<RedFileSystemModel>(_boundRootNodes), DispatcherPriority.ContextIdle);

    private void CheckView()
    {
        ArchiveDirNotFound = _settings.CP77ExecutablePath == null;
        LoadVisibility = _archiveManager.IsManagerLoaded ? Visibility.Collapsed : Visibility.Visible;

        ShouldShowExecutablePathWarning = ArchiveDirNotFound;
        ShouldShowLoadButton = !_manuallyLoading && _archiveManager is { IsManagerLoaded: false, IsManagerLoading: false };
    }

    // if the game exe path changes
    private void Settings_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ISettingsManager.CP77ExecutablePath))
        {
            CheckView();
        }
    }

    // if the mod is loaded
    private void ProjectManager_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IProjectManager.IsProjectLoaded))
        {
            DispatcherHelper.RunOnMainThread(() => ProjectLoaded = _projectManager.IsProjectLoaded, DispatcherPriority.ContextIdle);
        }
    }

    // if the archive manager is loaded
    private void ArchiveManager_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IArchiveManager.IsManagerLoading) or nameof(IArchiveManager.IsManagerLoaded))
        {
            CheckView();
        }

        if (e.PropertyName is nameof(IArchiveManager.IsManagerLoaded))
        {
            _archiveManager.PropertyChanged -= ArchiveManager_PropertyChanged;
        }
    }

    #endregion ctor

    #region properties

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddSelectedCommand))]
    private bool _projectLoaded;

    [ObservableProperty]
    private bool _archiveDirNotFound = true;

    [ObservableProperty]
    private GridLength _previewWidth = new(0, GridUnitType.Pixel);

    [ObservableProperty]
    private Visibility _loadVisibility = Visibility.Visible;

    [ObservableProperty]
    private bool _shouldShowLoadButton;

    [ObservableProperty]
    private bool _shouldShowExecutablePathWarning = true;

    [ObservableProperty]
    private ObservableCollection<RedFileSystemModel> _leftItems = new();

    [ObservableProperty]
    private object? _leftSelectedItem;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BrowseToFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenFileOnlyCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddFromArchiveCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyRelPathCommand))]
    [NotifyPropertyChangedFor(nameof(AddFromArchiveItems))]
    private IFileSystemViewModel? _rightSelectedItem;

    [ObservableProperty]
    private ObservableCollection<object> _rightSelectedItems = new();

    [ObservableProperty]
    private ObservableCollectionEx<IFileSystemViewModel> _rightItems = new();

    [ObservableProperty]
    private string? _selectedClass;

    [ObservableProperty]
    private string? _selectedExtension;

    [ObservableProperty]
    private string? _searchBarText;

    [ObservableProperty]
    private string? _optionsSearchBarText;

    [ObservableProperty] private bool _isModBrowserEnabled;

    [ObservableProperty]
    private ObservableCollectionEx<IGameArchive> _addFromArchiveItems = new();


    [NotifyCanExecuteChangedFor(nameof(CopyRelPathCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyRelPathFileNameCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyRelPathFileNameNoExtensionCommand))]
    [ObservableProperty]
    private bool _isShiftKeyDown;

    [NotifyCanExecuteChangedFor(nameof(CopyRelPathCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyRelPathFileNameCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyRelPathFileNameNoExtensionCommand))]
    [ObservableProperty]
    private bool _isCtrlKeyDown;

    #endregion properties

    #region commands

    [RelayCommand]
    internal async Task LoadAssetBrowser()
    {
        _manuallyLoading = true;
        ShouldShowLoadButton = !_manuallyLoading && !ProjectLoaded && !ArchiveDirNotFound;
        await _archiveManagerLoader.LoadArchiveManagerAsync();
    }

    [RelayCommand]
    private async Task OpenWolvenKitSettings() => await _appViewModel.ShowHomePageAsync(EHomePage.Settings);

    [RelayCommand]
    private void AddSearchKey(string value) => SearchBarText += $" {value}:";

    private async void InstallWolvenkitResources()
    {
        _loggerService.Warning("Wolvenkit-Resources plugin is not installed and is needed for this functionality.");

        var response = await Interactions.ShowMessageBoxAsync(
            "Wolvenkit-Resources plugin is not installed and is needed for this functionality. Would you like to install it now?",
            "Wolvenkit-Resources not found");
        switch (response)
        {
            case WMessageBoxResult.OK:
            case WMessageBoxResult.Yes:
            {
                await _appViewModel.ShowHomePageAsync(EHomePage.Plugins);
                break;
            }

            case WMessageBoxResult.None:
            case WMessageBoxResult.Cancel:
            case WMessageBoxResult.No:
            case WMessageBoxResult.Custom:
            default:
                break;
        }
    }


    [RelayCommand]
    private async Task FindUsing()
    {
        if (!_pluginService.IsInstalled(EPlugin.wolvenkit_resources))
        {
            InstallWolvenkitResources();
            return;
        }

        _progressService.IsIndeterminate = true;

        await Task.Run(async () =>
        {
            try
            {
                await using RedDBContext db = new();

                if (RightSelectedItem is RedFileViewModel file && db.Files is not null)
                {
                    var hash = file.GetGameFile().Key;

                    var usedBy = (await db.Files.Include("Uses")
                        .Where(x => x.Uses != null && x.Uses.Any(y => y.Hash == hash))
                        .Select(x => x.Hash)
                        .ToListAsync())
                        .ToHashSet();

                    //add all found items to
                    _archiveManager.Archives
                        .Connect()
                        .TransformMany(x => x.Files.Values, y => y.Key)
                        .Filter(x => usedBy.Contains(x.Key))
                        .Transform(x => new RedFileViewModel(x))
                        .Bind(out var list)
                        .Subscribe()
                        .Dispose();

                    ReportLookup("is used by", file.Name, usedBy.Count, list.Count,
                        $"{file.Name}: no file in the Wolvenkit Resources database uses it (or the database is older than this file).");

                    // This will go into an endless refresh loop if SuppressNotification is not set, which
                    // prevents the task from completing.
                    RightItems.SuppressNotification = true;
                    RightItems.Clear();
                    RightItems.AddRange(list);
                    RightItems.SuppressNotification = false;
                }
            }
            catch (Exception e)
            {
                _progressService.IsIndeterminate = false;
                _loggerService.Error(e);
                throw new WolvenKitException(0x3002,
                    "Internal database query failed - try (re)installing the Wolvenkit Resources Plugin.");
            }

            await Task.CompletedTask;
        });

        _progressService.IsIndeterminate = false;
    }

    /// <summary>
    /// Says why a "Find used files" / "Find files using this" search shows nothing instead of an empty list without
    /// a word: nothing in the resources database (made for some game version), or none of it in the loaded archives.
    /// </summary>
    private void ReportLookup(string relation, string fileName, int inDatabaseCount, int shownCount, string noneInDatabase)
    {
        _loggerService.Debug($"Asset Browser: {fileName} {relation} {inDatabaseCount} file(s) in the resources database, {shownCount} of them in the loaded archives.");

        if (inDatabaseCount == 0)
        {
            DispatcherHelper.RunOnMainThread(() => _notificationService.Info(noneInDatabase));
        }
        else if (shownCount == 0)
        {
            DispatcherHelper.RunOnMainThread(() => _notificationService.Warning(
                $"{fileName}: the files found in the Wolvenkit Resources database aren't in the loaded archives."));
        }
    }

    [RelayCommand]
    private async Task FindUses()
    {
        if (!_pluginService.IsInstalled(EPlugin.wolvenkit_resources))
        {
            _loggerService.Warning("Wolvenkit-Resources plugin is not installed and is needed for this functionality.");

            var response = await Interactions.ShowMessageBoxAsync("Wolvenkit-Resources plugin is not installed and is needed for this functionality. Would you like to install it now?", "Wolvenkit-Resources not found");

            switch (response)
            {
                case WMessageBoxResult.OK:
                case WMessageBoxResult.Yes:
                {
                    await _appViewModel.ShowHomePageAsync(EHomePage.Plugins);
                    break;
                }

                case WMessageBoxResult.None:
                case WMessageBoxResult.Cancel:
                case WMessageBoxResult.No:
                case WMessageBoxResult.Custom:
                default:
                    break;
            }

            return;
        }

        _progressService.IsIndeterminate = true;

        await Task.Run(async () =>
        {
            try
            {
                await using RedDBContext db = new();

                if (RightSelectedItem is RedFileViewModel file && db.Files is not null)
                {
                    var hash = file.GetGameFile().Key;

                    // The database lists a file per archive it was in when the database was made. Game updates
                    // move files to other archives, and a mod or project file isn't in it at all: look the file up
                    // by its hash, in its own archive if the database has that one, otherwise in any.
                    var entries = await db.Files.Include("Archive").Include("Uses")
                        .Where(x => x.Hash == hash && x.Uses != null)
                        .Select(x => new
                        {
                            ArchiveName = x.Archive != null ? x.Archive.Name : null,
                            ArchiveSource = x.Archive != null ? x.Archive.Source : null,
                            Uses = x.Uses!.Select(y => y.Hash).ToList()
                        })
                        .ToListAsync();

                    // the archive's own name: file.ArchiveName is its path relative to the game folder once mods
                    // are loaded, which never matched the names in the database
                    var archive = file.GetGameFile().GetArchive();
                    var sameArchive = entries
                        .Where(x => x.ArchiveName == archive.Name && x.ArchiveSource == archive.Source.ToString())
                        .ToList();
                    var usedHashes = (sameArchive.Count > 0 ? sameArchive : entries)
                        .SelectMany(x => x.Uses)
                        .ToHashSet();

                    //add all found items to asset browser
                    _archiveManager.Archives
                        .Connect()
                        .TransformMany(x => x.Files.Values, y => y.Key)
                        .Filter(x => usedHashes.Contains(x.Key))
                        .Transform(x => new RedFileViewModel(x))
                        .Bind(out var list)
                        .Subscribe()
                        .Dispose();

                    ReportLookup("uses", file.Name, usedHashes.Count, list.Count,
                        $"{file.Name}: the Wolvenkit Resources database lists no files it uses (it uses none, or the database is older than this file).");

                    RightItems.Clear();
                    RightItems.AddRange(list);
                }
            }
            catch (Exception e)
            {
                _loggerService.Error(e);
                throw new WolvenKitException(0x3002,
                    "Internal database query failed - try (re)installing the Wolvenkit Resources Plugin.");
            }
            await Task.CompletedTask;
        });

        _progressService.IsIndeterminate = false;
    }

    public void UpdateSearchInArchives()
    {
        AddFromArchiveItems.Clear();

        if (RightSelectedItem is not RedFileViewModel file)
        {
            return;
        }

        var key = file.GetGameFile().Key;
        var archives = _archiveManager
            .Archives
            .Items
            .Where(archive => archive.Files.ContainsKey(key));

        foreach (var archive in archives)
        {
            AddFromArchiveItems.Add(archive);
        }
    }

    /// <summary>
    /// Browse the left side folder tree to the folder containing the selected item. (e.g. for after searching)
    /// </summary>
    private bool CanBrowseToFolder() => RightSelectedItem is RedFileViewModel &&
                                        _archiveManager.GetGameFile(RightSelectedItem!.FullName, false, false) is not null;
    [RelayCommand(CanExecute = nameof(CanBrowseToFolder))]
    private void BrowseToFolder()
    {
        if (RightSelectedItem is not RedFileViewModel file ||
            _archiveManager.GetGameFile(RightSelectedItem!.FullName) is null)
        {
            return;
        }


        LeftSelectedItem = null;
        CancelPendingSearch();

        var fullPath = "";
        var parentDir = LeftItems.ElementAt(0);
        parentDir.IsExpanded = true;

        foreach (var dir in file.GetParentPath().Split(Path.DirectorySeparatorChar))
        {
            fullPath += dir;
            parentDir = parentDir.Directories
                .First(x => x.Key == fullPath)
                .Value;
            parentDir.IsExpanded = true;
            fullPath += Path.DirectorySeparatorChar;
        }

        MoveToFolder(parentDir);
        RightSelectedItem = RightItems.FirstOrDefault(x => x.FullName == file.FullName);
    }

    /// <summary>
    /// Add File to Project
    /// </summary>
    ///
    private bool CanAddToProject() => ProjectLoaded;

    [RelayCommand(CanExecute = nameof(CanAddToProject))]
    internal async Task AddSelectedAsync()
    {
        // get all selected files
        Dictionary<ulong, IGameFile> filesToAdd = new();
        foreach (var o in RightItems.Where(x => x.IsChecked))
        {
            switch (o)
            {
                case RedFileViewModel fileVm:
                    filesToAdd.Add(fileVm.GetGameFile().Key, fileVm.GetGameFile());
                    break;
                case RedDirectoryViewModel dirVm:
                    GetFilesRecursive(dirVm.GetModel(), filesToAdd);
                    break;
                default:
                    break;
            }
        }

        // check against existing files
        List<IGameFile> nonExistingFiles = new();
        if (_archiveManager.ProjectArchive is not null)
        {
            var projectHashes = _archiveManager.ProjectArchive.Files.Keys.ToList();
            foreach (var (hash, file) in filesToAdd)
            {
                if (!projectHashes.Contains(hash))
                {
                    nonExistingFiles.Add(file);
                }
            }
        }

        var existingFiles = filesToAdd.Count - nonExistingFiles.Count;

        // add files
        List<IGameFile> finalFilesToAdd;
        if (existingFiles > 0)
        {
            var response = await Interactions.ShowMessageBoxAsync(
                $"{existingFiles}/{filesToAdd.Count} Files exist in project. Overwrite existing files?",
                "Add selected files",
                WMessageBoxButtons.YesNoCancel);

            switch (response)
            {
                // Overwrite all
                case WMessageBoxResult.Yes:
                {
                    finalFilesToAdd = filesToAdd.Values.ToList();
                    break;
                }

                // Skip existing files
                case WMessageBoxResult.No:
                {
                    finalFilesToAdd = nonExistingFiles;
                    break;
                }
                // Rest cancels
                case WMessageBoxResult.None:
                case WMessageBoxResult.OK:
                case WMessageBoxResult.Cancel:
                case WMessageBoxResult.Custom:
                default:
                    return;
            }
        }
        else
        {
            finalFilesToAdd = filesToAdd.Values.ToList();
        }

        await InternalAddFiles(finalFilesToAdd);
    }

    private void GetFilesRecursive(RedFileSystemModel directory, Dictionary<ulong, IGameFile> files)
    {
        foreach (var (_, model) in directory.Directories)
        {
            GetFilesRecursive(model, files);
        }
        foreach (var file in directory.Files)
        {
            files.TryAdd(file.Key, file);
        }
    }

    private async Task InternalAddFiles(IList<IGameFile> files)
    {
        await _gameController.GetController().AddToModAsync(files);
        _loggerService.Success($"Added {files.Count} files to the project.");
    }

    /// <summary>
    /// Open file without adding to project
    /// </summary>
    private bool CanOpenFileOnly() => RightSelectedItem is RedFileViewModel;
    [RelayCommand(CanExecute = nameof(CanOpenFileOnly))]
    private void OpenFileOnly()
    {
        if (RightSelectedItem is RedFileViewModel rfvm)
        {
            _appViewModel.OpenRedFileCommand.SafeExecute(rfvm.GetGameFile());
        }
    }

    /// <summary>
    /// Add file or go into directory
    /// </summary>
    [RelayCommand]
    private async Task OpenFileSystemItem()
    {
        if (!ProjectLoaded || ModifierViewStateService.IsShiftBeingHeld)
        {
            OpenFileOnly();
            return;
        }

        switch (RightSelectedItem)
        {
            case RedFileViewModel fileVm:
                await _gameController.GetController().AddFileToModModalAsync(fileVm.GetGameFile());
                break;
            case RedDirectoryViewModel dirVm:
                MoveToFolder(dirVm);
                break;
            default:
                break;
        }
    }

    public bool IsModBrowserActive() => _archiveManager.IsModBrowserActive;
    [RelayCommand]
    private void ToggleModBrowser()
    {
        if (!_archiveManager.IsModBrowserActive)
        {
            ScanModArchives(_settings.AnalyzeModArchives);
            LeftItems = new ObservableCollection<RedFileSystemModel>(_archiveManager.ModRoots);
        }
        else
        {
            LeftItems = new ObservableCollection<RedFileSystemModel>(_boundRootNodes);
        }

        RightItems = new ObservableCollectionEx<IFileSystemViewModel>();
        _archiveManager.IsModBrowserActive = !_archiveManager.IsModBrowserActive;
        IsModBrowserEnabled = _archiveManager.IsModBrowserActive;
    }

    [RelayCommand]
    private void TogglePreview() => PreviewWidth = PreviewWidth.GridUnitType != GridUnitType.Pixel
            ? new GridLength(0, GridUnitType.Pixel)
            : new GridLength(1, GridUnitType.Star);

    private void CopySelectionNames(bool fileNameOnly = false, bool removeExtension = false)
    {
        List<IFileSystemViewModel> selectedItems = [];
        if (RightSelectedItems.Count == 0 && RightSelectedItem is not null)
        {
            selectedItems.Add(RightSelectedItem);
        }
        else
        {
            selectedItems.AddRange(RightSelectedItems.OfType<IFileSystemViewModel>());
        }

        if (selectedItems.Count == 0)
        {
            return;
        }

        var selectedItemPaths = selectedItems.Select(f =>
        {
            if (!fileNameOnly)
            {
                return f.FullName;
            }

            if (!removeExtension)
            {
                return f.Name;
            }

            return f.Name.Replace(Path.GetExtension(f.Name), "");
        }).ToList();

        Clipboard.SetDataObject(string.Join("\n", selectedItemPaths));
    }

    /// <summary>
    /// Copies relative path of node.
    /// </summary>
    private bool CanCopyRelPath() => RightSelectedItem != null && !IsShiftKeyDown;

    [RelayCommand(CanExecute = nameof(CanCopyRelPath))]
    private void CopyRelPath() => CopySelectionNames();

    /// <summary>
    /// Copies only file name of node.
    /// </summary>
    private bool CanCopyRelPathFileName() => RightSelectedItem != null && IsShiftKeyDown;

    [RelayCommand(CanExecute = nameof(CanCopyRelPathFileName))]
    private void CopyRelPathFileName() => CopySelectionNames(true);


    /// <summary>
    /// Copies only file name of node.
    /// </summary>
    private bool CanCopyRelPathFileNameNoExtension() => RightSelectedItem != null && IsShiftKeyDown && IsCtrlKeyDown;

    [RelayCommand(CanExecute = nameof(CanCopyRelPathFileNameNoExtension))]
    private void CopyRelPathFileNameNoExtension() => CopySelectionNames(true, true);


    private bool CanAddFromArchive() => RightSelectedItem is RedFileViewModel;
    [RelayCommand(CanExecute = nameof(CanAddFromArchive))]
    private async Task AddFromArchive(IGameArchive archive)
    {
        if (archive is not ICyberGameArchive cyberArchive || RightSelectedItem is not RedFileViewModel fileVm)
        {
            return;
        }

        // must use "Value" here to force the exact archive
        var realGameFile = cyberArchive.Files.First(f => f.Value.Name == fileVm.GetGameFile().Name).Value;
        await _gameController.GetController().AddFileToModModalAsync(realGameFile);
    }

    #endregion commands

    #region methods

    private void MoveToFolder(RedFileSystemModel dir) => LeftSelectedItem = dir;

    private void MoveToFolder(RedDirectoryViewModel dir) => LeftSelectedItem = dir.GetModel();

    /// <summary>
    /// Navigates the Asset Browser to the existing file.
    /// </summary>
    /// <param name="file"></param>
    public void ShowFile(FileSystemModel file) => ShowFile(file.Hash);

    /// <summary>
    /// Selects the game file with this hash and browses to its folder.
    /// </summary>
    public void ShowFile(ulong hash)
    {
        _archiveManager.Archives
            .Connect()
            .TransformMany(x => x.Files.Values, y => y.Key)
            .Filter(x => x.Key == hash)
            .Transform(x => new RedFileViewModel(x))
            .Bind(out var list)
            .Subscribe()
            .Dispose();

        if (list.Count > 0)
        {
            RightSelectedItem = list.First();
            BrowseToFolder();
        }
        else
        {
            _notificationService.Warning("File not found in Asset Browser.");
        }

    }

    private CancellationTokenSource? _cancellationTokenSource;

    private void CancelPendingSearch() => _cancellationTokenSource?.Cancel();

    /// <summary>
    /// Filters all game files by given keys or regex pattern
    /// </summary>
    /// <param name="query"></param>
    public async Task PerformSearch(string query)
    {
        _progressService.IsIndeterminate = true;

        LeftSelectedItem = null;
        CancelPendingSearch();

        _cancellationTokenSource = new CancellationTokenSource();
        var cancellationToken = _cancellationTokenSource.Token;

        List<RedFileViewModel> foundFiles = [];

        try
        {
            foundFiles.AddRange(await Task.Run(CyberEnhancedSearchAsync, cancellationToken));

            // If the search includes an .archive file, let's select it
            if (s_SearchByArchiveNameRegex().Match(query) is { Success: true } m)
            {
                var archiveName = m.Groups[1].Value;
                SetLeftSelectedItem($"{archiveName}");
            }
        }
        catch (AggregateException ae)
        {
            foreach (var e in ae.Flatten().InnerExceptions)
            {
                if (e is RegexMatchTimeoutException rex)
                {
                    // C# heredoc pls
                    _loggerService.Error(
                        $@"Search took too long! Try to simplify or use refinements? Careful with !. Error: {rex.Message}");
                }
                else
                {
                    _loggerService.Error($"Search error: {e.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            _loggerService.Info("Search was canceled");
        }
        catch (Exception ex)
        {
            _loggerService.Error($"Search error: {ex.Message}");
        }
        finally
        {
            _cancellationTokenSource = null;
        }


        RightItems.SuppressNotification = true;
        RightItems.Clear();

        RightItems.AddRange(foundFiles);

        RightItems.SuppressNotification = false;

        _progressService.IsIndeterminate = false;
    }

    // Asset search impl: the search itself is CyberSearch (Helpers/CyberSearch.cs), shared with other lists

    // will match anything between archive: and either (.archive, word:searchString, $)
    [GeneratedRegex(@"archive:(.*?)(?=\.archive|\w+?:|$)")]
    private static partial Regex s_SearchByArchiveNameRegex();

    private IEnumerable<RedFileViewModel> CyberEnhancedSearchAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchBarText))
        {
            RightItems.Clear();
            return [];
        }

        var searchAsSequentialRefinements =
            CyberSearch.Parse(SearchBarText)
                .Select(IntoGameFileMatch)
                .ToArray();

        var filesToSearch =
            _archiveManager.Archives
                .Items
                .Where(x => _archiveManager.IsModBrowserActive == (x.Source == EArchiveSource.Mod))
                .SelectMany(x => x.Files.Values)
                .Where(file => searchAsSequentialRefinements.All(match => match(file)))
                .GroupBy(x => x.Key)
                .Select(x => x.First())
                .Select(matchingFile => new RedFileViewModel(matchingFile));

        return filesToSearch;
    }

    /// <summary>A search step as a test on game files (hash, archive, file relations: game files only).</summary>
    private Func<IGameFile, bool> IntoGameFileMatch(CyberSearch.Refinement refinement)
    {
        switch (refinement.Kind)
        {
            case CyberSearch.RefinementKind.Pattern:
            case CyberSearch.RefinementKind.Regex:
            case CyberSearch.RefinementKind.Verbatim:
                var textMatch = refinement.TextMatch!;
                return candidate => textMatch(candidate.Name);

            case CyberSearch.RefinementKind.Hash:
                var hash = refinement.Hash;
                return candidate => candidate.Key == hash;

            case CyberSearch.RefinementKind.Archive:
                var archivePath = refinement.Argument;
                return candidate =>
                    candidate.GetArchive().ArchiveRelativePath is string s && !string.IsNullOrEmpty(s) &&
                    s.Contains(archivePath, StringComparison.CurrentCultureIgnoreCase);

            case CyberSearch.RefinementKind.Uses:
            case CyberSearch.RefinementKind.UsedBy:
                var related = RelatedFileHashes(refinement);
                return candidate => related.Contains(candidate.Key);

            default:
                throw new ArgumentException($"Unknown refinement, shouldn't ever happen. Refinement: {refinement}");
        }
    }

    /// <summary>
    /// uses:path = the files using path, used_by:path = the files path uses: from the Wolvenkit Resources database,
    /// as "Find files using this" and "Find used files" do. Empty (with a warning) without the plugin.
    /// </summary>
    private HashSet<ulong> RelatedFileHashes(CyberSearch.Refinement refinement)
    {
        if (!_pluginService.IsInstalled(EPlugin.wolvenkit_resources))
        {
            _loggerService.Warning($"Search: {refinement.Argument}: uses: and used_by: need the Wolvenkit Resources plugin (Plugins on the home page).");
            return [];
        }

        var hash = ((WolvenKit.RED4.Types.ResourcePath)refinement.Argument).GetRedHash();
        try
        {
            using RedDBContext db = new();
            if (db.Files is null)
            {
                return [];
            }

            var related = refinement.Kind == CyberSearch.RefinementKind.Uses
                ? db.Files.Include("Uses")
                    .Where(x => x.Uses != null && x.Uses.Any(y => y.Hash == hash))
                    .Select(x => x.Hash)
                    .ToHashSet()
                : db.Files.Include("Uses")
                    .Where(x => x.Hash == hash && x.Uses != null)
                    .SelectMany(x => x.Uses!.Select(y => y.Hash))
                    .ToHashSet();

            if (related.Count == 0)
            {
                _loggerService.Info(refinement.Kind == CyberSearch.RefinementKind.Uses
                    ? $"Search: no file in the Wolvenkit Resources database uses {refinement.Argument} (or the database is older than it)."
                    : $"Search: the Wolvenkit Resources database lists no files {refinement.Argument} uses (or the database is older than it).");
            }

            return related;
        }
        catch (Exception e)
        {
            _loggerService.Error($"Search: the Wolvenkit Resources database could not be read ({e.Message}). Try (re)installing the plugin.");
            return [];
        }
    }


    internal void SetLeftSelectedItem(string itemName) =>
        LeftSelectedItem = LeftItems.ToList().FirstOrDefault(item => item.Name.Contains(itemName));

    public async void Refresh()
    {
        if (LeftSelectedItem is RedFileSystemModel left)
        {
            LeftSelectedItem = null;
            SetLeftSelectedItem(left.FullName);
        }

        if (SearchBarText is not null)
        {
            await PerformSearch(SearchBarText);
        }
    }

    // Force re-trigger
    public void RefreshModifierStates()
    {
        IsShiftKeyDown = false;
        IsShiftKeyDown = ModifierViewStateService.IsShiftBeingHeld;
        IsCtrlKeyDown = false;
        IsShiftKeyDown = ModifierViewStateService.IsCtrlBeingHeld;
    }

    #endregion methods

    // On initialization, scanArchives is read from the settings. On scan button click, we always want to scan.
    public void ScanModArchives(bool? executeScan = null, string? archiveName = null) =>
        _projectResourceTools.ScanModArchives(executeScan, archiveName);
}
