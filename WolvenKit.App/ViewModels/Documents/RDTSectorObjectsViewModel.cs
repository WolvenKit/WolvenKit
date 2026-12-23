using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WolvenKit.App.Helpers;
using WolvenKit.App.Interaction;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// The "Sector Objects" tab of a sector: every object of the sector on its own row (one per nodeData entry), grouped by
/// variant and by kind, with the class, the indices, the flags and whether it's hidden. Cooked nodes (game 2.5) are
/// unpacked, so an object inside one is found by name like any other.
/// </summary>
public partial class RDTSectorObjectsViewModel : RedDocumentTabViewModel
{
    public const string AllCategories = "All categories";

    public const string AllTargetGroups = "All groups";

    private readonly worldStreamingSector _sector;

    public RDTSectorObjectsViewModel(worldStreamingSector sector, RedDocumentViewModel file, string? executable) : base(file, "Sector Objects")
    {
        _sector = sector;
        _executable = executable;
        Categories = [AllCategories, .. SectorObjectList.CategoryNames];
        TargetGroups = [AllTargetGroups, .. SectorTargetGroups.Names];
    }

    public override ERedDocumentItemType DocumentItemType => ERedDocumentItemType.W2rcBuffer;

    /// <summary>Asks the document to show this node in the data tab.</summary>
    public event EventHandler<int>? NodeOpenRequested;

    /// <summary>
    /// Asks the document to show these objects (node index, nodeData index) in the sector preview: the first one is
    /// selected, and the camera flies to them all.
    /// </summary>
    public event EventHandler<IReadOnlyList<(int NodeIndex, int NodeDataIndex)>>? PreviewOpenRequested;

    /// <summary>
    /// A row was selected here (node index, nodeData index): the sector preview and the data tab pick the same object
    /// the next time they're shown.
    /// </summary>
    public event EventHandler<(int NodeIndex, int NodeDataIndex)>? ObjectPicked;

    /// <summary>Raised when the rows to show change, so the view refreshes its filter.</summary>
    public event EventHandler? FilterChanged;

    [ObservableProperty] private IReadOnlyList<SectorObject> _objects = [];

    [ObservableProperty] private string _summary = "";

    [ObservableProperty] private string _filterText = "";

    [ObservableProperty] private bool _onlyCooked;

    [ObservableProperty] private bool _onlyHidden;

    [ObservableProperty] private string _selectedCategory = AllCategories;

    /// <summary>RedHotTools' target group (Mesh, Collision, Area...).</summary>
    [ObservableProperty] private string _selectedTargetGroup = AllTargetGroups;

    [ObservableProperty] private SectorObject? _selectedObject;

    partial void OnSelectedObjectChanged(SectorObject? value)
    {
        if (value is not null)
        {
            ObjectPicked?.Invoke(this, (value.NodeIndex, value.NodeDataIndex));
        }
    }

    [ObservableProperty] private bool _onlyInXl;

    /// <summary>Result of the last .xl check, shown under the summary; empty without one.</summary>
    [ObservableProperty] private string _xlSummary = "";

    [ObservableProperty] private bool _hasXl;

    [ObservableProperty] private bool _includeMutationResource;
    [ObservableProperty] private bool _includeMutationAppearance;
    [ObservableProperty] private string _proxyNodesDelta = "0";
    [ObservableProperty] private bool _includeObjectComments = true;

    [ObservableProperty] private bool _limitXlToGameVersion;

    [ObservableProperty] private bool _limitXlToDlc;

    private readonly string? _executable;

    // Reapply the active blocks each time the list is built.
    private List<XlSectorBlock>? _xlBlocks;
    private string _xlContext = "";
    private List<string> _xlProblems = [];
    private string _xlFileName = "";

    public IReadOnlyList<string> Categories { get; }

    public IReadOnlyList<string> TargetGroups { get; }

    /// <summary>While searching, the groups open by themselves.</summary>
    public bool IsFiltering => FilterText.Trim().Length > 0;

    // an object picked in the preview, selected the next time the list is built
    private int? _pendingNodeDataIndex;

    // whether that pick searches the list down to its row
    private bool _pendingSearch = true;

    // the search the preview pick put in ("#123"), cleared with the pick
    private string? _pickFilter;

