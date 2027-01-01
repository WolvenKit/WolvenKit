using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.App.Services;
using WolvenKit.Common.Services;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Dialogs;

public static class ArchiveXlWeaponData
{
    public static readonly Dictionary<string, string> MeleeTypes = new(StringComparer.Ordinal)
    {
        ["Axe"] = "ItemType.Wea_Axe",
        ["Chainsword"] = "ItemType.Wea_Chainsword",
        ["Fists"] = "ItemType.Wea_Fists",
        ["Hammer"] = "ItemType.Wea_Hammer",
        ["Katana"] = "ItemType.Wea_Katana",
        ["Knife"] = "ItemType.Wea_Knife",
        ["Long Blade"] = "ItemType.Wea_LongBlade",
        ["Machete"] = "ItemType.Wea_Machete",
        ["One-Handed Club"] = "ItemType.Wea_OneHandedClub",
        ["Short Blade"] = "ItemType.Wea_ShortBlade",
        ["Sword"] = "ItemType.Wea_Sword",
        ["Two-Handed Club"] = "ItemType.Wea_TwoHandedClub"
    };

    public static readonly Dictionary<string, string> GunTypes = new(StringComparer.Ordinal)
    {
        ["Grenade Launcher"] = "ItemType.Wea_GrenadeLauncher",
        ["Handgun"] = "ItemType.Wea_Handgun",
        ["Heavy Machine Gun"] = "ItemType.Wea_HeavyMachineGun",
        ["Light Machine Gun"] = "ItemType.Wea_LightMachineGun",
        ["Precision Rifle"] = "ItemType.Wea_PrecisionRifle",
        ["Revolver"] = "ItemType.Wea_Revolver",
        ["Rifle"] = "ItemType.Wea_Rifle",
        ["Shotgun"] = "ItemType.Wea_Shotgun",
        ["Shotgun Dual"] = "ItemType.Wea_ShotgunDual",
        ["Sniper Rifle"] = "ItemType.Wea_SniperRifle",
        ["Submachine Gun"] = "ItemType.Wea_SubmachineGun"
    };

    public static readonly Dictionary<string, List<string>> IconicMods = new()
    {
        ["ItemType.Wea_AssaultRifle"] =
        [
            "AjaxMoronWeaponMod",
            "BorisWardenWeaponMod",
            "BrickSataraWeaponMod",
            "PanamWeaponMod",
            "RasetsuWeaponMod",
            "RoyceWeaponMod",
            "TinyMikeWeaponMod"
        ],
        ["ItemType.Wea_Axe"] =
        [
            "BorgMacheteAirDropWeaponMod",
            "BuryaHammerWeaponMod",
            "DefenderKurtWeaponMod",
            "HitmanNovaWeaponMod"
        ],
        ["ItemType.Wea_Blade"] =
        [
            "ButchersKnifeWeaponMod",
            "CocktailStickWeaponMod",
            "CyberspadeWeaponMod",
            "FingersCaneWeaponMod",
            "IconicNeurotoxinKnifeWeaponMod",
            "IconicPunkKnifeWeaponMod",
            "KnifeKurtWeaponMod",
            "ScorpionKnifeWeaponMod"
        ],
        ["ItemType.Wea_BluntClub"] =
        [
            "BunkerCrowbarWeaponMod",
            "DennysBatWeaponMod",
            "DildoSexShopWeaponMod",
            "DildoWeaponMod",
            "GoldenKnuckleDustersWeaponMod",
            "Hammer_Sasquatch_Mod",
            "MalinaBatWeaponMod",
            "TinkerBellWeaponMod",
            "VBAxeWeaponMod"
        ],
        ["ItemType.Wea_GrenadeLauncher"] =
        [
            "PozharAirDropWeaponMod",
            "PrototypeHerculesWeaponMod"
        ],
        ["ItemType.Wea_Handgun"] =
        [
            "DexLibertyWeaponMod",
            "JackieNueWeaponMod",
            "KenshinSpyWeaponMod",
            "KerryWeaponMod",
            "MaikoNueWeaponMod",
            "NueBreeWeaponMod",
            "OvertureDanteWeaponMod",
            "OvertureDodgerWeaponMod",
            "PadreLibertyWeaponMod",
            "RiverWeaponMod",
            "RogueLibertyWeaponMod",
            "Silverhand3516WeaponMod",
            "YorinobuLibertyWeaponMod"
        ],
        ["ItemType.Wea_Katana"] =
        [
            "E3KatanaWeaponMod",
            "GogKatanaWeaponMod",
            "HiromiKatanaWeaponMod",
            "SaburoKatanaWeaponMod",
            "SurgeonKatanaWeaponMod",
            "TakemuraKatanaWeaponMod",
            "WakakoKatanaWeaponMod"
        ],
        ["ItemType.Wea_LMG"] =
        [
            "PulsarBuzzsawWeaponMod",
            "SaratogaMaelstromWeaponMod",
            "UmbraBebeWeaponMod"
        ],
        ["ItemType.Wea_Minigun"] =
        [
            "BuryaAirDropWeaponMod",
            "GradAirDropWeaponMod",
            "GradScavWeaponMod",
            "KingBuryaWeaponMod",
            "MetelAirDropWeaponMod",
            "MetelKurtWeaponMod",
            "ZhuoEightStarWeaponMod"
        ],
        ["ItemType.Wea_PrecisionRifle"] =
        [
            "BuckWeaponMod",
            "QuasarBaronWeaponMod",
            "RaffenSaratogaWeaponMod",
            "SenkohPrototypeWeaponMod",
            "TacticianHeadsmanWeaponMod"
        ],
        ["ItemType.Wea_Revolver"] =
        [
            "DianYinglongWeaponMod",
            "DoomDoomWeaponMod",
            "KappaGeorgeWeaponMod",
            "TacticianDinoWeaponMod",
            "TesteraNicolasWeaponMod"
        ],
        ["ItemType.Wea_Shotgun"] =
        [
            "BatonMurphyWeaponMod",
            "CassidyWeaponMod",
            "FrankWeaponMod",
            "GwentTiconWeaponMod",
            "NashWeaponMod",
            "RogueMasamuneWeaponMod",
            "RookWeaponMod",
            "SuzieWeaponMod",
            "WilsonWeaponMod"
        ],
        ["ItemType.Wea_SmartGun"] =
        [
            "Borg4aHauntedGunWeaponMod",
            "ChaoVooDooWeaponMod",
            "CopperheadGenesisWeaponMod",
            "EdgerunnersCarnageWeaponMod",
            "MoxCarnageWeaponMod",
            "PowerOfThePackMod",
            "PrototypeShingenWeaponMod",
            "UnityAgentWeaponMod",
            "UnityAngelicaWeaponMod"
        ],
        ["ItemType.Wea_SniperRifle"] =
        [
            "IglaSovereignWeaponMod",
            "KyubiMyersWeaponMod",
            "NekomataBreakthroughWeaponMod",
            "OspreyPrototypeWeaponMod",
            "ReedTiconWeaponMod",
            "SidewinderDividedWeaponMod",
            "SihilSwordWeaponMod",
            "YukimuraKijiWeaponMod"
        ],
        ["ItemType.Wea_Sword"] =
        [
            "SaburoTantoWeaponMod",
            "WitcherSwordWeaponMod"
        ]
    };
}

