using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using WolvenKit.App.Models;
using WolvenKit.Common;
using WolvenKit.Common.Services;
using WolvenKit.RED4.Archive.Buffer;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>A part that can go into a weapon's slot: its item record and its .app.</summary>
public sealed record WeaponPartOption(string Label, string Item, string AppPath)
{
    public override string ToString() => Label;
}

/// <summary>A slot of a weapon (Receiver, Barrel, Magazine, Scope...): shown or not, and which part.</summary>
public sealed partial class WeaponSlot : ObservableObject
{
    public WeaponSlot(string name, IReadOnlyList<WeaponPartOption> options, WeaponPartOption? selected, bool isEnabled)
    {
        Name = name;
        Options = options;
        _selectedOption = selected ?? options.FirstOrDefault();
        _isEnabled = isEnabled;
    }

    public string Name { get; }

    public IReadOnlyList<WeaponPartOption> Options { get; }

    [ObservableProperty] private WeaponPartOption? _selectedOption;

    [ObservableProperty] private bool _isEnabled;
}

/// <summary>
/// A weapon record (Items.Preset_...) whose entity is the one in the preview, with its slots and its look: the
/// record's appearanceName, and its visualTags (Neon, Pimp...) for a look named after one of them.
/// </summary>
public sealed record WeaponPreset(string Record, IReadOnlyList<(string Slot, string? Default, IReadOnlyList<WeaponPartOption> Options)> Slots,
    string? Look = null, IReadOnlyList<string>? Tags = null)
{
    public override string ToString() => Record;
}

/// <summary>
/// A weapon put together in the entity preview. A weapon's .ent (w_smg__midnight_borg__base1.ent) has no appearances of
/// its own, and no file refers to it or to the weapon's .app: the factories do, at run time. The game adds a part (.app,
/// from parts_appearances.csv) for each slot of the weapon record (Items.Preset_Borg4a_Default:
/// slotPartListPreset, slotPartList), found by the part item's appearanceResourceName in the factories. The parts'
/// rigs plug into each other's slots (mag_plug on mag_slot). The weapon section lists the records that use the
/// entity, and per slot a part and whether it is shown; the appearances are the parts' shared looks (default,
/// military1, neon1...).
/// </summary>
public partial class RDTMeshViewModel
{
    private const string FactoriesList = @"base\gameplay\factories\factories.csv";

    /// <summary>Factory names to their .ent / .app (every factory .csv of the game).</summary>
    private static Dictionary<string, string>? s_factoryPaths;

    /// <summary>Weapon records (with slotPartListPreset) by their appearanceResourceName.</summary>
    private static Dictionary<string, List<string>>? s_weaponsByResource;

