using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using WolvenKit.App.Controllers;
using WolvenKit.App.Helpers;
using WolvenKit.App.Interaction;
using WolvenKit.App.Models;
using WolvenKit.App.Services;
using WolvenKit.App.ViewModels.Dialogs;
using WolvenKit.App.ViewModels.Exporters;
using WolvenKit.App.ViewModels.Shell;
using WolvenKit.App.ViewModels.Tools;
using WolvenKit.Common;
using WolvenKit.Common.Extensions;
using WolvenKit.Common.Model;
using WolvenKit.Common.Model.Arguments;
using WolvenKit.Common.Services;
using WolvenKit.Core.Interfaces;
using WolvenKit.Core.Services;
using WolvenKit.Modkit.RED4.Opus;
using WolvenKit.RED4.Archive;
using WolvenKit.RED4.CR2W;

namespace WolvenKit.App.ViewModels.Importers;

public partial class ImportViewModel : AbstractImportExportViewModel
{
    private readonly AppViewModel _appViewModel;
    private readonly ILoggerService _loggerService;
    private readonly IProjectManager _projectManager;
    private readonly IProgressService<double> _progressService;
    private readonly IGameControllerFactory _gameController;
    private readonly Red4ParserService _parserService;
    private readonly ImportExportHelper _importExportHelper;

    public ImportViewModel(
        AppViewModel appViewModel,
        IAppArchiveManager archiveManager,
        INotificationService notificationService,
        ISettingsManager settingsManager,
        ILoggerService loggerService,
        IProjectManager projectManager,
        IProgressService<double> progressService,
        IGameControllerFactory gameController,
        Red4ParserService parserService,
        ImportExportHelper importExportHelper) : base(archiveManager, notificationService, settingsManager, "Import Tool", "Import Tool")
    {
        _appViewModel = appViewModel;
        _loggerService = loggerService;
        _projectManager = projectManager;
        _progressService = progressService;
        _gameController = gameController;
        _parserService = parserService;
        _importExportHelper = importExportHelper;

        PropertyChanged += ImportExportViewModel_PropertyChanged;
        _appViewModel.OnInitialProjectLoaded += AppViewModel_OnInitialProjectLoaded;
    }

    #region Commands

    [RelayCommand(CanExecute = nameof(IsAnyFileSelected))]  // notify in ImportView.xaml.cs
    private void DefaultSettings()
    {
        foreach (var item in Items.Where(x => x.IsChecked))
        {
            if (item.Properties is not XbmImportArgs xbmImportArgs)
            {
                continue;
            }

            // set default settings from filename
            item.SetProperties(ImportableItemViewModel.LoadXbmDefaultSettings(item.BaseFile));
            _loggerService?.Info($"Loaded settings for \"{item.Name}\": Parsed filename");
        }
    }

    [RelayCommand(CanExecute = nameof(IsAnyFileSelected))]  // notify in ImportView.xaml.cs
    private void ImportSettings()
    {
        foreach (var item in Items.Where(x => x.IsChecked))
        {
            if (item.Properties is not XbmImportArgs xbmImportArgs)
            {
                continue;
            }

            // import settings from vanilla
            if (ImportableItemViewModel.TryLoadXbmSettingsFromGame(item.BaseFile, _archiveManager, _projectManager, _parserService, out var args))
            {
                item.SetProperties(args);
                _loggerService?.Info($"Loaded settings for \"{item.Name}\": Parsed game file");
            }
            else
            {
                // fall back to default settings
                item.SetProperties(ImportableItemViewModel.LoadXbmDefaultSettings(item.BaseFile));
                _loggerService?.Warning($"Could not load settings for \"{item.Name}\" from game");
            }
        }
    }

    #endregion

