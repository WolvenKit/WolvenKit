using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using WolvenKit.App.Extensions;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.App.Services;
using WolvenKit.Interfaces.Extensions;

namespace WolvenKit.App.ViewModels.Dialogs;

public partial class AddItemsToStoreDialogViewModel : ObservableObject
{
    private readonly ISettingsManager _settings;
    private readonly Func<List<string>> _generateItemCodes;

    [ObservableProperty] private List<string> _itemCodes = [];

    [ObservableProperty] private string _redsPath = string.Empty;
    [ObservableProperty] private string _yamlPath = string.Empty;

    [ObservableProperty] private bool _rememberValues;

    [ObservableProperty] private bool _isFinishEnabled;

    [ObservableProperty] private Dictionary<string, string> _yamlFiles = [];
    [ObservableProperty] private Dictionary<string, string> _redsFiles = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(YamlDropdownLabel))]
    private bool _useSelfUpdatingAtelierStore;

    [ObservableProperty] private string _atelierRecord;

    /// <summary>
    /// Label of the .yaml dropdown: we're either adding to a self-updating atelier store, or to a vendor's .yaml file.
    /// </summary>
    public string YamlDropdownLabel => UseSelfUpdatingAtelierStore ? "Add to .yaml file" : "Vendor's .yaml file";

    public AddItemsToStoreDialogViewModel(Cp77Project project, ISettingsManager settings, List<string> itemCodes,
        Func<List<string>> generateItemCodes, bool rememberValues, string prevYamlPath, string prevRedsPath, bool selfUpdating)
    {
        _settings = settings;
        _generateItemCodes = generateItemCodes;
        _atelierRecord = settings.ModderCustomAtelierRecord ?? string.Empty;

        RememberValues = rememberValues;
        UseSelfUpdatingAtelierStore = selfUpdating;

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

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AtelierRecord) when AtelierRecord.Length > 0:
                _settings.ModderCustomAtelierRecord = AtelierRecord;
                break;
            case nameof(ItemCodes):
            case nameof(YamlPath):
            case nameof(RedsPath):
                break;
        }

        Validate();
        base.OnPropertyChanged(e);
    }

    /// <summary>
    /// Adds the item codes from the mod's yaml files to the current ones, without duplicates.
    /// </summary>
    public void AddGeneratedItemCodes() => ItemCodes = ItemCodes.Union(_generateItemCodes()).ToList();

    // turns out that pasting into a syncfusion textbox doesn't trigger the update event -.-
    public void Validate() => IsFinishEnabled = CanSave();

    public bool CanSave()
    {
        if (ItemCodes.Count == 0)
        {
            return false;
        }

        if (UseSelfUpdatingAtelierStore)
        {
            return !string.IsNullOrWhiteSpace(AtelierRecord) && !string.IsNullOrEmpty(YamlPath);
        }

        return !(string.IsNullOrEmpty(YamlPath) && string.IsNullOrEmpty(RedsPath));
    }

    public string GetAtelierRecord()
    {
        if (!UseSelfUpdatingAtelierStore)
        {
            return string.Empty;
        }

        return AtelierRecord;
    }
}
