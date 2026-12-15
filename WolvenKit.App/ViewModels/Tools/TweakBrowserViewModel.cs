using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WolvenKit.App.Factories;
using WolvenKit.App.Helpers;
using WolvenKit.App.Models;
using WolvenKit.App.Services;
using WolvenKit.App.ViewModels.Shell;
using WolvenKit.Common.Services;
using WolvenKit.Core.Extensions;
using WolvenKit.Core.Interfaces;
using WolvenKit.RED4.Types;
using YamlDotNet.Serialization;

namespace WolvenKit.App.ViewModels.Tools;

public partial class TweakBrowserViewModel : ToolViewModel
{
    #region fields

    /// <summary>
    /// Identifies the <see ref="ContentId"/> of this tool window.
    /// </summary>
    public const string ToolContentId = "TweakBrowser_Tool";

    /// <summary>
    /// Identifies the caption string used for this tool window.
    /// </summary>
    public const string ToolTitle = "Tweak Browser";

    private readonly AppViewModel _appViewModel;
    private readonly IChunkViewmodelFactory _chunkViewmodelFactory;
    private readonly ISettingsManager _settingsManager;
    private readonly INotificationService _notificationService;
    private readonly IProjectManager _projectManager;
    private readonly ILoggerService _loggerService;
    private readonly ITweakDBService _tweakDB;
    private readonly ILocKeyService _locKeyService;

    public string Extension { get; set; } = "tweak";

    [ObservableProperty] private bool _isLoading = true;

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private bool _showNonResolvableEntries;
    [ObservableProperty] private bool _showInlineEntries;
    [ObservableProperty] private string _recordFilter = "";
    private ulong? _decimalSearch;
    private ulong? _hexSearch;

    /// <summary>Records in a folder per record type (Item, Character, Vehicle...), as CET's TweakDB browser shows them.</summary>
    [ObservableProperty] private bool _groupRecordsByType;

    /// <summary>The records selected in the list (Ctrl / Shift + click), for the actions on several at once.</summary>
    public IReadOnlyList<TweakEntry> SelectedRecordEntries { get; set; } = [];

    [ObservableProperty] private TweakEntry? _selectedRecordEntry;
    [ObservableProperty] private TweakEntry? _selectedFlatEntry;
    [ObservableProperty] private TweakEntry? _selectedQueryEntry;
    [ObservableProperty] private TweakEntry? _selectedGroupTagEntry;

    #endregion fields

    #region constructors

    public TweakBrowserViewModel(
        AppViewModel appViewModel,
        IChunkViewmodelFactory chunkViewmodelFactory,
        ISettingsManager settingsManager,
        INotificationService notificationService,
        IProjectManager projectManager,
        ILoggerService loggerService,
        ITweakDBService tweakDbService,
        ILocKeyService locKeyService
    ) : base(ToolTitle)
    {
        _appViewModel = appViewModel;
        _chunkViewmodelFactory = chunkViewmodelFactory;
        _settingsManager = settingsManager;
        _notificationService = notificationService;
        _projectManager = projectManager;
        _loggerService = loggerService;
        _tweakDB = tweakDbService;
        _locKeyService = locKeyService;
        _tweakDB.Loaded += Load;

        PropertyChanged += InternalPropertyChanged;
    }