    partial void OnFilterTextChanged(string value)
    {
        OnPropertyChanged(nameof(IsFiltering));
        FilterChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnOnlyCookedChanged(bool value) => FilterChanged?.Invoke(this, EventArgs.Empty);

    partial void OnOnlyHiddenChanged(bool value) => FilterChanged?.Invoke(this, EventArgs.Empty);

    partial void OnOnlyInXlChanged(bool value) => FilterChanged?.Invoke(this, EventArgs.Empty);

    partial void OnSelectedCategoryChanged(string value) => FilterChanged?.Invoke(this, EventArgs.Empty);

    partial void OnSelectedTargetGroupChanged(string value) => FilterChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>Reads the sector again each time the tab is shown: edits made in the data tab show up.</summary>
    public override void OnSelected()
    {
        base.OnSelected();
        Refresh();
    }

    [RelayCommand]
    private void Refresh()
    {
        // ticked instances / actors survive a refresh (the list is read again each time the tab is shown)
        var ticked = Objects
            .SelectMany(o => o.Elements.Where(e => e.IsChecked).Select(e => (o.NodeDataIndex, e.Index)))
            .ToHashSet();

        var tickedShapes = Objects.SelectMany(o => o.Elements.SelectMany(e =>
            e.Shapes.Where(shape => shape.IsChecked).Select(shape => (o.NodeDataIndex, Actor: e.Index, Shape: shape.Index))))
            .ToHashSet();

        var objects = SectorObjectList.Build(_sector);
        if (ticked.Count > 0 || tickedShapes.Count > 0)
        {
            foreach (var o in objects)
            {
                foreach (var e in o.Elements)
                {
                    e.IsChecked = ticked.Contains((o.NodeDataIndex, e.Index));
                    foreach (var shape in e.Shapes)
                        shape.IsChecked = tickedShapes.Contains((o.NodeDataIndex, e.Index, shape.Index));
                }
            }
        }

        ApplyXl(objects);
        Objects = objects;

        var cooked = objects.Count(o => o.IsCooked);
        var variants = objects.Select(o => o.Variant).Distinct().Count();
        var hidden = objects.Count(o => o.IsHidden);
        if (_pendingNodeDataIndex is { } pending)
        {
            _pendingNodeDataIndex = null;
            if (objects.FirstOrDefault(o => o.NodeDataIndex == pending) is { } picked)
            {
                if (_pendingSearch)
                {
                    // shows the one row, its groups open
                    _pickFilter = $"#{picked.NodeDataIndex}";
                    FilterText = _pickFilter;
                }

                SelectedObject = picked;
            }
        }

        Summary = string.Format(CultureInfo.CurrentCulture,
            "{0} nodes → {1} objects · {2} in cooked nodes · {3} node range(s){4}",
            _sector.Nodes.Count, objects.Count, cooked, variants, hidden > 0 ? $" · {hidden} hidden" : "");
        FilterChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Whether a row passes the search and the filters.</summary>
    public bool Matches(SectorObject item)
    {
        if (OnlyCooked && !item.IsCooked)
        {
            return false;
        }

        if (OnlyHidden && !item.IsHidden)
        {
            return false;
        }

        if (OnlyInXl && item.XlMark is null)
        {
            return false;
        }

        if (SelectedCategory != AllCategories && !item.Categories.Contains(SelectedCategory, StringComparison.Ordinal))
        {
            return false;
        }

        if (SelectedTargetGroup != AllTargetGroups && item.TargetGroup != SelectedTargetGroup)
        {
            return false;
        }

        var text = FilterText.Trim();
        if (text.Length == 0)
        {
            return true;
        }

        // every word somewhere in the row: "hedge 1057", "decal variant 7"; "#157" is exactly nodeData entry 157
        return text.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            word.Length > 1 && word[0] == '#' && int.TryParse(word.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var entry)
                ? item.NodeDataIndex == entry
                : Contains(item.Name, word) || Contains(item.Resource, word) || Contains(item.Appearance, word) ||
            Contains(item.ClassName, word) || Contains(item.Group, word) || Contains(item.DebugName, word) ||
            Contains(item.VariantName, word) || Contains(item.Categories, word) || Contains(item.Where, word));
    }

    private static bool Contains(string? text, string word) =>
        text?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Shows the object's node in the data tab.</summary>
    [RelayCommand]
    private void OpenInData(SectorObject? item)
    {
        if ((item ?? SelectedObject) is { } target)
        {
            NodeOpenRequested?.Invoke(this, target.NodeIndex);
        }
    }

    /// <summary>
    /// Checks an ArchiveXL file's removals against this sector, as ArchiveXL would: the rows it removes are marked,
    /// those it no longer matches (another class, another count) are flagged, and a report lists every problem.
    /// </summary>
    [RelayCommand]
    private void CheckXl()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Check ArchiveXL removals and mutations against this sector",
            Filter = "ArchiveXL files (*.xl)|*.xl|YAML files (*.yaml;*.yml)|*.yaml;*.yml|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        List<XlSectorBlock> blocks;
        ArchiveXlConditions conditions;
        try
        {
            conditions = ArchiveXlConditions.Installed(_executable);
            blocks = SectorXlCheck.Parse(System.IO.File.ReadAllText(dialog.FileName), conditions);
        }
        catch (Exception e)
        {
            Interactions.ShowMessageBox($"Could not check the file:\n{e.Message}", "Check .xl", WMessageBoxButtons.Ok, WMessageBoxImage.Error);
            return;
        }

        var matches = SectorXlCheck.FindBlocks(blocks, RelativeFilePath);
        var context = $"{conditions} · {conditions.Skipped} conditional section(s) skipped";
        if (conditions.ContextMissing)
        {
            context += " (some conditions could not be evaluated)";
        }
        if (matches.Count == 0)
        {
            ClearXl();
            Interactions.ShowMessageBox(
                $"No active block found for {RelativeFilePath}.\n{context}", "Check .xl", WMessageBoxButtons.Ok, WMessageBoxImage.Information);
            return;
        }

        _xlBlocks = matches;
        _xlContext = context;
        _xlFileName = System.IO.Path.GetFileName(dialog.FileName);
        Refresh();

        var problems = _xlProblems;
        if (problems.Count > 0)
        {
            var shown = string.Join("\n", problems.Take(25));
            var more = problems.Count > 25 ? $"\n… and {problems.Count - 25} more" : "";
            Interactions.ShowMessageBox($"{_xlFileName}:\n\n{shown}{more}", "Check .xl", WMessageBoxButtons.Ok, WMessageBoxImage.Warning);
        }
    }

