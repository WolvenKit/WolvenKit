using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WolvenKit.App.ViewModels.Dialogs;
using Xunit;

namespace WolvenKit.IntegrationTests.App.ViewModels;

public class AddArchiveXlWeaponDialogViewModelTests
{
    private static AddArchiveXlWeaponDialogViewModel CreateModel() => new(null!, null!)
    {
        AllPresets = new Dictionary<string, string>
        {
            ["Items.Preset_Katana_Default"] = "ItemType.Wea_Katana",
            ["Items.Preset_Overture_Default"] = "ItemType.Wea_Revolver",
            ["Items.Preset_Another_Default"] = "ItemType.Wea_Revolver"
        },
        IsLoadingPresets = false
    };

    [Fact]
    public void SelectionWhileLoadingUsesLatestType()
    {
        var model = new AddArchiveXlWeaponDialogViewModel(null!, null!);
        Assert.True(model.IsLoadingPresets);
        model.WeaponType = "ItemType.Wea_Revolver";
        Assert.False(model.CanSelectWeaponBase);
        model.WeaponType = "ItemType.Wea_Katana";
        model.AllPresets = new Dictionary<string, string>
        {
            ["Items.Preset_Overture_Default"] = "ItemType.Wea_Revolver",
            ["Items.Preset_Katana_Default"] = "ItemType.Wea_Katana"
        };
        Assert.False(model.CanSelectWeaponBase);
        model.IsLoadingPresets = false;
        Assert.False(model.IsLoadingPresets);
        Assert.True(model.CanSelectWeaponBase);
        Assert.Equal(["Items.Preset_Katana_Default"], model.WeaponBases);
        model.WeaponType = "ItemType.Wea_Revolver";
        Assert.Equal(["Items.Preset_Overture_Default"], model.WeaponBases);
    }

    [Fact]
    public async Task EmptyPresetListIsStillLoaded()
    {
        var model = new AddArchiveXlWeaponDialogViewModel(null!, null!);
        model.WeaponType = "ItemType.Wea_Revolver";
        model.AllPresets = [];
        Assert.False(model.CanSelectWeaponBase);
        model.IsLoadingPresets = false;
        Assert.False(model.CanSelectWeaponBase);
        Assert.Empty(model.WeaponBases);
        var presets = model.AllPresets;
        await model.LoadAllPresetsCommand.ExecuteAsync(null);
        Assert.Same(presets, model.AllPresets);
    }

    [Fact]
    public void CategoryAndTypeChangesFilterChoicesAndClearSelections()
    {
        var model = CreateModel();
        Assert.Contains(model.WeaponTypes, item =>
            item.Key == "Revolver" && item.Value == "ItemType.Wea_Revolver");
        Assert.False(model.HasWeaponType);

        model.WeaponType = "ItemType.Wea_Revolver";
        Assert.Equal(["Items.Preset_Another_Default", "Items.Preset_Overture_Default"], model.WeaponBases);
        model.WeaponBase = "Items.Preset_Overture_Default";
        model.IsMelee = true;

        Assert.Contains(model.WeaponTypes, item =>
            item.Key == "Katana" && item.Value == "ItemType.Wea_Katana");
        Assert.Contains(model.WeaponTypes, item =>
            item.Key == "Sword" && item.Value == "ItemType.Wea_Sword");
        Assert.Null(model.WeaponType);
        Assert.Null(model.WeaponBase);
        Assert.Empty(model.WeaponBases);
        Assert.False(model.HasWeaponType);

        model.WeaponType = "ItemType.Wea_Katana";
        Assert.Equal(["Items.Preset_Katana_Default"], model.WeaponBases);
        Assert.True(model.HasWeaponType);
        model.WeaponBase = "Items.Preset_Katana_Default";
        model.WeaponType = "ItemType.Wea_Sword";
        Assert.Null(model.WeaponBase);
        Assert.Empty(model.WeaponBases);
        Assert.False(model.CanSelectWeaponBase);
        Assert.False(model.CanSelectIconicMod);
    }