    private void InternalPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SearchText):
            case nameof(ShowNonResolvableEntries):
            case nameof(ShowInlineEntries):
                Refresh();
                break;

            case nameof(RecordFilter):
                RefreshRecords();
                break;

            case nameof(GroupRecordsByType):
                ApplyRecordGrouping();
                break;

            case nameof(SelectedRecordEntry):
            {
                SelectedRecord.Clear();
                if (SelectedRecordEntry != null && _tweakDB.IsLoaded)
                {
                    var vm = _chunkViewmodelFactory.ChunkViewModel(
                        TweakDBService.GetRecord(SelectedRecordEntry.Item).NotNull(), SelectedRecordEntry.DisplayName, _appViewModel,
                        null, true);
                    vm.IsExpanded = true;
                    SelectedRecord.Add(vm);
                }
                OnPropertyChanged(nameof(SelectedRecord));
                break;
            }

            case nameof(SelectedFlatEntry):
            {
                SelectedFlat.Clear();
                if (SelectedFlatEntry != null && _tweakDB.IsLoaded)
                {
                    var flat = TweakDBService.GetFlat(SelectedFlatEntry.Item);
                    ArgumentNullException.ThrowIfNull(flat);

                    var vm = _chunkViewmodelFactory.ChunkViewModel(flat, flat.GetType().Name, _appViewModel, null, true);
                    vm.IsExpanded = true;

                    SelectedFlat.Add(vm);
                }
                OnPropertyChanged(nameof(SelectedFlat));
                break;
            }

            case nameof(SelectedQueryEntry):
            {
                SelectedQuery.Clear();
                if (SelectedQueryEntry != null && _tweakDB.IsLoaded)
                {
                    var arr = new CArray<TweakDBID>();
                    foreach (var query in TweakDBService.GetQuery(SelectedQueryEntry.Item).NotNull())
                    {
                        arr.Add(query);
                    }

                    var vm = _chunkViewmodelFactory.ChunkViewModel(arr, nameof(CArray<TweakDBID>), _appViewModel, null, true);
                    vm.IsExpanded = true;

                    SelectedQuery.Add(vm);
                }
                OnPropertyChanged(nameof(SelectedQuery));
                break;
            }

            case nameof(SelectedGroupTagEntry):
            {
                if (SelectedGroupTagEntry != null && _tweakDB.IsLoaded)
                {
                    var u = TweakDBService.GetGroupTagAsFlag(SelectedGroupTagEntry.Item);

                    SelectedGroupTag =
                        _chunkViewmodelFactory.ChunkViewModel((CBitField<InternalEnums.EGroupTag>)u, "Tags", _appViewModel, null, true);
                }
                else
                {
                    SelectedGroupTag = null;
                }
                OnPropertyChanged(nameof(SelectedGroupTag));
                break;
            }

            default:
                break;
        }
    }

    #endregion constructors

    #region Properties

    [ObservableProperty] private ICollectionView _records = new CollectionView(new List<object>());
    [ObservableProperty] private ICollectionView _flats = new CollectionView(new List<object>());
    [ObservableProperty] private ICollectionView _queries = new CollectionView(new List<object>());
    [ObservableProperty] private ICollectionView _groupTags = new CollectionView(new List<object>());

    [ObservableProperty] private List<string> _recordTypes = new();

    private static int ViewCount(ICollectionView view) =>
        view is CollectionView collection ? collection.Count : view.Cast<object>().Count();

    public string RecordsHeader => $"Records ({ViewCount(Records)})";
    public string FlatsHeader => $"Flats ({ViewCount(Flats)})";
    public string QueriesHeader => $"Queries ({ViewCount(Queries)})";
    public string GroupTagsHeader => $"GroupTags ({ViewCount(GroupTags)})";

    public ObservableCollection<ChunkViewModel> SelectedRecord { get; set; } = new();
    public ObservableCollection<ChunkViewModel> SelectedFlat { get; set; } = new();
    public ObservableCollection<ChunkViewModel> SelectedQuery { get; set; } = new();
    [ObservableProperty] private ChunkViewModel? _selectedGroupTag;

    #endregion

    #region Methods

    public void LoadTweakDB()
    {
        if (_tweakDB.IsLoaded)
        {
            return;
        }

        var dbPath = Path.Combine(_settingsManager.GetRED4GameRootDir(), "r6", "cache", "tweakdb_ep1.bin");
        if (!File.Exists(dbPath))
        {
            dbPath = Path.Combine(_settingsManager.GetRED4GameRootDir(), "r6", "cache", "tweakdb.bin");
        }

        _tweakDB.LoadDB(dbPath);
    }

    private void Load(object? sender, EventArgs eventArgs)
    {
        var records = PrepareList(TweakDBService.GetRecords(), true);
        var flats = PrepareList(TweakDBService.GetFlats());
        var queries = PrepareList(TweakDBService.GetQueries());
        var groupTags = PrepareList(TweakDBService.GetGroupTags());

        var classes = new List<string> { "" };
        foreach (var record in records)
        {
            if (!classes.Contains(record.RecordTypeName.NotNull()))
            {
                classes.Add(record.RecordTypeName);
            }
        }
        classes.Sort();

        DispatcherHelper.RunOnMainThread(() =>
        {
            RecordTypes = classes;

            Records = CollectionViewSource.GetDefaultView(records);
            Records.Filter = FilterRecord;
            if (GroupRecordsByType)
            {
                ApplyRecordGrouping();
            }

            Flats = CollectionViewSource.GetDefaultView(flats);
            Flats.Filter = Filter;

            Queries = CollectionViewSource.GetDefaultView(queries);
            Queries.Filter = Filter;

            GroupTags = CollectionViewSource.GetDefaultView(groupTags);
            GroupTags.Filter = Filter;

            Refresh();

            IsLoading = false;
            _notificationService.Success($"Tweak Browser is initialized");
        });

        List<TweakEntry> PrepareList(List<TweakDBID> tweaks, bool isRecord = false)
        {
            var tmpRecords = new ConcurrentQueue<TweakEntry>();
            Parallel.ForEach(tweaks, record => tmpRecords.Enqueue(new TweakEntry(record, isRecord)));
            return tmpRecords.AsParallel().OrderBy(x => x.DisplayName).ToList();
        }
    }

    /// <summary>Sorted by type, then name: the folders of the types in order, each one's records by name.</summary>
    private sealed class RecordTypeComparer : System.Collections.IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is not TweakEntry a || y is not TweakEntry b)
            {
                return 0;
            }

            var byType = string.CompareOrdinal(a.RecordTypeName, b.RecordTypeName);
            return byType != 0 ? byType : string.CompareOrdinal(a.DisplayName, b.DisplayName);
        }
    }

    private void ApplyRecordGrouping()
    {
        if (Records is not ListCollectionView view)
        {
            return;
        }

        using (view.DeferRefresh())
        {
            view.GroupDescriptions.Clear();
            if (GroupRecordsByType)
            {
                // a comparer, not SortDescriptions: they sort through reflection, slow on the 100k+ records
                view.CustomSort = new RecordTypeComparer();
                view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(TweakEntry.RecordTypeName)));
            }
            else
            {
                // back to the list's own order (by name)
                view.CustomSort = null;
            }
        }

        OnPropertyChanged(nameof(Records));
    }

    private void RefreshRecords()
    {
        SelectedRecordEntry = null;

        Records.Refresh();
        OnPropertyChanged(nameof(Records));
        OnPropertyChanged(nameof(RecordsHeader));

        if (Records is ListCollectionView { Count: 1 } records)
        {
            SelectedRecordEntry = (TweakEntry)records.GetItemAt(0);
        }
    }

    private void Refresh()
    {
        // Parse once per query, not twice for each of several million flats.
        _decimalSearch = ulong.TryParse(SearchText, out var dec) ? dec : null;
        _hexSearch = ulong.TryParse(SearchText, NumberStyles.HexNumber, CultureInfo.CurrentCulture, out var hex) ? hex : null;
        RefreshRecords();

        Flats.Refresh();
        OnPropertyChanged(nameof(FlatsHeader));

        Queries.Refresh();
        OnPropertyChanged(nameof(QueriesHeader));

        GroupTags.Refresh();
        OnPropertyChanged(nameof(GroupTagsHeader));
    }

    private bool FilterRecord(object obj)
    {
        var entry = (TweakEntry)obj;
        return TweakRecordFilter.Matches(RecordFilter, entry.RecordTypeName, entry.DisplayName) && Filter(entry);
    }

    private bool Filter(object obj)
    {
        var entry = (TweakEntry)obj;

        if (!ShowNonResolvableEntries && !entry.IsResolved)
        {
            return false;
        }

        if (!ShowInlineEntries && entry.IsInlineRecord)
        {
            return false;
        }

        if (string.IsNullOrEmpty(SearchText))
        {
            return true;
        }

        if (_decimalSearch is ulong dec && entry.Item == dec)
        {
            return true;
        }

        if (_hexSearch is ulong hex && entry.Item == hex)
        {
            return true;
        }

        // the search as the Asset Browser's (CyberSearch): words in order, !exclude, a|b, > refines
        if (_searchMatcherQuery != SearchText)
        {
            _searchMatcher = CyberSearch.CompileText(SearchText);
            _searchMatcherQuery = SearchText;
        }

        return entry.IsResolved && _searchMatcher(entry.DisplayName);
    }

    private string? _searchMatcherQuery;
    private Func<string, bool> _searchMatcher = static _ => true;

    private RelayCommand? convertToYAML;
    public ICommand ConvertToYAML =>
        convertToYAML ??= new RelayCommand(() => ExecuteConvertToYAML(TweakDumpDepth.Record, false), () => true);

    // Add Full Override submenu: the record with what it points to, in one .yaml
    private RelayCommand? _fullOverrideInlines;
    public ICommand FullOverrideInlines =>
        _fullOverrideInlines ??= new RelayCommand(() => ExecuteConvertToYAML(TweakDumpDepth.Inlines, false), () => true);

    private RelayCommand? _fullOverrideInlinesFlats;
    public ICommand FullOverrideInlinesFlats =>
        _fullOverrideInlinesFlats ??= new RelayCommand(() => ExecuteConvertToYAML(TweakDumpDepth.Inlines, true), () => true);

    private RelayCommand? _fullOverrideRecursive;
    public ICommand FullOverrideRecursive =>
        _fullOverrideRecursive ??= new RelayCommand(() => ExecuteConvertToYAML(TweakDumpDepth.Recursive, false), () => true);

    private RelayCommand? _fullOverrideRecursiveFlats;
    public ICommand FullOverrideRecursiveFlats =>
        _fullOverrideRecursiveFlats ??= new RelayCommand(() => ExecuteConvertToYAML(TweakDumpDepth.Recursive, true), () => true);

    /// <summary>Which records an override takes along besides the record.</summary>
    private enum TweakDumpDepth
    {
        /// <summary>The record alone.</summary>
        Record,

        /// <summary>The record and its inline records (Item_inline0...), and theirs.</summary>
        Inlines,

        /// <summary>The record and every record it points to, and theirs, all the way down.</summary>
        Recursive,
    }

    /// <summary>A recursive dump stops here: a few references (stat types, qualities) lead to large parts of the TweakDB.</summary>
    private const int MaxDumpedTweaks = 5000;

    /// <summary>The records the context menu acts on: those selected, else the one shown.</summary>
    private IReadOnlyList<TweakEntry> RecordsToActOn() =>
        SelectedRecordEntries.Count > 0 ? SelectedRecordEntries
        : SelectedRecordEntry is { } single ? [single]
        : [];

    /// <summary>A TweakXL override (.yaml in the project's tweaks) for each record selected.</summary>
    private void ExecuteConvertToYAML(TweakDumpDepth depth, bool withFlats)
    {
        if (_projectManager.ActiveProject is null)
        {
            return;
        }

        var entries = RecordsToActOn();
        foreach (var entry in entries)
        {
            WriteTweakXLOverride(entry, depth, withFlats);
        }

        if (entries.Count > 1)
        {
            _loggerService.Success($"{entries.Count} TweakXL overrides written");
        }
    }

    private void WriteTweakXLOverride(TweakEntry entry, TweakDumpDepth depth, bool withFlats)
    {
        if (_projectManager.ActiveProject is null)
        {
            return;
        }

        var txlFile = new TweakXLFile();
        var unnamed = CollectTweaks(entry.Item, depth, withFlats, txlFile);
        if (txlFile.Count == 0)
        {
            return;
        }

        var tweakDirectory =
            _projectManager.ActiveProject.GetResourceTweakDirectory(_settingsManager.UseAuthorNameAsSubfolder, true);

        var suffix = depth switch
        {
            TweakDumpDepth.Inlines => "_with_inlines",
            TweakDumpDepth.Recursive => "_recursive",
            TweakDumpDepth.Record => "",
            _ => "",
        } + (withFlats ? "_flats" : "");

        var path = Path.Combine(
            tweakDirectory,
            $"{entry.DisplayName}{suffix}.yaml");

        var serializer = new SerializerBuilder()
                 .WithTypeConverter(new TweakXLYamlTypeConverter(_locKeyService, _tweakDB))
                 .WithIndentedSequences()
                 .Build();

        try
        {
            var yaml = serializer.Serialize(txlFile);
            File.WriteAllText(path, yaml);

            _loggerService.Success(txlFile.Count > 1
                ? $"{entry.DisplayName} TweakXL written to: {path} ({txlFile.Count} records and flats; all of them override the game's when packed)"
                : $"{entry.DisplayName} TweakXL written to: {path}");
            if (unnamed > 0)
            {
                _loggerService.Info($"{entry.DisplayName}: {unnamed} referenced records / flats have no known name and were left out");
            }
        }
        catch (Exception ex)
        {
            _loggerService.Error($"Failed to create TweakXL yaml. Error: {ex}");
            throw;
        }

    }

    /// <summary>
    /// Adds the record (and, by depth, what it points to) to the file: records with their properties, and with
    /// <paramref name="withFlats"/> the flats they point to, with their value. Breadth first, each once. Returns how
    /// many were left out for lack of a name (TweakXL needs the name).
    /// </summary>
    private int CollectTweaks(TweakDBID root, TweakDumpDepth depth, bool withFlats, TweakXLFile file)
    {
        var unnamed = 0;
        var seen = new HashSet<ulong> { (ulong)root };
        var queue = new Queue<TweakDBID>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            if (TweakDBService.GetRecord(id) is not { } record || !TweakDBService.TryGetType(id, out var type))
            {
                // a flat the records point to
                if (TweakDBService.GetFlat(id) is { } flat)
                {
                    file.Add(new TweakXL { ID = id, Value = flat });
                }

                continue;
            }

            var txl = new TweakXL { ID = id, Type = type.Name };
            record.GetPropertyNames().ForEach(name => txl.Properties.Add(name, record.GetProperty(name).NotNull()));
            file.Add(txl);

            if (depth == TweakDumpDepth.Record)
            {
                continue;
            }

            if (file.Count + queue.Count >= MaxDumpedTweaks)
            {
                _loggerService.Warning($"{root.GetResolvedText()}: stopped after {MaxDumpedTweaks} records and flats");
                break;
            }

            foreach (var reference in txl.Properties.Values.SelectMany(TweakReferences))
            {
                if (!seen.Add((ulong)reference))
                {
                    continue;
                }

                var isRecord = TweakDBService.TryGetType(reference, out _);
                if (isRecord && depth == TweakDumpDepth.Inlines && !IsInlineRecord(reference))
                {
                    continue;
                }

                if (!isRecord && (!withFlats || TweakDBService.GetFlat(reference) is null))
                {
                    // a flat without the flats option, or nothing in the TweakDB (an empty or removed record)
                    continue;
                }

                if (reference.GetResolvedText() is not { Length: > 0 })
                {
                    unnamed++;
                    continue;
                }

                queue.Enqueue(reference);
            }
        }

        return unnamed;
    }

    /// <summary>The TweakDBIDs a property value holds: itself, or the items of an array.</summary>
    private static IEnumerable<TweakDBID> TweakReferences(IRedType value)
    {
        switch (value)
        {
            case TweakDBID id when id != TweakDBID.Empty:
                yield return id;
                break;
            case IRedArray array:
                foreach (var item in array)
                {
                    if (item is TweakDBID itemId && itemId != TweakDBID.Empty)
                    {
                        yield return itemId;
                    }
                }

                break;
        }
    }

    private static readonly Regex s_inlineRecordRegex = new("_inline[0-9]+", RegexOptions.Compiled);

    private static bool IsInlineRecord(TweakDBID id) =>
        id.GetResolvedText() is { } name && s_inlineRecordRegex.IsMatch(name);

    private RelayCommand? _copyName;
    public ICommand CopyName => _copyName ??= new RelayCommand(ExecuteCopyName, () => true);

    private void ExecuteCopyName()
    {
        // one name per line for several records
        var names = string.Join(Environment.NewLine, RecordsToActOn().Select(e => e.DisplayName).Where(n => n != ""));
        if (names != "")
        {
            Clipboard.SetDataObject(names);
        }
    }

    #endregion


    public class TweakEntry
    {
        private static readonly Regex s_inlineRegex = new("_inline[0-9]+");

        public TweakDBID Item { get; }

        public uint CRC32 => (uint)(Item & 0xFFFFFFFF);
        public uint Length => (uint)(Item >> 32);

        public string DisplayName { get; }
        public bool IsResolved { get; }

        public bool IsInlineRecord { get; }
        public string? RecordTypeName { get; }

        public TweakEntry(TweakDBID item, bool isRecord = false)
        {
            Item = item;

            DisplayName = $"<TDBID:{CRC32:X8}:{Length:X2}>";
            if (Item.ResolvedText != null)
            {
                DisplayName = Item.ResolvedText;
                IsResolved = true;
            }

            if (isRecord)
            {
                if (Item.ResolvedText != null)
                {
                    IsInlineRecord = s_inlineRegex.IsMatch(Item.ResolvedText);
                }

                if (TweakDBService.TryGetType(Item, out var type))
                {
                    RecordTypeName = type.Name[8..^7];
                }

            }
        }
    }
}