public partial class AddArchiveXlWeaponDialogViewModel : DialogViewModel
{
    private const string s_defaultAppearance = "default";

    private bool _presetsLoaded;
    private bool _presetLoadInProgress;
    [ObservableProperty] private bool _isMelee;
    [ObservableProperty] private List<KeyValuePair<string, string>> _weaponTypes = [];
    [ObservableProperty] private string? _weaponType;
    [ObservableProperty] private List<string> _weaponBases = [];
    [ObservableProperty] private List<string> _iconicMods = [];
    [ObservableProperty] private Dictionary<string, string> _allPresets = [];
    [ObservableProperty] private string? _iconicMod;
    [ObservableProperty] private string? _weaponBase;
    [ObservableProperty] private string _weaponName = string.Empty;
    [ObservableProperty] private string _weaponDescription = string.Empty;
    [ObservableProperty] private string _appearances = s_defaultAppearance;
    [ObservableProperty] private bool _isLoadingPresets = true;
    [ObservableProperty] private string? _presetLoadError;

    public bool CanSelectWeaponType => WeaponTypes.Count > 0;
    public bool HasWeaponType => !string.IsNullOrEmpty(WeaponType);

    public bool CanSelectWeaponBase => HasWeaponType && _presetsLoaded && !IsLoadingPresets &&
                                       PresetLoadError is null && WeaponBases.Count > 0;

    public bool CanSelectIconicMod => CanSelectWeaponBase && IconicMods.Count > 0;
    public bool HasPresetLoadError => PresetLoadError is not null;

    public bool IsFormValid => IsWeaponNameValid && AreAppearancesValid && CanSelectWeaponBase &&
                               WeaponBase is not null && WeaponBases.Contains(WeaponBase);

    public bool IsWeaponNameValid => ArchiveXlItemService.IsValidItemName(WeaponName);

    public bool AreAppearancesValid => ArchiveXLWeaponData.AreAppearancesValid(GetAppearances());

    /// <summary>
    /// An empty field counts as the default appearance, so the form stays valid while the field has focus.
    /// </summary>
    private List<string> GetAppearances() => string.IsNullOrWhiteSpace(Appearances)
        ? [s_defaultAppearance]
        : Appearances.Split(',').Select(s => s.Trim()).ToList();

    public void ClearDefaultAppearance()
    {
        if (Appearances.Trim() == s_defaultAppearance)
        {
            Appearances = string.Empty;
        }
    }

    public void RestoreDefaultAppearance()
    {
        if (string.IsNullOrWhiteSpace(Appearances))
        {
            Appearances = s_defaultAppearance;
        }
    }

