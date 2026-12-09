using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// ArchiveXL dynamic appearances in entity previews: paths and mesh appearances starting with '*' have their
/// substitutions ({gender}, {body}...) filled in as the game would for the chosen body and body tag. A refit missing
/// for the chosen body tag is drawn from base_body and named in the status line. Mesh appearances with {variant} (or
/// {variant.N}, emissive_{variant.2}...) get an appearance picker per component: what the variant stands for comes
/// from the item records, which the preview doesn't follow.
/// </summary>
public partial class RDTMeshViewModel
{
    public const string BaseBodyTag = "base_body";

    /// <summary>Body tags registered by known body mods (the ArchiveXL body mods and refits page of the wiki).</summary>
    private static readonly string[] s_knownBodyTags =
    [
        BaseBodyTag,
        // female V
        "lush", "ult", "solo_og", "soloarms", "song2", "flat", "elegy", "rb", "ebb", "ebbp", "ebbrb", "ebbprb", "angel",
        "eve", "evb", "vhd", "ishtar", "small", "big",
        // male V
        "adonis", "atlas", "gymfiend",
    ];

    private static readonly Regex s_dynamicPlaceholder = new(@"\{([a-z_]+)(?:\.(\d+))?\}", RegexOptions.Compiled);

    /// <summary>The body tag {body} stands for: base_body without a body mod.</summary>
    [ObservableProperty] private string _previewBodyTag = BaseBodyTag;

    /// <summary>The entity has ArchiveXL dynamic paths: the body tag picker is shown.</summary>
    [ObservableProperty] private bool _hasDynamicAppearances;

    /// <summary>
    /// One appearance picker per component whose mesh appearance has {variant}, with all its mesh's appearances
    /// (the game accepts any of them). Shown first: the one the hardcoded parts of the name fit (emissive_ for
    /// *emissive_{variant.2}), else the mesh's first appearance.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewVariants))]
    private IReadOnlyList<PreviewComponentAppearance> _previewVariants = [];

    public bool HasPreviewVariants => PreviewVariants.Count > 0;

    // picked per component name, kept while the entity is rebuilt (body, body tag)
    private readonly Dictionary<string, string> _componentAppearancePicks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The body tags: the project's refits first, then the known body mods.</summary>
    [ObservableProperty] private IReadOnlyList<string> _previewBodyTags = s_knownBodyTags;

    /// <summary>What the substitutions found: refits in the project, refits missing for the body tag.</summary>
    [ObservableProperty] private string? _dynamicAppearanceStatus;

    // the components with a {variant} mesh appearance, in build order (one row per component name)
    private readonly List<PreviewComponentAppearance> _dynamicComponentsSeen = [];
    private const char VariantMarker = '\u001F';
    private readonly SortedSet<string> _dynamicRefitsMissing = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedSet<string> _dynamicUnresolved = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _dynamicProjectBodyTags = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dynamicBodyTemplates = new(StringComparer.OrdinalIgnoreCase);
    private bool _dynamicSeen;
    private string? _dynamicGenderUsed;

    /// <summary>{gender}: m for the player man body (or custom meshes of pma), w otherwise.</summary>
    private string PreviewGender =>
        PreviewBody == PreviewBodyMan ||
        (PreviewBody == PreviewBodyCustom && PreviewBodyPaths.Contains("pma", StringComparison.OrdinalIgnoreCase))
            ? "m"
            : "w";

    partial void OnPreviewBodyTagChanged(string value) => RebuildDynamicAppearances();

    /// <summary>The body picker changes {gender} too (pwa / pma refits).</summary>
    private void RebuildDynamicAppearancesForGender()
    {
        if (_dynamicGenderUsed is not null && _dynamicGenderUsed != PreviewGender)
        {
            RebuildDynamicAppearances();
        }
    }

    private void BeginDynamicAppearances()
    {
        _dynamicComponentsSeen.Clear();
        _dynamicRefitsMissing.Clear();
        _dynamicUnresolved.Clear();
        _dynamicProjectBodyTags.Clear();
        _dynamicBodyTemplates.Clear();
        _dynamicSeen = false;
    }