    /// <summary>Forgets the checked .xl.</summary>
    [RelayCommand]
    private void ClearXl()
    {
        _xlBlocks = null;
        _xlFileName = "";
        OnlyInXl = false;
        Refresh();
    }

    private void ApplyXl(IReadOnlyList<SectorObject> objects)
    {
        HasXl = _xlBlocks is not null;
        if (_xlBlocks is not { } blocks)
        {
            XlSummary = "";
            return;
        }

        var result = SectorXlCheck.CheckBlocks(blocks, objects);
        _xlProblems = result.Problems;
        foreach (var index in result.Mutated)
        {
            objects[index].XlMark = "mutated";
        }

        foreach (var (index, deletion) in result.Valid)
        {
            var o = objects[index];
            if (deletion.ElementKind != SectorElementKind.None)
            {
                foreach (var element in o.Elements)
                {
                    element.IsChecked = deletion.Elements.Contains(element.Index);
                    foreach (var shape in element.Shapes)
                        shape.IsChecked = deletion.Shapes?.Contains((element.Index, shape.Index)) == true;
                }

                var what = deletion.ElementKind == SectorElementKind.Actor ? "actors" : "instances";
                var removed = deletion.Elements.Select(i => i.ToString()).Concat(
                    (deletion.Shapes ?? []).Select(pair => $"[{pair.Actor}, {pair.Shape}]"));
                o.XlMark = $"removes {what} {string.Join(", ", removed)}";
            }
            else
            {
                o.XlMark = "removed";
            }

            o.XlProblem = false;
        }

        foreach (var (index, problem) in result.RowProblems)
        {
            objects[index].XlMark = "⚠ " + problem;
            objects[index].XlProblem = true;
        }

        XlSummary = $"{_xlFileName}: {result.Valid.Count} removed, {result.Mutated.Count} mutated, " +
            $"{result.RejectedBlocks}/{blocks.Count} blocks rejected, {result.Problems.Count} problem(s) · {_xlContext}";
    }

    /// <summary>
    /// The object picked in the sector preview, or the row last selected here: selected when this tab is shown. With
    /// <paramref name="search"/>, the list is searched down to that one row.
    /// </summary>
    public void SelectWhenShown(int nodeDataIndex, bool search = true)
    {
        _pendingNodeDataIndex = nodeDataIndex;
        _pendingSearch = search;
    }

    /// <summary>
    /// The preview's selection was cleared: no row selected, and the search the pick put in goes, so the whole list
    /// shows again. A search typed by hand stays.
    /// </summary>
    public void ClearPick()
    {
        _pendingNodeDataIndex = null;
        if (_pickFilter is not null && FilterText == _pickFilter)
        {
            FilterText = "";
        }

        _pickFilter = null;
        SelectedObject = null;
    }