    public ArchiveXLWeaponData CollectItemInfo()
    {
        if (!IsFormValid || WeaponBase is null)
        {
            throw new InvalidOperationException("Select a weapon base and enter a valid weapon name and appearance list.");
        }

        return new ArchiveXLWeaponData
        {
            ItemName = WeaponName,
            WeaponDescription = WeaponDescription,
            WeaponBase = WeaponBase,
            IsMelee = IsMelee,
            IconicMod = IconicMod,
            Appearances = GetAppearances()
        };
    }


    public AddArchiveXlWeaponDialogViewModel(Cp77Project currentProject, ITweakDBService tweakDbService) =>
        UpdateWeaponTypes();


    private static async Task<Dictionary<string, string>> LoadPresets() =>
        await Task.Run(() => CollectPresets(TweakDBService.GetRecords()));

    private static Dictionary<string, string> CollectPresets(IEnumerable<TweakDBID> records)
    {
        var presets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            var name = record.GetResolvedText();
            if (name is null || !name.StartsWith("Items.Preset_", StringComparison.Ordinal) ||
                ArchiveXlItemService.UnsupportedWeaponBases.Contains(name))
            {
                continue;
            }

            if (TweakDBService.GetFlat((TweakDBID)(name + ".itemType")) is TweakDBID itemType
                && itemType.GetResolvedText() is { } typeName
                && typeName.StartsWith("ItemType.Wea_", StringComparison.Ordinal))
            {
                presets.Add(name, typeName);
            }
        }

        return presets;
    }

    partial void OnIsMeleeChanged(bool value) => UpdateWeaponTypes();

    partial void OnWeaponTypeChanged(string? value)
    {
        IconicMod = null;
        WeaponBase = null;
        UpdateWeaponBases();
        SetIconicMods();
    }

    partial void OnWeaponBaseChanged(string? value) => OnPropertyChanged(nameof(IsFormValid));

    partial void OnWeaponTypesChanged(List<KeyValuePair<string, string>> value) =>
        OnPropertyChanged(nameof(CanSelectWeaponType));

    partial void OnIconicModsChanged(List<string> value) => OnPropertyChanged(nameof(CanSelectIconicMod));

    partial void OnWeaponBasesChanged(List<string> value)
    {
        OnPropertyChanged(nameof(CanSelectWeaponBase));
        OnPropertyChanged(nameof(CanSelectIconicMod));
        OnPropertyChanged(nameof(IsFormValid));
    }

    partial void OnAllPresetsChanged(Dictionary<string, string> value)
    {
        _presetsLoaded = true;
        UpdateWeaponBases();
    }

    [RelayCommand]
    private async Task LoadAllPresets()
    {
        if (_presetsLoaded || _presetLoadInProgress)
        {
            return;
        }

        _presetLoadInProgress = true;
        PresetLoadError = null;
        IsLoadingPresets = true;
        try
        {
            AllPresets = await LoadPresets();
        }
        catch (Exception ex)
        {
            PresetLoadError = $"Failed to load weapon bases: {ex.Message}";
        }
        finally
        {
            _presetLoadInProgress = false;
            IsLoadingPresets = false;
        }
    }

    private void UpdateWeaponBases()
    {
        WeaponBases = string.IsNullOrEmpty(WeaponType)
            ? []
            : AllPresets.Where(p => p.Value == WeaponType).Select(p => p.Key)
                .OrderBy(name => name, StringComparer.Ordinal).ToList();
        OnPropertyChanged(nameof(HasWeaponType));
        OnPropertyChanged(nameof(CanSelectWeaponBase));
        OnPropertyChanged(nameof(CanSelectIconicMod));
        OnPropertyChanged(nameof(IsFormValid));
    }

    private void SetIconicMods()
    {
        IconicMods = [];
        if (WeaponType is null || !ArchiveXlWeaponData.IconicMods.TryGetValue(WeaponType, out var iconicMods))
        {
            return;
        }

        IconicMods = iconicMods;
    }

    partial void OnIsLoadingPresetsChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSelectWeaponBase));
        OnPropertyChanged(nameof(CanSelectIconicMod));
        OnPropertyChanged(nameof(IsFormValid));
    }

    partial void OnPresetLoadErrorChanged(string? value)
    {
        OnPropertyChanged(nameof(HasPresetLoadError));
        OnPropertyChanged(nameof(CanSelectWeaponBase));
        OnPropertyChanged(nameof(CanSelectIconicMod));
        OnPropertyChanged(nameof(IsFormValid));
    }

    partial void OnWeaponNameChanged(string value)
    {
        OnPropertyChanged(nameof(IsWeaponNameValid));
        OnPropertyChanged(nameof(IsFormValid));
    }

    partial void OnAppearancesChanged(string value)
    {
        OnPropertyChanged(nameof(AreAppearancesValid));
        OnPropertyChanged(nameof(IsFormValid));
    }

    private void UpdateWeaponTypes()
    {
        WeaponType = null;
        WeaponTypes = (IsMelee ? ArchiveXlWeaponData.MeleeTypes : ArchiveXlWeaponData.GunTypes)
            .Select(k => new KeyValuePair<string, string>(k.Key, k.Value)).ToList();
    }
}
