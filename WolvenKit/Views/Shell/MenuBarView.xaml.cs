using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Windows;
using System.Windows.Controls;
using ReactiveUI;
using Splat;
using WolvenKit.App.Interaction;
using WolvenKit.App.Interaction.Options;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.App.ViewModels.Dialogs;
using WolvenKit.App.ViewModels.Shell;
using WolvenKit.Helpers;

namespace WolvenKit.Views.Shell;

/// <summary>
/// Interaction logic for MenuBarView.xaml
/// </summary>
public partial class MenuBarView : ReactiveUserControl<MenuBarViewModel>
{
    private AppViewModel _mainViewModel;

    //public static MaterialsRepositoryDialog MaterialsRepositoryDia { get; set; }

    private void OpenPosePack(object sender, RoutedEventArgs e)
    {
        if (_mainViewModel.ActiveProject is Cp77Project project)
        {
            new Dialogs.PosePackDialog(project) { Owner = Window.GetWindow(this) }.ShowDialog();
        }
    }

    public MenuBarView()
    {
        ViewModel = Locator.Current.GetService<MenuBarViewModel>();
        DataContext = ViewModel;

        InitializeComponent();

        this.WhenActivated(disposables =>
        {

            _mainViewModel = Locator.Current.GetService<AppViewModel>();

            // Home
            this.BindCommand(ViewModel,
                       viewModel => viewModel.MainViewModel.ShowHomePageCommand,
                       view => view.HomeButton)
                   .DisposeWith(disposables);

            // File
            this.BindCommand(ViewModel,
                        viewModel => viewModel.MainViewModel.NewFileCommand,
                        view => view.MenuItemNewFile)
                    .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.NewPhotoModeFilesCommand,
                    view => view.MenuItemNewPhotoModeFiles)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.GenerateInkatlasCommand,
                    view => view.MenuItemGenerateInkatlas)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.GenerateMinimalQuestFilesCommand,
                    view => view.MenuItemGenerateMinimalQuest)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.AddOrEditRadioCommand,
                    view => view.MenuItemAddOrEditRadio)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.RegisterWorldbuilderFilesCommand,
                    view => view.MenuItemRegisterWorldbuilderFiles)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.GeneratePropItemCommand,
                    view => view.MenuItemGeneratePropFile)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.GenerateRefitMeshesCommand,
                    view => view.MenuItemGenerateRefitMeshes)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.AddPlayerHeadCommand,
                    view => view.MenuItemAddPlayerHead)
                .DisposeWith(disposables);
             this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.CreateCCXLHairFilesCommand,
                    view => view.MenuItemCreateCCXLHairFiles)
                .DisposeWith(disposables);
            // Archive
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.ImportArchiveCommand,
                    view => view.MenuItemImportArchive)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.AddAXlItemFilesCommand,
                    view => view.MenuItemAddAxlItemFiles)
                .DisposeWith(disposables);
           
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.AddAXlWeaponCommand,
                    view => view.MenuItemAddAxlWeapon)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.SaveFileCommand,
                    view => view.MenuItemSave)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.SaveAsCommand,
                    view => view.MenuItemSaveAs)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.SaveAllCommand,
                    view => view.MenuItemSaveAll)
                .DisposeWith(disposables);

            // Project
            this.BindCommand(ViewModel,
                       viewModel => viewModel.MainViewModel.NewProjectCommand,
                       view => view.MenuItemNewProject)
                   .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                       viewModel => viewModel.MainViewModel.OpenProjectCommand,
                       view => view.MenuItemOpenProject)
                   .DisposeWith(disposables);

            // Edit
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.ShowSettingsCommand,
                    view => view.ToolbarSettingsButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.ShowProjectSettingsCommand,
                    view => view.ToolbarProjectSettingsButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.ScanForBrokenReferencePathsCommand,
                    view => view.ToolbarProjectScanFilePathsButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.ScanForBrokenFilesCommand,
                    view => view.ToolbarProjectScanForBrokenFilesButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.FindUnusedFilesCommand,
                    view => view.ToolbarProjectFindUnusedFilesButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.DeleteEmptyFoldersCommand,
                    view => view.ToolbarProjectDeleteEmptyFoldersButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.DeleteEmptyMeshesCommand,
                    view => view.ToolbarProjectDeleteEmptyMeshesButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.RunFileValidationOnProjectCommand,
                    view => view.ToolbarProjectRunFileValidationButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.ImportFromEntitySpawnerCommand,
                    view => view.ToolbarImportEntitySpawnerButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.OpenLogsCommand,
                    view => view.ToolbarOpenLogsButton)
                .DisposeWith(disposables);

            // Build
            // Pack
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.PackModCommand,
                    view => view.MenuItemPack)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.PackRedModCommand,
                    view => view.MenuItemPackRedmod)
                .DisposeWith(disposables);

            // Install
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.PackInstallModCommand,
                    view => view.MenuItemPackInstallProject)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                   viewModel => viewModel.MainViewModel.PackInstallRedModCommand,
                   view => view.MenuItemPackInstallRedmodProject)
               .DisposeWith(disposables);

            // Launch
            this.BindCommand(ViewModel,
                       viewModel => viewModel.MainViewModel.PackInstallRunCommand,
                       view => view.ToolbarPackInstallLaunchButton)
                   .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                       viewModel => viewModel.MainViewModel.PackInstallRedModRunCommand,
                       view => view.ToolbarPackInstallRedmodLaunchButton)
                   .DisposeWith(disposables);

            // Clean All
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.CleanAllCommand,
                    view => view.MenuItemClean)
                .DisposeWith(disposables);

            // Hot Reload
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.HotInstallModCommand,
                    view => view.MenuItemHotInstallProject)
                .DisposeWith(disposables);

            // Launch Profiles
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.LaunchOptionsCommand,
                    view => view.MenuItemLaunchProfiles)
                .DisposeWith(disposables);

            // View

            // Tools
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.ShowSoundModdingToolCommand,
                    view => view.MenuItemShowSoundModdingTool)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                        viewModel => viewModel.OpenGameFolderCommand,
                        view => view.MenuItemOpenGameFolder)
                    .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.ShowScriptManagerCommand,
                    view => view.MenuItemShowScriptManager)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.ShowRedTypeTemplateManagerCommand,
                    view => view.MenuItemShowRedTypeTemplateManager)
                .DisposeWith(disposables);

            // Importers
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.ShowTextureImporterCommand,
                    view => view.MenuItemShowTextureImporter)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.ShowTextureExporterCommand,
                    view => view.MenuItemShowTextureExporter)
                .DisposeWith(disposables);

            this.BindCommand(ViewModel,
                    viewModel => viewModel.MainViewModel.ShowHashToolCommand,
                    view => view.MenuItemShowHashTool)
                .DisposeWith(disposables);

            // Game
            this.BindCommand(ViewModel,
                        viewModel => viewModel.MainViewModel.LaunchGameCommand,
                        view => view.ToolbarLaunchButton)
                    .DisposeWith(disposables);
            this.BindCommand(ViewModel,
                       viewModel => viewModel.MainViewModel.LaunchGameCommand,
                       view => view.ToolbarLaunchSteamButton)
                   .DisposeWith(disposables);

            // Extensions
            this.BindCommand(ViewModel,
                   viewModel => viewModel.MainViewModel.ShowPluginCommand,
                   view => view.MenuItemShowPluginTool)
               .DisposeWith(disposables);

            // visibility
            this.Bind(ViewModel,
                    viewModel => viewModel.ProjectExplorerCheckbox,
                    view => view.ProjectExplorerCheckbox.IsChecked)
                .DisposeWith(disposables);
            this.Bind(ViewModel,
                    viewModel => viewModel.AssetBrowserCheckbox,
                    view => view.AssetBrowserCheckbox.IsChecked)
                .DisposeWith(disposables);
            this.Bind(ViewModel,
                viewModel => viewModel.PropertiesCheckbox,
                    view => view.PropertiesCheckbox.IsChecked)
                .DisposeWith(disposables);
            this.Bind(ViewModel,
                    viewModel => viewModel.LogCheckbox,
                    view => view.LogCheckbox.IsChecked)
                .DisposeWith(disposables);
            this.Bind(ViewModel,
                    viewModel => viewModel.TweakBrowserCheckbox,
                    view => view.TweakBrowserCheckbox.IsChecked)
                .DisposeWith(disposables);
            this.Bind(ViewModel,
                    viewModel => viewModel.LocKeyBrowserCheckbox,
                    view => view.LocKeyBrowserCheckbox.IsChecked)
                .DisposeWith(disposables);
        });
    }

    private void SetLayoutToDefault(object sender, RoutedEventArgs e) => DockingAdapter.G_Dock.LoadDefaultLayout();
    private void SaveLayoutToProject(object sender, RoutedEventArgs e) => DockingAdapter.G_Dock.SaveLayout();

    private void ResetDefaultLayout(object sender, RoutedEventArgs e) => DockingAdapter.G_Dock.ResetDefaultLayout();

    private void SaveCurrentLayoutToDefault(object sender, RoutedEventArgs e) => DockingAdapter.G_Dock.SaveLayout(true);
    private void GenerateMaterialRepoButton_Click(object sender, RoutedEventArgs e) => Interactions.ShowMaterialRepositoryView();

    private void GenerateItemCodes_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not MenuBarViewModel vm)
        {
            return;
        }

        var itemCodes = vm.GenerateItemCodesFromYaml();

        if (itemCodes.Count == 0)
        {
            return;
        }

        Interactions.ShowDictionaryAsCopyableList(
            new ShowDictAsCopyableListDialogOptions("Item codes:", "These are your item codes", itemCodes));
    }


    private void AddItemsToVendor_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not MenuBarViewModel vm || vm.MainViewModel.ActiveProject is not Cp77Project project)
        {
            return;
        }

        var dialogVm = Interactions.AddItemsToStore((project, _mainViewModel.SettingsManager, GenerateItemCodes));

        vm.AddItemCodesToFiles(dialogVm);
        return;

        // A record without $instances has an empty entry: its key is the item code
        List<string> GenerateItemCodes() => vm.GenerateItemCodesFromYaml()
            .SelectMany(record => record.Value.Select(name => string.IsNullOrWhiteSpace(name) ? record.Key : name))
            .Where(code => code.StartsWith("Items."))
            .Distinct().ToList();
    }



    /// <summary>
    /// Rebuilds the theme list every time, so new / renamed / deleted themes show up without extra plumbing.
    /// </summary>
    private void MenuItemTheme_OnSubmenuOpened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, MenuItemTheme))
        {
            return; // bubbled up from a nested submenu
        }

        var themeService = ThemeUiHelper.ThemeService;
        var current = themeService.Current;
        var owner = Window.GetWindow(this);

        MenuItemTheme.Items.Clear();

        // one submenu per group (dark / light built-in themes, the user's own), so the menu stays short
        // however many themes there are; each theme with a background + accent swatch
        foreach (var (group, themes) in ThemeListHelper.Group(themeService))
        {
            var containsCurrent = themes.Contains(current);
            var groupItem = new MenuItem
            {
                Header = containsCurrent ? $"{group}  ✓" : group,
                FontWeight = containsCurrent ? FontWeights.SemiBold : FontWeights.Normal
            };
            MenuItemTheme.Items.Add(groupItem);

            foreach (var theme in themes)
            {
                var item = new MenuItem
                {
                    Header = theme.DisplayName,
                    Icon = ThemeListHelper.CreateSwatch(themeService, theme),
                    FontWeight = ReferenceEquals(theme, current) ? FontWeights.SemiBold : FontWeights.Normal,
                    ToolTip = string.IsNullOrEmpty(theme.Description) ? null : theme.Description
                };
                if (ReferenceEquals(theme, current))
                {
                    item.Header = $"{theme.DisplayName}  ✓";
                }
                var name = theme.Name;
                item.Click += (_, _) => themeService.SetActive(name);
                groupItem.Items.Add(item);
            }
        }

        MenuItemTheme.Items.Add(new Separator());

        var edit = new MenuItem { Header = current.IsBuiltIn ? "Customize current theme…" : "Edit current theme…" };
        edit.Click += (_, _) => ThemeUiHelper.OpenEditor(themeService.Current, owner);
        MenuItemTheme.Items.Add(edit);

        var import = new MenuItem { Header = "Import theme…" };
        import.Click += (_, _) => ThemeUiHelper.Import(owner);
        MenuItemTheme.Items.Add(import);

        var folder = new MenuItem { Header = "Open themes folder" };
        folder.Click += (_, _) => ThemeUiHelper.OpenThemesFolder();
        MenuItemTheme.Items.Add(folder);
    }
}
