using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DynamicData.Binding;
using WolvenKit.App.Models;
using WolvenKit.App.ViewModels.Tools.EditorDifficultyLevel;
using WolvenKit.Common;
using WolvenKit.Core;
using WolvenKit.Core.Exceptions;
using WolvenKit.Core.Extensions;

namespace WolvenKit.App.Services;

/// <summary>
/// This handles the application settings defined by the user.
/// </summary>
public partial class SettingsManager : ObservableObject, ISettingsManager
{
    private bool _isLoaded;

    private readonly string _assemblyVersion;


    private static readonly JsonSerializerOptions s_options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Default constructor.
    /// </summary>
    public SettingsManager()
    {
        _assemblyVersion = CommonFunctions.GetAssemblyVersion(Constants.AssemblyName).ToString();

        _ = this.WhenAnyPropertyChanged(
            nameof(ReddbHash),
            nameof(InstallerHash),

            nameof(LastUsedProjectPath),
            nameof(LastLaunchProfile),

            nameof(PinnedOrder),
            nameof(RecentOrder),
            nameof(PreviewGenerateOnAppearanceSwitch),

            // Cyberpunk
            nameof(CP77ExecutablePath),
            nameof(CP77LaunchCommand),
            nameof(CP77LaunchOptions),
            nameof(MaterialRepositoryPath),
            nameof(AnalyzeModArchives),
            nameof(ExtraModDirPath),

            // Display
            nameof(ShowCNameAsHex),
            nameof(ShowResourcePathAsHex),
            nameof(ShowNodeRefAsHex),
            nameof(ShowTweakDBIDAsHex),
            nameof(ShowReferenceGraph),
            nameof(GameLanguage),
            nameof(ShowGraphEditorNodeProperties),
            nameof(UseSwapChainRendering),

            // FileEditor
            nameof(TreeViewGroups),
            nameof(TreeViewGroupSize),
            nameof(DefaultEditorDifficultyLevel),
            nameof(TreeViewIgnoredExtensions),

            // General
            nameof(AutoUpdateOnStartup),
            nameof(AlwaysAskBeforeUpdating),
            nameof(ShowGuidedTour),
            nameof(ThemeAccentString),
            nameof(ActiveTheme),
            nameof(DefaultProjectPath),
            nameof(ModderName),
            nameof(ModderEmail),
            nameof(ModderCustomAtelierRecord),

            // Interface
            nameof(UiScale),
            nameof(ShowFilePreview),
            nameof(LiveSearch),
            nameof(ProjectExplorerSortOrder),
            nameof(ShowAdvancedOptions),
            nameof(MultilayerPaletteGrid),
            nameof(ShowColorScaleDropdown),
            nameof(RefactoringCheckboxDefaultValue),
            nameof(ShowRedmodInRibbon),
            nameof(UseValidatingEditor),
            nameof(ReopenLastProject),
            nameof(NumFilesToReopen),
            nameof(ReopenFiles),
            nameof(ShowVerboseLogOutput),
            nameof(IsDiscordRPCEnabled),
            nameof(RefitFemalePresets),
            nameof(RefitMalePresets),
            nameof(UseAuthorNameAsSubfolder)
            )
          .Subscribe(_ =>
          {

              if (_isLoaded)
              {
                  Save();
              }
          });
    }

    #region lifecycle

    public static SettingsManager Load()
    {
        var dto = LoadFromFile();

        var settings =
            dto != null
            ? dto.ToSettingsManager()
            : new SettingsManager();

        settings._isLoaded = true;

        if (dto?.IsDirty == true)
        {
            settings.Save();
        }
        return settings;
    }

    public void Save()
    {
        if (!_isLoaded)
        {
            return;
        }

        var json = JsonSerializer.Serialize(new SettingsDto(this), s_options);
        File.WriteAllText(GetConfigurationPath(), json);
        // _loggerService.Info("Settings saved.");
    }

    public void Bounce()
    {
        Save();
        var bouncedSettings = LoadFromFile();
        bouncedSettings?.ReconfigureSettingsManager(this);
    }

    private static SettingsDto? LoadFromFile()
    {
        if (!File.Exists(GetConfigurationPath()))
        {
            return null;
        }
        try
        {
            var jsonString = File.ReadAllText(GetConfigurationPath());
            var dto = JsonSerializer.Deserialize<SettingsDto>(jsonString, s_options);

            return dto;
        }
        catch (Exception)
        {
            return null;
        }

    }

    #endregion lifecycle