    [Fact]
    public void DropdownAvailabilityTracksChoicesAndLoading()
    {
        var model = CreateModel();
        Assert.True(model.CanSelectWeaponType);
        model.WeaponTypes = [];
        Assert.False(model.CanSelectWeaponType);
        model.IsMelee = true;
        Assert.True(model.CanSelectWeaponType);

        model.WeaponType = "ItemType.Wea_Katana";
        Assert.True(model.CanSelectWeaponBase);
        Assert.True(model.CanSelectIconicMod);
        model.IconicMods = [];
        Assert.False(model.CanSelectIconicMod);
        model.WeaponType = "ItemType.Wea_Revolver";
        Assert.True(model.CanSelectIconicMod);
        model.IsLoadingPresets = true;
        Assert.False(model.CanSelectWeaponBase);
        Assert.False(model.CanSelectIconicMod);
        model.IsLoadingPresets = false;
        model.PresetLoadError = "Load failed";
        Assert.False(model.CanSelectWeaponBase);
        Assert.False(model.CanSelectIconicMod);
        model.PresetLoadError = null;
        Assert.True(model.CanSelectWeaponBase);
        Assert.True(model.CanSelectIconicMod);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("My Weapon 42", true)]
    [InlineData("Épée 2", true)]
    [InlineData("Weapon_Name", true)]
    [InlineData("Weapon-Name", true)]
    [InlineData("Weapon\nName", false)]
    [InlineData("Weapon!", false)]
    public void NameAllowsOnlyLettersNumbersSpacesUnderscoresAndHyphens(string name, bool expected)
    {
        var model = CreateModel();
        model.WeaponName = name;
        Assert.Equal(expected, model.IsWeaponNameValid);
    }

    [Fact]
    public void CollectItemInfoRequiresValidFormAndCopiesWeaponFields()
    {
        var model = CreateModel();
        Assert.Throws<InvalidOperationException>(() => model.CollectItemInfo());
        model.WeaponType = "ItemType.Wea_Revolver";
        model.WeaponBase = "Items.Preset_Overture_Default";
        model.WeaponName = "Test Weapon";
        model.WeaponDescription = "Custom description";
        model.IconicMod = "DoomDoomWeaponMod";
        Assert.Equal("default", model.Appearances);
        model.Appearances = "default, red, blue_2";

        var item = model.CollectItemInfo();
        Assert.Equal(model.WeaponBase, item.WeaponBase);
        Assert.Equal(model.WeaponName, item.ItemName);
        Assert.Equal(model.WeaponDescription, item.WeaponDescription);
        Assert.Equal(model.IconicMod, item.IconicMod);
        Assert.Equal(["default", "red", "blue_2"], item.Appearances);
        Assert.False(item.IsMelee);
        model.IsMelee = true;
        model.WeaponType = "ItemType.Wea_Katana";
        model.WeaponBase = "Items.Preset_Katana_Default";
        Assert.True(model.CollectItemInfo().IsMelee);
    }

    [Theory]
    [InlineData("default", true)]
    [InlineData("red, blue_2", true)]
    [InlineData("", true)]
    [InlineData("default,", false)]
    [InlineData("default, default", false)]
    [InlineData("Default", false)]
    [InlineData("red-blue", false)]
    public void AppearanceListRequiresUniqueLowercaseNames(string appearances, bool valid)
    {
        var model = CreateModel();
        model.WeaponType = "ItemType.Wea_Revolver";
        model.WeaponBase = "Items.Preset_Overture_Default";
        model.WeaponName = "Test Weapon";
        model.Appearances = appearances;
        Assert.Equal(valid, model.AreAppearancesValid);
        Assert.Equal(valid, model.IsFormValid);
    }

    [Fact]
    public void DefaultAppearanceIsClearedAndRestored()
    {
        var model = CreateModel();
        model.WeaponType = "ItemType.Wea_Revolver";
        model.WeaponBase = "Items.Preset_Overture_Default";
        model.WeaponName = "Test Weapon";

        model.ClearDefaultAppearance();
        Assert.Equal("", model.Appearances);
        Assert.Equal(["default"], model.CollectItemInfo().Appearances);
        model.RestoreDefaultAppearance();
        Assert.Equal("default", model.Appearances);

        model.Appearances = "red, blue";
        model.ClearDefaultAppearance();
        model.RestoreDefaultAppearance();
        Assert.Equal("red, blue", model.Appearances);
    }
}