    private void EndDynamicAppearances()
    {
        HasDynamicAppearances = _dynamicSeen;
        _dynamicGenderUsed = _dynamicSeen ? PreviewGender : null;
        if (!_dynamicSeen)
        {
            DynamicAppearanceStatus = null;
            PreviewVariants = [];
            return;
        }

        FindProjectBodyTags();
        PreviewVariants = [.. _dynamicComponentsSeen];
        PreviewBodyTags = [.. _dynamicProjectBodyTags.Concat(s_knownBodyTags).Distinct(StringComparer.OrdinalIgnoreCase)];

        var status = new List<string>();
        if (_dynamicProjectBodyTags.Count > 0)
        {
            status.Add($"Refits in the project: {string.Join(", ", _dynamicProjectBodyTags)}");
        }

        if (_dynamicRefitsMissing.Count > 0)
        {
            status.Add($"No refit for {PreviewBodyTag}, drawn from {BaseBodyTag}: {string.Join(", ", _dynamicRefitsMissing)}");
            foreach (var missing in _dynamicRefitsMissing)
            {
                _loggerService.Info($"Dynamic appearance: no {missing} for the body tag {PreviewBodyTag}, {BaseBodyTag} is shown (not an error: a refit is only needed where the body differs)");
            }
        }

        if (_dynamicUnresolved.Count > 0)
        {
            status.Add($"Not substituted: {string.Join(", ", _dynamicUnresolved)}");
        }

        DynamicAppearanceStatus = status.Count > 0 ? string.Join("\n", status) : null;
    }

    /// <summary>A path as the game resolves it: '*' paths get their substitutions, others stay as they are.</summary>
    private ResourcePath ResolveDynamicDepotPath(ResourcePath depotPath)
    {
        if (depotPath.GetResolvedText() is not { Length: > 1 } text || text[0] != '*')
        {
            return depotPath;
        }

        _dynamicSeen = true;
        var template = text[1..];
        var resolved = SubstituteDynamic(template, PreviewBodyTag);
        if (resolved.Contains(VariantMarker))
        {
            // {variant} comes from the item records: a path with it can't be followed
            _dynamicUnresolved.Add("{variant}");
            return depotPath;
        }

        if (template.Contains("{body}", StringComparison.Ordinal))
        {
            _dynamicBodyTemplates.Add(SubstituteDynamic(template, "{body}"));

            if (!PreviewBodyTag.Equals(BaseBodyTag, StringComparison.OrdinalIgnoreCase) &&
                GetProjectOrDepotFile((ResourcePath)resolved) is null)
            {
                _dynamicRefitsMissing.Add(Path.GetFileName(resolved));
                resolved = SubstituteDynamic(template, BaseBodyTag);
            }
        }

        return (ResourcePath)resolved;
    }

    /// <summary>
    /// The appearance a component with a dynamic mesh appearance shows: without {variant}, the substituted name; with
    /// it, the one picked for the component, else the first whose name fits the hardcoded parts, else the first.
    /// Components with {variant} get a picker.
    /// </summary>
    private string PickDynamicAppearance(string componentName, string template, List<string> meshAppearances)
    {
        _dynamicSeen = true;
        var resolved = SubstituteDynamic(template, PreviewBodyTag);
        if (!resolved.Contains(VariantMarker))
        {
            return resolved.Length > 0 ? resolved : "default";
        }

        var pattern = new Regex("^" + string.Join(".*", resolved.Split(VariantMarker).Select(Regex.Escape)) + "$",
            RegexOptions.IgnoreCase);
        var items = meshAppearances.Select(PreviewVariantItem.From).ToList();
        var candidates = items.Where(i => !i.IsDivider).Select(i => i.Name).ToList();

        var shown = _componentAppearancePicks.TryGetValue(componentName, out var picked) &&
                    candidates.Contains(picked, StringComparer.OrdinalIgnoreCase)
            ? picked
            : candidates.FirstOrDefault(pattern.IsMatch) ?? candidates.FirstOrDefault() ?? "default";

        if (!_dynamicComponentsSeen.Any(c => c.ComponentName.Equals(componentName, StringComparison.OrdinalIgnoreCase)))
        {
            _dynamicComponentsSeen.Add(new PreviewComponentAppearance(componentName, "*" + template, shown, items,
                SetComponentAppearance));
        }

        return shown;
    }