    #region properties

    [Display(Name = "Settings Version", GroupName = "General")]
    [ObservableProperty]
    [property: System.ComponentModel.Browsable(false)]
    private int _settingsVersion;

    [ObservableProperty]
    [property: System.ComponentModel.Browsable(false)]
    private string? _reddbHash;

    [ObservableProperty]
    [property: System.ComponentModel.Browsable(false)]
    private string? _installerHash;

    [ObservableProperty]
    [property: System.ComponentModel.Browsable(false)]
    private Dictionary<string, LaunchProfile> _launchProfiles = [];

    [ObservableProperty]
    [property: System.ComponentModel.Browsable(false)]
    private Dictionary<string, bool>? _scriptStatus;

    [ObservableProperty]
    [property: System.ComponentModel.Browsable(false)]
    private string? _lastUsedProjectPath;

    [ObservableProperty]
    [property: System.ComponentModel.Browsable(false)]
    private string? _lastLaunchProfile;

    [ObservableProperty]
    [property: System.ComponentModel.Browsable(false)]
    private int _pinnedOrder;

    [ObservableProperty]
    [property: System.ComponentModel.Browsable(false)]
    private int _recentOrder;

    /// <summary>Mesh and entity previews: "Generate on Appearance Switch" in the Materials section.</summary>
    [ObservableProperty]
    [property: System.ComponentModel.Browsable(false)]
    private bool _previewGenerateOnAppearanceSwitch = true;

    #region Cyberpunk

    [Display(Name = "Game Executable Path (.exe)", GroupName = "Cyberpunk")]
    [ObservableProperty]
    private string? _cP77ExecutablePath;

    // This should be conditionally updated by CP77ExecutablePath, but not implemented..
    [Display(Name = "Launch Command (executable or other command (e.g. steam:// uri)", GroupName = "Cyberpunk")]
    [ObservableProperty]
    private string? _cP77LaunchCommand;

    [Display(Name = "Launch Options or Command-Line Parameters To Launch Command", GroupName = "Cyberpunk")]
    [ObservableProperty]
    private string? _cP77LaunchOptions;

    [Display(Name = "Depot Path", GroupName = "Cyberpunk")]
    [ObservableProperty]
    private string? _materialRepositoryPath;

    [Display(Name = "Analyze mods", Description = "Scan installed mods for file paths when opening mod browser", GroupName = "Cyberpunk")]
    [ObservableProperty]
    private bool _analyzeModArchives;

    [Display(Name = "Additional Mod directory", Description = "Path to an optional directory containing mod archives", GroupName = "Cyberpunk")]
    [ObservableProperty]
    private string? _extraModDirPath;

    #endregion

    #region Display

    [Display(Name = "3D previews: render to their own window (swap chain)",
        Description = "On automatically under Linux / Proton, keep it on there. On Windows, only for empty or black previews (virtual machine, Remote Desktop).",
        GroupName = "Display")]
    [ObservableProperty]
    private bool _useSwapChainRendering;

    [Display(Name = "Show CName hashes as hex", GroupName = "Display")]
    [ObservableProperty]
    private bool _showCNameAsHex;

    [Display(Name = "Show ResourcePath hashes as hex", GroupName = "Display")]
    [ObservableProperty]
    private bool _showResourcePathAsHex;

    [Display(Name = "Show NodeRef hashes as hex", GroupName = "Display")]
    [ObservableProperty]
    private bool _showNodeRefAsHex;

    [Display(Name = "Show TweakDBID hashes as hex", GroupName = "Display")]
    [ObservableProperty]
    private bool _showTweakDBIDAsHex;

    [Display(Name = "Show reference graph", GroupName = "Display")]
    [ObservableProperty]
    private bool _showReferenceGraph;

    [Display(Name = "Game language used for LocKeys", GroupName = "Display")]
    [ObservableProperty]
    private EGameLanguage _gameLanguage = EGameLanguage.en_us;

    [Display(Name = "Show Graph Editor Node Properties", GroupName = "Display")]
    [ObservableProperty]
    private bool _showGraphEditorNodeProperties = true;

    #endregion

    #region FileEditor

    [Display(Name = "Group Large Collections", GroupName = "File Editor")]
    [ObservableProperty]
    private bool _treeViewGroups;

    [Display(Name = "Group Size", GroupName = "File Editor")]
    [ObservableProperty]
    private uint _treeViewGroupSize = 100;

