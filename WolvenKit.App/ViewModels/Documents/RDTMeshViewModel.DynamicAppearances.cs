using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// ArchiveXL dynamic appearances in entity previews: paths and mesh appearances starting with '*' have their
/// substitutions ({gender}, {body}, {variant}...) filled in as the game would for the chosen body, body tag and
/// variant. A refit missing for the chosen body tag is drawn from base_body and named in the status line.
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

    /// <summary>The variant {variant} stands for (after '!' in the item's appearance name); empty: the mesh's first appearance.</summary>
    [ObservableProperty] private string _previewVariant = string.Empty;

    /// <summary>The entity has ArchiveXL dynamic paths: the body tag and variant pickers are shown.</summary>
    [ObservableProperty] private bool _hasDynamicAppearances;

    /// <summary>The appearances of the meshes a dynamic mesh appearance (*{variant}) picks from.</summary>
    /// <summary>
    /// The variant pickers: one for *{variant} and one for each part *{variant.N} a component uses as its mesh
    /// appearance (an item's variant can be split with +: red+green), each with that mesh's appearances. The other
    /// components follow by substitution; without such a component, components show their first appearance.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewVariants))]
    private IReadOnlyList<PreviewVariantPart> _previewVariants = [];

    public bool HasPreviewVariants => PreviewVariants.Count > 0;

    /// <summary>The body tags: the project's refits first, then the known body mods.</summary>
    [ObservableProperty] private IReadOnlyList<string> _previewBodyTags = s_knownBodyTags;

    /// <summary>What the substitutions found: refits in the project, refits missing for the body tag.</summary>
    [ObservableProperty] private string? _dynamicAppearanceStatus;

    // per part (0: the whole variant), in the meshes' order: dividers (=====, ----- name) only mean something there
    private readonly SortedDictionary<int, (List<string> Names, HashSet<string> Seen)> _dynamicVariantsSeen = [];
    private static readonly Regex s_variantAppearance = new(@"^\*\{variant(?:\.(\d+))?\}$", RegexOptions.Compiled);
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

    partial void OnPreviewVariantChanged(string value) => RebuildDynamicAppearances();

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
        _dynamicVariantsSeen.Clear();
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
        var parts = PreviewVariant.Split('+');
        PreviewVariants = [.. _dynamicVariantsSeen.Select(p => new PreviewVariantPart(p.Key,
            p.Key == 0 ? PreviewVariant : (p.Key <= parts.Length ? parts[p.Key - 1] : string.Empty),
            [.. p.Value.Names.Select(PreviewVariantItem.From)], SetPreviewVariantPart))];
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

    /// <summary>A mesh appearance as the game resolves it (*{variant}: the chosen variant, empty: "default").</summary>
    private string ResolveDynamicName(string name)
    {
        if (name is not { Length: > 0 } || name[0] != '*')
        {
            return name;
        }

        _dynamicSeen = true;
        var resolved = SubstituteDynamic(name[1..], PreviewBodyTag);
        return resolved.Length > 0 ? resolved : "default";
    }

    /// <summary>A dynamic mesh appearance picks among these: they are offered as variants.</summary>
    private void NoteDynamicVariants(int part, IEnumerable<string> meshAppearances)
    {
        if (!_dynamicVariantsSeen.TryGetValue(part, out var seen))
        {
            seen = ([], new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            _dynamicVariantsSeen[part] = seen;
        }

        foreach (var name in meshAppearances)
        {
            if (seen.Seen.Add(name))
            {
                seen.Names.Add(name);
            }
        }
    }

    /// <summary>The variant part a mesh appearance is: 0 for *{variant}, N for *{variant.N}, null for anything else.</summary>
    private static int? VariantPartOf(string meshAppearance) =>
        s_variantAppearance.Match(meshAppearance) is { Success: true } match
            ? (match.Groups[1].Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0)
            : null;

    /// <summary>A picker changed: the whole variant, or its part N (the parts joined with +).</summary>
    private void SetPreviewVariantPart(int part, string value)
    {
        if (part == 0)
        {
            PreviewVariant = value;
            return;
        }

        var parts = PreviewVariant.Split('+').ToList();
        while (parts.Count < part)
        {
            parts.Add(string.Empty);
        }

        parts[part - 1] = value;
        PreviewVariant = string.Join("+", parts).TrimEnd('+');
    }

    private string SubstituteDynamic(string template, string body)
    {
        var variantParts = PreviewVariant.Split('+');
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
                case "variant" when match.Groups[2].Success:
                    var part = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                    return part >= 1 && part <= variantParts.Length ? variantParts[part - 1] : string.Empty;
                case "variant":
                    return PreviewVariant;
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
/// A variant in the Variant list. Dividers (appearances named =====, ----- or ----- some label) only tell blocks of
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

/// <summary>One variant picker: the whole variant (part 0) or one part of a variant split with +.</summary>
public sealed partial class PreviewVariantPart : ObservableObject
{
    private readonly Action<int, string> _changed;
    private bool _ready;

    public PreviewVariantPart(int part, string value, IReadOnlyList<PreviewVariantItem> items, Action<int, string> changed)
    {
        Part = part;
        Items = items;
        _changed = changed;
        Value = value;
        _ready = true;
    }

    public int Part { get; }

    public string Label => Part == 0 ? "Variant: " : $"Variant {Part}: ";

    public IReadOnlyList<PreviewVariantItem> Items { get; }

    [ObservableProperty] private string _value = string.Empty;

    partial void OnValueChanged(string value)
    {
        if (_ready)
        {
            _changed(Part, value);
        }
    }
}