    /// <summary>A component's picker changed: the entity is built again with it.</summary>
    private void SetComponentAppearance(string componentName, string appearance)
    {
        _componentAppearancePicks.TryGetValue(componentName, out var before);
        if (string.IsNullOrWhiteSpace(appearance))
        {
            if (!_componentAppearancePicks.Remove(componentName))
            {
                return;
            }
        }
        else if (string.Equals(before, appearance, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        else
        {
            _componentAppearancePicks[componentName] = appearance;
        }

        RebuildDynamicAppearances();
    }

    private string SubstituteDynamic(string template, string body)
    {
        return s_dynamicPlaceholder.Replace(template, match =>
        {
            var key = match.Groups[1].Value;
            var gender = PreviewGender;
            switch (key)
            {
                case "gender":
                    return gender;
                case "body":
                    return body;
                case "variant":
                    // comes from the item records: mesh appearances are picked per component, paths can't be
                    return VariantMarker.ToString();
                case "camera":
                    return "tpp";
                case "arms":
                    return "base_arms";
                case "feet":
                    return gender == "m" ? string.Empty : "flat";
                case "sleeves":
                    return "full";
                default:
                    _dynamicUnresolved.Add(match.Value);
                    return match.Value;
            }
        });
    }

    /// <summary>Body tags the project has refits for: its files matching a dynamic path with any body tag.</summary>
    private void FindProjectBodyTags()
    {
        if (_dynamicBodyTemplates.Count == 0 || Parent?.GetActiveProject()?.ModFiles is not { Count: > 0 } files)
        {
            return;
        }

        foreach (var template in _dynamicBodyTemplates)
        {
            var parts = template.Split("{body}");
            if (parts.Length != 2)
            {
                continue;
            }

            foreach (var file in files)
            {
                if (file.Length > parts[0].Length + parts[1].Length &&
                    file.StartsWith(parts[0], StringComparison.OrdinalIgnoreCase) &&
                    file.EndsWith(parts[1], StringComparison.OrdinalIgnoreCase))
                {
                    var tag = file[parts[0].Length..^parts[1].Length];
                    if (!tag.Contains('\\') && !tag.Contains('/'))
                    {
                        _dynamicProjectBodyTags.Add(tag);
                    }
                }
            }
        }
    }

    /// <summary>The entity built again with the new substitutions, keeping the appearance shown.</summary>
    private void RebuildDynamicAppearances()
    {
        if (_data is not entEntityTemplate || !IsRendered || !HasDynamicAppearances)
        {
            return;
        }

        var look = SelectedAppearance?.Name;

        // The body's scene nodes may still sit in the viewport: they can't join the new appearance (Helix:
        // "SceneNode already attach to a different node"), so the body is built anew afterwards.
        DetachPreviewBody();
        var hadBody = _previewBodyGroup is not null;
        _previewBodyGroup = null;

        Appearances = new();
        Rigs.Clear();
        _slotSets.Clear();
        _rigRestPoses.Clear();
        IsRendered = false;
        RenderEntitySolo();
        // a new list: the same one raised again does not refresh the Appearance box
        Appearances = [.. Appearances];

        if (look != null && Appearances.FirstOrDefault(a => a.Name == look) is { } same)
        {
            SelectedAppearance = same;
        }

        if (hadBody)
        {
            RebuildPreviewBody();
        }

        RefreshPreviewMorphs();
    }
}

/// <summary>
/// An appearance in a component's picker. Dividers (appearances named =====, ----- or ----- some label) only tell blocks of
/// appearances apart in a mesh: they are shown as lines, with their label, and can't be picked.
/// </summary>
public sealed record PreviewVariantItem(string Name, bool IsDivider, string Label)
{
    private static readonly Regex s_divider = new("^[-=_]{3,}", RegexOptions.Compiled);

    public static PreviewVariantItem From(string name)
    {
        var isDivider = WolvenKit.App.Helpers.DocumentTools.PlaceholderRegex.IsMatch(name) || s_divider.IsMatch(name);
        return new PreviewVariantItem(name, isDivider, isDivider ? name.Trim('-', '=', '_', ' ') : name);
    }

    public override string ToString() => Name;
}

/// <summary>One component with a {variant} mesh appearance and the appearance it shows.</summary>
public sealed partial class PreviewComponentAppearance : ObservableObject
{
    private readonly Action<string, string> _changed;
    private readonly bool _ready;

    public PreviewComponentAppearance(string componentName, string meshAppearance, string value,
        IReadOnlyList<PreviewVariantItem> items, Action<string, string> changed)
    {
        ComponentName = componentName;
        MeshAppearance = meshAppearance;
        Items = items;
        _changed = changed;
        Value = value;
        _ready = true;
    }

    public string ComponentName { get; }

    /// <summary>The component's mesh appearance as written in the entity (*emissive_{variant.2}).</summary>
    public string MeshAppearance { get; }

    public string Label => ComponentName + ": ";

    public IReadOnlyList<PreviewVariantItem> Items { get; }

    [ObservableProperty] private string _value = string.Empty;

    partial void OnValueChanged(string value)
    {
        if (_ready)
        {
            _changed(ComponentName, value);
        }
    }
}