    [Display(Name = "Editor default mode (recommended: Easy)", GroupName = "File Editor")]
    [ObservableProperty]
    private EditorDifficultyLevel _defaultEditorDifficultyLevel;

    [Display(Name = "Ignored Extensions (Open using System Editor. Syntax: .ext1|.ext2)", GroupName = "File Editor")]
    [ObservableProperty]
    private string? _treeViewIgnoredExtensions = "";

    #endregion

    #region General

    [Display(Name = "Auto Update On Startup", GroupName = "General")]
    [ObservableProperty]
    private bool _autoUpdateOnStartup = true;

    [Display(Name = "Always Ask Before Updating", GroupName = "General")]
    [ObservableProperty]
    private bool _alwaysAskBeforeUpdating = true;

    [Display(Name = "Update Channel", GroupName = "General")]
    [ObservableProperty]
    private EUpdateChannel _updateChannel;  // deprecated

    [Display(Name = "Show Guided Tour", GroupName = "General")]
    [ObservableProperty]
    private bool _showGuidedTour = true;

    /// <summary>
    /// Legacy accent setting. Migrated into a user theme on first start, kept for older configs.
    /// </summary>
    [Display(Name = "Theme Accent", GroupName = "General")]
    [ObservableProperty]
    [property: System.ComponentModel.Browsable(false)]
    private string? _themeAccentString;

    [Display(Name = "Theme", Description = "Color theme of the interface. Applied immediately.", GroupName = "General")]
    [ObservableProperty]
    private string? _activeTheme;

    [Display(Name = "Default project path", Description = "Path to the directory where you store your mods", GroupName = "General")]
    [ObservableProperty]
    private string? _defaultProjectPath;

    [Display(Name = "Your name", Description = "Will be used for project properties on creation", GroupName = "General")]
    [ObservableProperty]
    private string? _modderName;

    [Display(Name = "Your e-Mail", Description = "Will be used for project properties on creation", GroupName = "General")]
    [ObservableProperty]
    private string? _modderEmail;

    [Display(Name = "Your Custom Atelier Record", Description = "Name of the list for your self-updating atelier store",
        GroupName = "General")]
    [ObservableProperty]
    private string? _modderCustomAtelierRecord;

    #endregion

    #region Project

    [Display(Name = "Open last project on launch?",
        Description = "Will re-open the last project",
        GroupName = "Project")]
    [ObservableProperty]
    private bool _reopenLastProject;

    [Display(Name = "Re-open files on project open?",
        Description = "Deactivate to disable",
        GroupName = "Project")]
    [ObservableProperty]
    private bool _reopenFiles;

    [Display(Name = "Number of files to reopen",
        Description = "Increase the number at your own risk!",
        GroupName = "Project")]
    [ObservableProperty]
    private int _numFilesToReopen;

    [Display(Name = "Use author name for subfolders?",
        Description = "Subfolders: Group by project author instead of project name where possible?",
        GroupName = "Project")]
    [ObservableProperty]
    private bool _UseAuthorNameAsSubfolder;

    #endregion

    #region Interface

    private int _uiScale;

    [Display(Name = "Scale UI (%)",
        Description = "Resize fonts/icons to improve interface for your screen resolution.",
        GroupName = "Interface")]
    public int UiScale
    {
        get => _uiScale;
        set
        {
            if (value is < 100 or > 900)
            {
                value = 100;
            }
            SetProperty(ref _uiScale, value);
        }
    }

    [Display(Name = "Show File Preview", GroupName = "Interface")]
    [ObservableProperty]
    private bool _showFilePreview = true;

    [Display(Name = "Live Search", Description = "Filter as you type in Project Explorer, Tweak Browser, LocKey Browser, New File and the multilayer palette. When disabled, press Enter or click Search to apply.", GroupName = "Interface")]
    [ObservableProperty]
    private bool _liveSearch = true;

    [Display(Name = "Project Explorer: sort order", Description = "FoldersOnTop: folders above files. Alphabetical: folders and files together, by name.", GroupName = "Interface")]
    [ObservableProperty]
    private ProjectExplorerSortOrder _projectExplorerSortOrder;

    [Display(Name = "Import/Export: Show advanced Options", GroupName = "Interface")]
    [ObservableProperty]
    private bool _showAdvancedOptions;

    [Display(Name = "Multilayer palette as a grid",
        Description = "The colors of a layer's template as a grid (color groups as columns, like CDPR's material browser); off: as rows (like the Blender add-on). Also the Grid / Rows switch above the palette.",
        GroupName = "Interface")]
    [ObservableProperty]
    private bool _multilayerPaletteGrid = true;