    /// <summary>Slots shown first, in this order; the others after them.</summary>
    private static readonly string[] s_slotOrder = ["Receiver", "Barrel", "Magazine", "MagazineEmpty", "Scope", "Muzzle"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWeaponPresets))]
    private IReadOnlyList<WeaponPreset> _weaponPresets = [];

    public bool HasWeaponPresets => WeaponPresets.Count > 0;

    [ObservableProperty] private WeaponPreset? _selectedWeaponPreset;

    [ObservableProperty] private ObservableCollection<WeaponSlot> _weaponSlots = [];

    /// <summary>What the weapon section is doing or why it is empty; null when the parts are listed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWeaponStatus))]
    private string? _weaponStatus;

    public bool HasWeaponStatus => WeaponStatus != null;

    [ObservableProperty] private bool _isWeaponSectionExpanded = true;

    /// <summary>The preview is of a weapon's entity: weapon records were found for it (else no weapon section).</summary>
    [ObservableProperty] private bool _isWeapon;

    private bool _fillingWeaponSlots;
    private bool _weaponLookedFor;

    partial void OnSelectedWeaponPresetChanged(WeaponPreset? value)
    {
        FillWeaponSlots(value);
        RebuildWeapon(value);
    }

    /// <summary>A weapon's entity: no appearances, in a weapons folder. Its parts are looked for in the background.</summary>
    private void LookForWeaponParts()
    {
        if (_weaponLookedFor || _data is not entEntityTemplate { Appearances.Count: 0 })
        {
            return;
        }

        var path = GetDocumentDepotPath();
        if (string.IsNullOrEmpty(path) ||
            !(path.StartsWith(@"base\weapons\", StringComparison.OrdinalIgnoreCase) ||
              path.StartsWith(@"ep1\weapons\", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _weaponLookedFor = true;
        _ = LookForWeaponPartsAsync(path);
    }

    private async Task LookForWeaponPartsAsync(string entityPath)
    {
        List<WeaponPreset> presets;
        try
        {
            presets = await Task.Run(() => WeaponPresetsOf(entityPath));
        }
        catch (Exception ex)
        {
            _loggerService.Error(ex);
            return;
        }

        // not a weapon (or the TweakDB not loaded yet): no weapon section
        if (presets.Count == 0)
        {
            if (s_weaponsByResource == null)
            {
                _loggerService.Info("Entity preview: the TweakDB is not loaded yet, so the weapon's parts can't be shown; reopen the preview once it is");
            }

            return;
        }

        WeaponStatus = null;
        WeaponPresets = presets;
        IsWeapon = true;
        // the record named after the weapon's default look first (Preset_..._Default)
        SelectedWeaponPreset = presets.FirstOrDefault(p => p.Record.EndsWith("_Default", StringComparison.OrdinalIgnoreCase)) ??
                               presets[0];
    }

    /// <summary>The slots of a record: its parts (shown) and the ones that could go there (hidden), MagazineEmpty hidden.</summary>
    private void FillWeaponSlots(WeaponPreset? preset)
    {
        _fillingWeaponSlots = true;
        try
        {
            foreach (var slot in WeaponSlots)
            {
                slot.PropertyChanged -= OnWeaponSlotChanged;
            }

            var slots = new ObservableCollection<WeaponSlot>();
            foreach (var (name, defaultItem, options) in preset?.Slots ?? [])
            {
                var selected = options.FirstOrDefault(o => o.Item == defaultItem);
                // the empty magazine is the one in the hand during a reload: not on the weapon
                var shown = selected != null && !name.Equals("MagazineEmpty", StringComparison.OrdinalIgnoreCase);
                var slot = new WeaponSlot(name, options, selected, shown);
                slot.PropertyChanged += OnWeaponSlotChanged;
                slots.Add(slot);
            }

            WeaponSlots = slots;
        }
        finally
        {
            _fillingWeaponSlots = false;
        }
    }

    private void OnWeaponSlotChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_fillingWeaponSlots && e.PropertyName is nameof(WeaponSlot.IsEnabled) or nameof(WeaponSlot.SelectedOption))
        {
            RebuildWeapon();
        }
    }

    /// <summary>
    /// Builds the weapon again from the slots, keeping the look (appearance) shown; with a record, showing the
    /// record's look instead, as the game does (Preset_Borg4a_Neon: the parts' neon look).
    /// </summary>
    private void RebuildWeapon(WeaponPreset? preset = null)
    {
        if (_data is not entEntityTemplate || !IsRendered)
        {
            return;
        }

        var look = SelectedAppearance?.Name;
        Appearances = new();
        Rigs.Clear();
        _slotSets.Clear();
        _rigRestPoses.Clear();
        IsRendered = false;
        RenderEntitySolo();
        // a new list: the same one raised again does not refresh the Appearance box (it kept only the first look)
        Appearances = [.. Appearances];

        if (preset != null)
        {
            if (LookOf(preset) is { } recordLook)
            {
                SelectedAppearance = recordLook;
                return;
            }

            if (preset.Look is { Length: > 0 } wanted && !wanted.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                _loggerService.Info($"Entity preview: the parts of {preset.Record} have no look {wanted}, so it shows {SelectedAppearance?.Name}");
            }

            look = null;
        }

        if (look != null && Appearances.FirstOrDefault(a => a.Name == look) is { } same)
        {
            SelectedAppearance = same;
        }
    }

    /// <summary>
    /// The look of a record among the weapon's appearances: its appearanceName (exactly, else a look that starts with
    /// it: neon -> neon1), else a look named after one of its visualTags; null for the default look.
    /// </summary>
    private Appearance? LookOf(WeaponPreset preset)
    {
        foreach (var name in new[] { preset.Look }.Concat(preset.Tags ?? []))
        {
            if (name is not { Length: > 0 } || name.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (Appearances.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) is { } exact)
            {
                return exact;
            }

            if (Appearances.FirstOrDefault(a => a.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)) is { } prefixed)
            {
                return prefixed;
            }
        }

        return null;
    }

    /// <summary>
    /// The weapon's appearances: one per look the shown parts have (default first), each with the .ent's own
    /// components and every shown part's components of that look (its "default" where it has no such look).
    /// </summary>
    private void RenderWeapon(RedPackage entityPackage, Dictionary<string, entIPlacedComponent> entityPlaced)
    {
        var parts = WeaponSlots
            .Where(s => s.IsEnabled && s.SelectedOption != null)
            .Select(s => GetProjectOrDepotFile((ResourcePath)s.SelectedOption!.AppPath)?.RootChunk as appearanceAppearanceResource)
            .OfType<appearanceAppearanceResource>()
            .Select(app => app.Appearances
                .Select(h => h.GetValue())
                .OfType<appearanceAppearanceDefinition>()
                .GroupBy(d => (d.Name.GetResolvedText() ?? "").Split('&')[0], StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase))
            .Where(defs => defs.Count > 0)
            .ToList();

        var looks = parts.SelectMany(defs => defs.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (looks.Remove("default") || looks.Count == 0)
        {
            looks.Insert(0, "default");
        }

        foreach (var look in looks)
        {
            var models = LoadMeshes(entityPackage.Chunks);
            var placed = new Dictionary<string, entIPlacedComponent>(entityPlaced);
            foreach (var defs in parts)
            {
                if (!defs.TryGetValue(look, out var def) && !defs.TryGetValue("default", out def))
                {
                    def = defs.Values.First();
                }

                var partModels = new List<LoadableModel>();
                if (def.CompiledData?.Data is RedPackage partPackage)
                {
                    CollectRigsAndSlots(partPackage.Chunks);
                    foreach (var (placedName, component) in CollectPlacedComponents(partPackage.Chunks))
                    {
                        placed[placedName] = component;
                    }

                    partModels.AddRange(LoadMeshes(partPackage.Chunks));
                }

                partModels.AddRange(LoadPartsValues(def));
                LoadPartsOverrides(def, partModels);
                models.AddRange(partModels);
            }

            if (models.Count == 0)
            {
                continue;
            }

            ResolvePlacedParents(models, placed);
            var appearance = BuildEntityAppearance(look, ResourcePath.Empty, models);
            appearance.ModelGroup.AddRange(AddMeshesToRiggedGroups(appearance));
            Appearances.Add(appearance);
        }

        if (Appearances.Count > 0)
        {
            SelectedAppearance = Appearances[0];
        }
    }

    // ---- the records -------------------------------------------------------------------------

    /// <summary>
    /// The weapon records of this entity, with their slots and parts. A record names no entity of its own
    /// (entityName "weapon_root"); its appearanceResourceName leads, through weapons_appearances.csv, to the weapon's
    /// whole .app (Preset_Borg4a_Default -> ep1\weapons\firearms\smg\midnight_borg\w_smg__midnight_borg.app), which lies
    /// next to the entity. So: the records whose resource is the entity or lies in its folder.
    /// </summary>
    private List<WeaponPreset> WeaponPresetsOf(string entityPath)
    {
        var factories = FactoryPaths();
        var weapons = WeaponsByResource();
        var folder = System.IO.Path.GetDirectoryName(entityPath) ?? "";
        var records = factories
            .Where(f => f.Value.Equals(entityPath, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(System.IO.Path.GetDirectoryName(f.Value), folder, StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => weapons.GetValueOrDefault(f.Key) ?? [])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(r => r, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var presets = new List<WeaponPreset>();
        foreach (var record in records)
        {
            // slot -> (the part it has, the parts that could go there)
            var slots = new Dictionary<string, (string? Default, List<string> Items)>(StringComparer.OrdinalIgnoreCase);
            void Add(string? slotRecord, string? defaultItem, IEnumerable<string> items)
            {
                if (slotRecord is not { Length: > 0 })
                {
                    return;
                }

                var slot = slotRecord[(slotRecord.LastIndexOf('.') + 1)..];
                if (!slots.TryGetValue(slot, out var entry))
                {
                    entry = (null, new List<string>());
                }

                entry.Default ??= defaultItem;
                entry.Items.AddRange(items);
                if (defaultItem != null)
                {
                    entry.Items.Insert(0, defaultItem);
                }

                slots[slot] = entry;
            }

            foreach (var presetSlot in TdbList(Flat($"{record}.slotPartListPreset")))
            {
                Add(TdbName(Flat($"{presetSlot}.slot")),
                    TdbName(Flat($"{presetSlot}.itemPartPreset")),
                    TdbList(Flat($"{presetSlot}.itemPartList")).Select(e => TdbName(Flat($"{e}.item"))).OfType<string>());
            }

            foreach (var listSlot in TdbList(Flat($"{record}.slotPartList")))
            {
                Add(TdbName(Flat($"{listSlot}.slot")),
                    null,
                    TdbList(Flat($"{listSlot}.itemPartList")).Select(e => TdbName(Flat($"{e}.item"))).OfType<string>());
            }

            var weaponSlots = new List<(string Slot, string? Default, IReadOnlyList<WeaponPartOption> Options)>();
            foreach (var (slot, (defaultItem, items)) in slots)
            {
                // only parts that are seen: an item with a look (.app) in the factories; not mods
                var options = items
                    .Distinct(StringComparer.Ordinal)
                    .Select(item => Flat($"{item}.appearanceResourceName") is CName look &&
                                    look.GetResolvedText() is { Length: > 0 } name && name != "None" &&
                                    factories.GetValueOrDefault(name) is { } app &&
                                    app.EndsWith(".app", StringComparison.OrdinalIgnoreCase)
                        ? new WeaponPartOption(item.StartsWith("Items.", StringComparison.Ordinal) ? item[6..] : item, item, app)
                        : null)
                    .OfType<WeaponPartOption>()
                    .ToList();
                if (options.Count > 0)
                {
                    weaponSlots.Add((slot, defaultItem, options));
                }
            }

            if (weaponSlots.Count == 0)
            {
                continue;
            }

            weaponSlots = weaponSlots
                .OrderBy(s => Array.FindIndex(s_slotOrder, o => o.Equals(s.Slot, StringComparison.OrdinalIgnoreCase)) is var i && i >= 0 ? i : s_slotOrder.Length)
                .ToList();
            var recordLook = Flat($"{record}.appearanceName") is CName lookName && lookName.GetResolvedText() is { Length: > 0 } l && l != "None"
                ? l
                : null;
            var tags = Flat($"{record}.visualTags") is IRedArray tagArray
                ? tagArray.Cast<object>().OfType<CName>().Select(t => t.GetResolvedText()).OfType<string>().Where(t => t.Length > 0).ToList()
                : new List<string>();
            presets.Add(new WeaponPreset(record, weaponSlots, recordLook, tags));
        }

        return presets;
    }

    private static IRedType? Flat(string path)
    {
        try
        {
            return TweakDBService.GetFlat(path);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? TdbName(IRedType? value) =>
        value is TweakDBID id && (ulong)id != 0 && id.GetResolvedText() is { Length: > 0 } name ? name : null;

    private static IEnumerable<string> TdbList(IRedType? value) =>
        value is IRedArray array
            ? array.Cast<object>().OfType<TweakDBID>().Select(id => TdbName(id)).OfType<string>()
            : [];

    /// <summary>The weapon records (Items.*, with slotPartListPreset) by appearanceResourceName; read once.</summary>
    private static Dictionary<string, List<string>> WeaponsByResource()
    {
        if (s_weaponsByResource is { } known)
        {
            return known;
        }

        var weapons = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        List<TweakDBID> records;
        try
        {
            records = TweakDBService.GetRecords();
        }
        catch (Exception)
        {
            // not loaded yet
            return weapons;
        }

        foreach (var id in records)
        {
            if (id.GetResolvedText() is not { } record ||
                !record.StartsWith("Items.", StringComparison.Ordinal) ||
                record.Contains("_inline", StringComparison.Ordinal) ||
                !TdbList(Flat($"{record}.slotPartListPreset")).Any() ||
                Flat($"{record}.appearanceResourceName") is not CName resource ||
                resource.GetResolvedText() is not { Length: > 0 } name)
            {
                continue;
            }

            if (!weapons.TryGetValue(name, out var list))
            {
                list = [];
                weapons[name] = list;
            }

            list.Add(record);
        }

        // an empty one when the TweakDB is not loaded yet: read again next time
        if (weapons.Count > 0)
        {
            s_weaponsByResource = weapons;
        }

        return weapons;
    }

    /// <summary>Factory names to their .ent / .app: the factories factories.csv lists and every factories .csv.</summary>
    private Dictionary<string, string> FactoryPaths()
    {
        if (s_factoryPaths is { } known)
        {
            return known;
        }

        var factories = new List<string>();
        if (GetProjectOrDepotFile((ResourcePath)FactoriesList)?.RootChunk is C2dArray list)
        {
            factories.AddRange(list.Data
                .SelectMany(row => row.Select(cell => cell.ToString() ?? ""))
                .Where(cell => cell.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)));
        }

        try
        {
            if (_archiveManager?.GetGroupedFiles(ArchiveManagerScope.Basegame).TryGetValue(".csv", out var csvFiles) == true)
            {
                factories.AddRange(csvFiles
                    .Select(f => f.FileName)
                    .Where(f => f.Contains(@"\factories\", StringComparison.OrdinalIgnoreCase)));
            }
        }
        catch (Exception ex)
        {
            _loggerService.Warning($"Weapon preview: the factories could not be listed ({ex.Message})");
        }

        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var factory in factories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            C2dArray? table;
            try
            {
                table = GetProjectOrDepotFile((ResourcePath)factory)?.RootChunk as C2dArray;
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var row in table?.Data ?? [])
            {
                var cells = row.Select(cell => cell.ToString() ?? "").ToList();
                var path = cells.FirstOrDefault(c => c.EndsWith(".ent", StringComparison.OrdinalIgnoreCase) ||
                                                     c.EndsWith(".app", StringComparison.OrdinalIgnoreCase));
                if (path != null && cells.Count > 0 && cells[0].Length > 0)
                {
                    paths.TryAdd(cells[0], path);
                }
            }
        }

        if (paths.Count > 0)
        {
            s_factoryPaths = paths;
        }

        return paths;
    }
}