    /// <summary>Shows the selected rows in the sector preview, the camera flown to them.</summary>
    public void ShowInPreview(IEnumerable<SectorObject> selected)
    {
        var targets = selected.OrderBy(o => o.NodeDataIndex).Select(o => (o.NodeIndex, o.NodeDataIndex)).ToList();
        if (targets.Count == 0 && SelectedObject is { } current)
        {
            targets.Add((current.NodeIndex, current.NodeDataIndex));
        }

        if (targets.Count > 0)
        {
            PreviewOpenRequested?.Invoke(this, targets);
        }
    }

    private bool TryGetCopyConditions(bool entriesOnly, out ArchiveXlConditions? conditions)
    {
        conditions = null;
        if (entriesOnly || (!LimitXlToGameVersion && !LimitXlToDlc))
        {
            return true;
        }

        var installed = ArchiveXlConditions.Installed(_executable);
        if ((!LimitXlToGameVersion || installed.GameVersion is not null) &&
            (!LimitXlToDlc || installed.HasExpansion is not null))
        {
            conditions = new ArchiveXlConditions(LimitXlToGameVersion ? installed.GameVersion : null,
                LimitXlToDlc ? installed.HasExpansion : null);
            return true;
        }

        var missing = LimitXlToGameVersion && installed.GameVersion is null ? "game version" : "DLC status";
        Interactions.ShowMessageBox($"Cannot determine the installed {missing}. Nothing copied.",
            "Copy ArchiveXL", WMessageBoxButtons.Ok, WMessageBoxImage.Warning);
        return false;
    }

    /// <summary>
    /// An ArchiveXL removal (see <see cref="SectorObjectList.BuildXlRemoval"/>) of the selected rows and of every row
    /// with instances or actors ticked. With <paramref name="entriesOnly"/>, only the entries, for a sector the file
    /// already has.
    /// </summary>
    public void CopyXlRemoval(IEnumerable<SectorObject> selected, bool entriesOnly = false)
    {
        var items = selected.Union(Objects.Where(o => o.Elements.Any(e => e.IsChecked || e.Shapes.Any(shape => shape.IsChecked)))).ToList();
        if (items.Count == 0)
        {
            return;
        }

        if (TryGetCopyConditions(entriesOnly, out var conditions))
        {
            Clipboard.SetText(SectorObjectList.BuildXlRemoval(RelativeFilePath, Objects.Count, items, entriesOnly, conditions, IncludeObjectComments));
        }
    }

    /// <summary>
    /// An ArchiveXL mutation (see <see cref="SectorObjectList.BuildXlMutation"/>) of the selected rows, with their
    /// current transforms to edit. With <paramref name="entriesOnly"/>, only the entries, for a sector the file
    /// already has.
    /// </summary>
    public void CopyXlMutation(IEnumerable<SectorObject> selected, bool entriesOnly = false)
    {
        var items = selected.Union(Objects.Where(o => o.Elements.Any(e => e.IsChecked))).ToList();
        if (items.Count > 0 && TryGetCopyConditions(entriesOnly, out var conditions))
        {
            string yaml;
            try
            {
                if (!int.TryParse(ProxyNodesDelta, out var delta) || delta < 0)
                    throw new InvalidOperationException("Enter a nonnegative proxy node delta.");
                yaml = SectorObjectList.BuildXlMutation(RelativeFilePath, Objects.Count, items, entriesOnly, conditions, IncludeObjectComments, IncludeMutationResource, IncludeMutationAppearance, delta);
            }
            catch (InvalidOperationException ex)
            {
                Interactions.ShowMessageBox(ex.Message, "Copy ArchiveXL", WMessageBoxButtons.Ok, WMessageBoxImage.Warning);
                return;
            }

            Clipboard.SetText(yaml);
        }
    }

    /// <summary>
    /// Class, indices, resource and position of the selected rows, one line each: what an .xl removal or a bug
    /// report needs.
    /// </summary>
    public void CopySummary(IEnumerable<SectorObject> selected)
    {
        var items = selected.OrderBy(o => o.NodeDataIndex).ToList();
        if (items.Count == 0 && SelectedObject is { } current)
        {
            items.Add(current);
        }

        if (items.Count > 0)
        {
            Clipboard.SetText(string.Join(Environment.NewLine, items.Select(o => o.Summary)));
        }
    }
}
