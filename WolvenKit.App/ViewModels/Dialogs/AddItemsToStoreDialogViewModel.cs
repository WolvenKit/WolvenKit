using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using WolvenKit.App.Extensions;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.App.Services;
using WolvenKit.Interfaces.Extensions;

namespace WolvenKit.App.ViewModels.Dialogs;

public partial class AddItemsToStoreDialogViewModel : ObservableObject
{
    [ObservableProperty] private List<string> _itemCodes = [];

    [ObservableProperty] private string _redsPath = string.Empty;
    [ObservableProperty] private string _yamlPath = string.Empty;

    [ObservableProperty] private bool _rememberValues;

    [ObservableProperty] private bool _isFinishEnabled;

    [ObservableProperty] private Dictionary<string, string> _yamlFiles = [];
    [ObservableProperty] private Dictionary<string, string> _redsFiles = [];

    public AddItemsToStoreDialogViewModel(Cp77Project project, ISettingsManager settings, List<string> itemCodes,
        bool rememberValues, string prevYamlPath, string prevRedsPath)
    {
        RememberValues = rememberValues;

        var yamlFiles = new Dictionary<string, string> { { "", "" } };
        yamlFiles.AddRange(project.ResourceFiles.Where(f => f.HasFileExtension("yaml"))
            .ToDictionary(f => f, f => f.Replace(project.ModDirectory, "")));

        ItemCodes = itemCodes;
        YamlFiles = yamlFiles;

        if (rememberValues && YamlFiles.ContainsValue(prevYamlPath))
        {
            YamlPath = prevYamlPath;
        }
        else if (YamlFiles.Count == 2)
        {
            YamlPath = YamlFiles.Last().Value;
        }

        var redsFiles = new Dictionary<string, string> { { "", "" } };
        redsFiles.AddRange(project.ResourceFiles.Where(f => f.HasFileExtension("reds"))
            .ToDictionary(f => f, f => f.Replace(project.ModDirectory, "")));

        RedsFiles = redsFiles;

        if (rememberValues && RedsFiles.ContainsValue(prevRedsPath))
        {
            RedsPath = prevRedsPath;
        }
        else if (RedsFiles.Count == 2)
        {
            RedsPath = RedsFiles.Last().Value;
        }
    }

    // turns out that pasting into a syncfusion textbox doesn't trigger the update event -.-
    public void Validate() => IsFinishEnabled = CanSave();

    public bool CanSave() =>
        ItemCodes.Count > 0 && !(string.IsNullOrEmpty(YamlPath) && string.IsNullOrEmpty(RedsPath));
}