    [Display(Name = "Multilayer colorScale: show the name dropdown with the palette",
        Description = "Off: the colorScale dropdown only shows when the layer's template has no palette to pick from.",
        GroupName = "Interface")]
    [ObservableProperty]
    private bool _showColorScaleDropdown;

    [Display(Name = "Update references on rename",
        Description = "When renaming or moving a file or folder, should Wolvenkit try to update all references to it?",
        GroupName = "Interface")]
    [ObservableProperty]
    private bool _refactoringCheckboxDefaultValue;

    [Display(Name = "Show REDmod in Ribbon",
        Description = "Display 'Pack as REDmod' and 'Install as REDMod' in the ribbon?",
        GroupName = "Interface")]
    [ObservableProperty]
    private bool _showRedmodInRibbon;

    [Display(Name = "Use validating editor?",
        Description = "Editor fields validate themselves (or try to). Disable this if you run into editor performance issues.",
        GroupName = "Interface")]
    [ObservableProperty]
    private bool _useValidatingEditor;

    [Display(Name = "Show verbose log output",
        Description = "Will give you all the information",
        GroupName = "Interface")]
    [ObservableProperty]
    private bool _showVerboseLogOutput;

    [Display(Name = "Enable Discord RPC integration",
        Description = "Show on Discord that you're currently modding",
        GroupName = "Interface")]
    [ObservableProperty]
    private bool _isDiscordRPCEnabled;


    [Display(Name = "Exclude archives from scan by name (comma separated)",
        Description = "Exclude archives from scan if you know that they'll lead to exceptions (only the base name)",
        GroupName = "Interface")]
    [ObservableProperty]
    private string _archiveNamesExcludeFromScan = "basegame_AMM_Props";

    [Display(Name = "Default female refits (comma separated)",
        Description = "Used to prefill the Generate refit meshes female list.",
        GroupName = "Interface")]
    [ObservableProperty]
    private string _refitFemalePresets = "lush, elegy, angel, ebb, ebbp, ebbrb, ebbprb, rb, flat, vvs";

    [Display(Name = "Default male refits (comma separated)",
        Description = "Used to prefill the Generate refit meshes male list.",
        GroupName = "Interface")]
    [ObservableProperty]
    private string _refitMalePresets = "atlas, gymfiend";

    #endregion

    #endregion properties

    #region methods

    public string GetVersionNumber() => _assemblyVersion;

    private static string GetConfigurationPath() => Path.Combine(ISettingsManager.GetAppData(), "config.json");

    public Color GetThemeAccent() =>
       !string.IsNullOrEmpty(ThemeAccentString)
           ? (Color)ColorConverter.ConvertFromString(ThemeAccentString)
           : (Color)ColorConverter.ConvertFromString("#DF2935");

    public void SetThemeAccent(Color color) => ThemeAccentString = color.ToString();
    public string GetRED4GameRootDir()
    {
        if (CP77ExecutablePath is null)
        {
            throw new WolvenKitException(0x4002, "Your Cyberpunk game executable isn't set");
        }

        var fi = new FileInfo(CP77ExecutablePath);

        return fi.Directory is { Parent.Parent: { } }
            ? Path.Combine(fi.Directory.Parent.Parent.FullName)
            : throw new DirectoryNotFoundException();
    }

    public string GetRED4GameExecutablePath() => CP77ExecutablePath.NotNull();

    // If no launch command is set, use the executable path
    public string GetRED4GameLaunchCommand() => CP77LaunchCommand ?? CP77ExecutablePath ?? "";

    public string GetRED4GameLaunchOptions() => CP77LaunchOptions ?? "";

    public string GetRED4GameLegacyModDir()
    {
        var dir = Path.Combine(GetRED4GameRootDir(), "archive", "pc", "mod");
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        return dir;
    }

    public string GetRED4GameModDir()
    {
        //var dir = Path.Combine(GetRED4GameRootDir(), "archive", "pc", "mod");
        var dir = Path.Combine(GetRED4GameRootDir(), "mods");
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        return dir;
    }

    public string? GetRED4OodleDll() => string.IsNullOrEmpty(GetRED4GameRootDir())
            ? null
            : Path.Combine(GetRED4GameRootDir(), "bin", "x64", Core.Constants.Oodle);

    public bool IsHealthy() => File.Exists(CP77ExecutablePath) && File.Exists(GetRED4OodleDll());

    #endregion methods
}
