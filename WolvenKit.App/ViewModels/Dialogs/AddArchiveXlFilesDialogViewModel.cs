using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using WolvenKit.App.Helpers;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.App.Services;
using WolvenKit.Interfaces.Extensions;

namespace WolvenKit.App.ViewModels.Dialogs;

public partial class AddArchiveXlFilesDialogViewModel : DialogViewModel
{
    // form validation
    [ObservableProperty] private bool? _isFormValid;

    [ObservableProperty] private string? _itemName;
    [ObservableProperty] private EquipmentItemSlot? _slot;
    [ObservableProperty] private EquipmentItemSubSlot? _subSlot;
    [ObservableProperty] private EquipmentExSlot? _eqExSlot;

    [ObservableProperty] private GarmentSupportTags _garmentSupportTag;
    [ObservableProperty] private List<ArchiveXlHidingTags>? _hidingTags;
    [ObservableProperty] private List<string>? _existingFiles;

    [ObservableProperty] private bool? _isHideInFpp;
    [ObservableProperty] private bool? _isForceHair;
    [ObservableProperty] private bool? _isHeadItem;

    // enable/disable the subType and EquipmentEx slot dropdowns
    [ObservableProperty] private bool? _hasSlot;

    // for validation: disables/enables the button
    [ObservableProperty] private bool? _isValid;

    [ObservableProperty] private List<string>? _variants;
    [ObservableProperty] private bool _enableSecondaryVariants = false;
    [ObservableProperty] private List<string>? _secondaryVariants;
    [ObservableProperty] private bool _enableToggles = false;
    [ObservableProperty] private List<string>? _toggles;

    // select mesh files from project
    [ObservableProperty] private bool _isUseExistingMeshes = false;

    // collect variants from existing meshes
    [ObservableProperty] private bool _isCollectMeshAppearances = false;
    [ObservableProperty] private string? _primaryAppearanceMesh;
    [ObservableProperty] private string? _secondaryAppearanceMesh;

    // Dropdown selection options
    [ObservableProperty] private List<EquipmentItemSubSlot>? _equipmentItemSubSlots;
    [ObservableProperty] private List<EquipmentItemSlot>? _equipmentItemSlots;
    [ObservableProperty] private List<EquipmentExSlot>? _equipmentExSlots;

    [ObservableProperty] private List<GarmentSupportTags>? _garmentSupportTagsSource;
    [ObservableProperty] private List<ArchiveXlHidingTags>? _hidingTagsSource;
    [ObservableProperty] private List<string>? _existingFilesSource;

    private readonly Func<string, List<string>> _readAppearanceNames;

    /// <param name="currentProject">The project that gets the new item</param>
    /// <param name="readAppearanceNames">Returns the appearance names of a mesh in the project</param>
    public AddArchiveXlFilesDialogViewModel(Cp77Project currentProject,
        Func<string, List<string>> readAppearanceNames)
    {
        _readAppearanceNames = readAppearanceNames;

        // initialize dropdowns
        EquipmentItemSlots = [.. Enum.GetValues<EquipmentItemSlot>().Where(x => x != EquipmentItemSlot.None)];
        EquipmentExSlots = [.. Enum.GetValues<EquipmentExSlot>()];
        EquipmentItemSubSlots = [.. Enum.GetValues<EquipmentItemSubSlot>()];

        HidingTagsSource = [.. Enum.GetValues<ArchiveXlHidingTags>()];
        GarmentSupportTagsSource = [.. Enum.GetValues<GarmentSupportTags>()];


        Slot = EquipmentItemSlot.None;
        SubSlot = EquipmentItemSubSlot.None;
        EqExSlot = EquipmentExSlot.None;

        Variants = [];
        Toggles = [];

        HidingTags = [];
        GarmentSupportTag = GarmentSupportTags.None;

        ExistingFilesSource = currentProject.ModFiles.Where(f => f.HasFileExtension("mesh"))
            .ToList();

        IsHeadItem = false;
        IsHideInFpp = false;
        IsForceHair = false;

        IsValid = false;
        HasSlot = false;
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        IsFormValid = !string.IsNullOrEmpty(ItemName) && Slot != EquipmentItemSlot.None;
        base.OnPropertyChanged(e);
    }

    public ArchiveXlClothingItem CollectItemInfo()
    {
        var ret = new ArchiveXlClothingItem()
        {
            ItemName = ItemName ?? string.Empty,
            Slot = Slot ?? EquipmentItemSlot.Head,
            SubSlot = SubSlot ?? EquipmentItemSubSlot.None,
            EqExSlot = EqExSlot ?? EquipmentExSlot.None,
            HidingTags = HidingTags ?? [],
            GarmentSupportTag = GarmentSupportTag,
            Variants = Variants ?? [],
            Toggles = Toggles ?? [],
            SecondaryVariants = EnableSecondaryVariants ? SecondaryVariants ?? [] : [],
            TagsHideInFpp = IsHideInFpp ?? false,
            TagsForceHair = IsForceHair ?? false,
            MeshesFromProject = IsUseExistingMeshes ? ExistingFiles ?? [] : [],
            PrimaryAppearanceMesh = IsCollectMeshAppearances ? PrimaryAppearanceMesh : string.Empty,
            SecondaryAppearanceMesh = IsCollectMeshAppearances && EnableSecondaryVariants
                ? SecondaryAppearanceMesh
                : string.Empty,
        };

        if (ret.Variants.Count == 0 && string.IsNullOrEmpty(ret.PrimaryAppearanceMesh))
        {
            ret.Variants.Add("default");
        }

        return ret;
    }

    /// <summary>
    /// Uses the appearances of the mesh as the item's variants
    /// </summary>
    public void SelectPrimaryMesh(string meshPath)
    {
        PrimaryAppearanceMesh = meshPath;
        Variants = _readAppearanceNames(meshPath);
    }

    /// <inheritdoc cref="SelectPrimaryMesh"/>
    public void SelectSecondaryMesh(string meshPath)
    {
        SecondaryAppearanceMesh = meshPath;
        SecondaryVariants = _readAppearanceNames(meshPath);
    }

    public void SetItemSlot(EquipmentItemSlot slot)
    {
        Slot = slot;
        HasSlot = slot != EquipmentItemSlot.None;
        IsHeadItem = slot == EquipmentItemSlot.Head;

        if (HasSlot == true)
        {
            EquipmentItemSubSlots = EquipmentItemData.EquipmentSlotsAndSubtypes[slot];
            return;
        }

        SubSlot = EquipmentItemSubSlot.None;
        EqExSlot = EquipmentExSlot.None;
        IsValid = false;
    }
}