    protected override async Task ExecuteProcessBulkAsync(bool all = false)
    {
        if (_gameController.GetController() is not RED4Controller || !Items.Any())
        {
            return;
        }

        if (_archiveManager.ProjectArchive is not FileSystemArchive projectArchive)
        {
            _loggerService.Error("No project loaded!");
            return;
        }

        IsProcessing = true;
        var progress = 0;
        _progressService.Report(0.1);

        var importItems = Items
            .Where(x => x.IsChecked || (all && (VisibleItemPaths.Count == 0 || VisibleItemPaths.Contains(x.BaseFile))))
            .Where(x => !x.Extension.Equals(nameof(ERawFileFormat.wav)))
            .Cast<ImportableItemViewModel>()
            .ToList();

        // Fix https://github.com/WolvenKit/WolvenKit/issues/2343
        // Group by extension and order based on ImportArgs
        var importGroups = importItems
            .GroupBy(x => x.Extension.ToLowerInvariant())
            .OrderBy(x => x.Key)
            .ToDictionary(
                x => x.Key,
                x => x.OrderBy(GetImportExportProcessingOrder).ToList()
            );

        var total = importItems.Count;
        var successful = 0;
        var failedItems = new List<string>();

        // Save any open dirty files once on the UI thread instead of marshaling per worker iteration
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            foreach (var item in importItems)
            {
                _appViewModel.SaveFile(item.BaseFile);
            }
        });

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, 16)
        };

        try
        {
            foreach (var importGroup in importGroups)
            {
                // Execute processing-order buckets sequentially (e.g., Mesh before Morphtarget)
                // while running items within the same bucket in bounded parallel.
                foreach (var orderBucket in importGroup.Value.GroupBy(GetImportExportProcessingOrder).OrderBy(g => g.Key))
                {
                    await Parallel.ForEachAsync(orderBucket, parallelOptions, async (item, _) =>
                    {
                        if (await ImportSingleAsync(item, projectArchive))
                        {
                            Interlocked.Increment(ref successful);
                        }
                        else
                        {
                            lock (failedItems)
                            {
                                failedItems.Add(item.BaseFile);
                            }
                        }

                        Interlocked.Increment(ref progress);
                        _progressService.Report(progress / (float)total);
                    });
                }
            }

            await ImportWavs(Items.Where(x => x.IsChecked ||
                                              (all && (VisibleItemPaths.Count == 0 ||
                                                       VisibleItemPaths.Contains(x.BaseFile))))
                .Where(x => x.Extension.Equals(nameof(ERawFileFormat.wav)))
                .Select(x => x.BaseFile)
                .ToList()
            );
        }
        finally
        {
            IsProcessing = false;
            _progressService.IsIndeterminate = false;
        }

        if (successful > 0)
        {
            _notificationService.Success(
                $"{successful}/{total} files have been processed and are available in the Project Explorer's 'archive' section");
            _loggerService.Success(
                $"{successful}/{total} files have been processed and are available in the Project Explorer's 'archive' section");
        }

        //We format the list of failed export/import items here
        if (failedItems.Count > 0)
        {
            var failedItemsErrorString = $"The following items failed:\n{string.Join("\n", failedItems)}";
            _notificationService.Error(failedItemsErrorString); //notify once only
            _loggerService.Error(failedItemsErrorString);
            if (failedItems.Any(s => s.EndsWith(".mesh")))
            {
                _loggerService.Error("You can try exporting them without material or garment support, or use the experimental exporter.");
            }
        }

        _progressService.Completed();

        await Application.Current.Dispatcher.InvokeAsync(() => _appViewModel.ReloadChangedFiles());
    }

    private Task<bool> ImportWavs(List<string> wavs)
    {
        if (wavs.Count == 0)
        {
            return Task.FromResult(true);
        }

        var proj = _projectManager.ActiveProject;
        if (proj is null)
        {
            return Task.FromResult(false);
        }

        if (_gameController.GetController() is RED4Controller cp77Controller)
        {
            return Task.Run(() => OpusTools.ImportWavs(_archiveManager, wavs, new DirectoryInfo(proj.RawDirectory), new DirectoryInfo(proj.ModDirectory)));
        }

        return Task.FromResult(false);
    }

    private async Task<bool> ImportSingleAsync(ImportableItemViewModel item, FileSystemArchive projectArchive)
    {
        var fi = new FileInfo(item.BaseFile);
        if (!fi.Exists)
        {
            return false;

        }

        if (item.Properties is not ImportArgs prop)
        {
            throw new ArgumentException("incorrect type, expected ImportArgs", nameof(item));
        }

        var settings = new GlobalImportArgs().Register(prop);
        if (!_importExportHelper.Finalize(prop, settings))
        {
            return false;
        }

        var rawDir = new DirectoryInfo(projectArchive.Project.RawDirectory);
        var redrelative = new RedRelativePath(rawDir, fi.GetRelativePath(rawDir));

        try
        {
            return await _importExportHelper.Import(redrelative, settings, new DirectoryInfo(projectArchive.Project.ModDirectory));
        }
        catch (Exception e)
        {
            _loggerService.Error($"Could not import {item.Name}");
            _loggerService.Error(e);
        }

        return false;
    }

    private int GetImportExportProcessingOrder(ImportableItemViewModel item)
    {
        if (item.Properties is GltfImportArgs args)
        {
            // Import `Mesh` before `Morphtarget` to avoid concurrent file
            // access.
            return args.ImportFormat switch
            {
                GltfImportAsFormat.Mesh => 0,
                GltfImportAsFormat.Rig => 0,
                GltfImportAsFormat.Anims => 0,
                GltfImportAsFormat.PhysicalScene => 0,
                GltfImportAsFormat.MeshWithRig => 1,
                GltfImportAsFormat.Morphtarget => 1,
                _ => 2,
            };
        }
        return 100;
    }

    protected override async Task LoadFilesAsync()
    {
        if (_projectManager.ActiveProject is null)
        {
            return;
        }

        var files = Directory.GetFiles(_projectManager.ActiveProject.RawDirectory, "*", SearchOption.AllDirectories)
            .Where(ImportExportHelper.CanImportFilepath).ToList();

        // do not refresh if the files are the same
        if(Enumerable.SequenceEqual( Items.Select(x => x.BaseFile), files))
        {
            return;
        }

        _progressService.IsIndeterminate = true;

        var viewModels = await Task.Run(() =>
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<ImportableItemViewModel>(files.Count);
            foreach (var filePath in files)
            {
                if (!seen.Add(filePath))
                {
                    continue;
                }

                try
                {
                    list.Add(new ImportableItemViewModel(filePath, _archiveManager, _projectManager, _parserService));
                }
                catch
                {
                    _loggerService.Error($"Skipping {filePath} (failed to read)");
                }
            }
            return list;
        });

        Items.Clear();
        foreach (var vm in viewModels)
        {
            Items.Add(vm);
        }

        ProcessAllCommand.NotifyCanExecuteChanged();
        _progressService.IsIndeterminate = false;
    }

    public Task InitCollectionEditor(CallbackArguments args)
    {
        if (args.Arg is not ImportArgs importArgs)
        {
            return Task.CompletedTask;
        }

        switch (importArgs)
        {
            case GltfImportArgs gltfimport:
            {
                InitGltfCollectionEditor(args, gltfimport);
                break;
            }
            default:
                break;
        }

        return Task.CompletedTask;
    }

    private void InitGltfCollectionEditor(CallbackArguments args, GltfImportArgs gltfImportArgs)
    {
        var fetchExtension = ERedExtension.mesh;
        List<FileEntry> selectedEntries = new();
        switch (args.PropertyName)
        {
            case nameof(GltfImportArgs.Rig):
                selectedEntries = gltfImportArgs.Rig;
                fetchExtension = ERedExtension.rig;
                break;
            case nameof(GltfImportArgs.BaseMesh):
                selectedEntries = gltfImportArgs.BaseMesh;
                fetchExtension = ERedExtension.mesh;
                break;
            default:
                break;
        }

        List<IDisplayable> selectedItems = selectedEntries
            .Select(_ => new CollectionItemViewModel<FileEntry>(_))
            .Cast<IDisplayable>()
            .ToList();

        var availableItems = _archiveManager
            .GetGroupedFiles()[$".{fetchExtension}"]
            .Select(x => new CollectionItemViewModel<FileEntry>((FileEntry)x))
            .GroupBy(x => x.Name)
            .Select(x => x.First())
            .Cast<IDisplayable>()
            .ToList();

        // open dialogue
        if ((availableItems, selectedItems) is not (IEnumerable<IDisplayable>, IEnumerable<IDisplayable>) a)
        {
            throw new NotImplementedException();
        }

        var result = Interactions.ShowCollectionView(a);
        switch (args.PropertyName)
        {
            case nameof(GltfImportArgs.Rig):
                gltfImportArgs.Rig.Clear();

                var rig = result.Cast<CollectionItemViewModel<FileEntry>>().Select(x => x.Model).FirstOrDefault();
                if (rig is not null)
                {
                    gltfImportArgs.Rig.Add(rig);
                    _notificationService.Success($"Selected Rig was added to MeshWithRig arguments: {rig.Name}");
                }
                else
                {
                    _notificationService.Success("Rigs were cleared");
                }

                gltfImportArgs.ImportFormat = GltfImportAsFormat.MeshWithRig;
                break;

            case nameof(GltfImportArgs.BaseMesh):
                var mesh = result.Cast<CollectionItemViewModel<FileEntry>>().Select(x => x.Model).FirstOrDefault();
                if (mesh is not null)
                {
                    gltfImportArgs.BaseMesh = new List<FileEntry>() { };
                    _notificationService.Success($"Selected Mesh was added to Mesh arguments.");
                }

                gltfImportArgs.ImportFormat = GltfImportAsFormat.Mesh;
                break;

            default:
                break;
        }
    }

    private void AppViewModel_OnInitialProjectLoaded(object? sender, EventArgs e)
    {
        DispatcherHelper.RunOnMainThread(async () =>
        {
            await Refresh();
        }, DispatcherPriority.ContextIdle);
    }
}
