using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Globalization;
using System.Windows.Data;
using Adonis = AdonisUI.Controls;
using MessageBox = AdonisUI.Controls.MessageBox;
using MessageBoxButton = AdonisUI.Controls.MessageBoxButton;
using MessageBoxImage = AdonisUI.Controls.MessageBoxImage;
using MessageBoxResult = AdonisUI.Controls.MessageBoxResult;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Splat;
using WolvenKit.App.Helpers.PosePacks;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.RED4.CR2W;
using WolvenKit.Common.Services;
using CString = WolvenKit.RED4.Types.CString;

namespace WolvenKit.Views.Dialogs;

public partial class PosePackDialog : Window
{
    public static IReadOnlyList<string> Hands { get; } = ["Left", "Right"];

    public ObservableCollection<string> Configs { get; } = [];

    private void ReloadConfigs(object sender, RoutedEventArgs e)
    {
        var values = TweakDBService.GetFlat("photo_mode.poseItems.poseItemsDefinitions") as IEnumerable<CString>;
        foreach (var config in PosePack.ConfigurationNames(values?.Select(v => v.ToString()) ?? []))
        {
            if (!Configs.Contains(config))
            {
                Configs.Add(config);
            }
        }
        if (Configs.Count == 1 && IsLoaded)
        {
            MessageBox.Show(this, "Open Tweak Browser to load definitions. Manual input remains available.", Title);
        }
    }

    private readonly Cp77Project _project;
    private readonly ObservableCollection<PoseSource> _sources = [];

    public PosePackDialog(Cp77Project project)
    {
        InitializeComponent();
        _project = project;
        Author.Text = project.Author ?? "";
        Category.Text = project.ModName;
        PackName.Text = project.ModName;
        Loaded += (_, _) => RefreshProjectAnimations();
        _sources.CollectionChanged += (_, _) => UpdateSuggestedPath();
        UpdateSuggestedPath();
        ReloadConfigs(this, new RoutedEventArgs());
        _saved = Snapshot();
        Closing += (_, args) => args.Cancel = !ConfirmChanges();
    }

    private void PathChanged(object sender, RoutedEventArgs e) => UpdateSuggestedPath();

    private void UpdateSuggestedPath()
    {
        if (SuggestedPath is null || CategoryKey is null || LocPath is null)
        {
            return;
        }
        SuggestedKey.SetCurrentValue(TextBlock.TextProperty, string.IsNullOrWhiteSpace(CategoryKey.Text)
            ? PosePack.DefaultCategoryKey(Author.Text, PackName.Text) : "");
        var suggestion = "";
        if (string.IsNullOrWhiteSpace(LocPath.Text))
        {
            try
            {
                // The default depends only on the included clips and their archive paths.
                suggestion = PosePack.DefaultLocalizationPath(_sources);
            }
            catch (InvalidDataException)
            {
                suggestion = "Check an animation set and a pose, or enter a .json path here.";
            }
        }
        SuggestedPath.SetCurrentValue(TextBlock.TextProperty, suggestion);
    }

    private string _draftPath;
    private string _saved;
    private const string DraftFilter = "Pose pack draft (*.posepack.json)|*.posepack.json";

    private string Snapshot() => new PosePackDraft(Author.Text, PackName.Text, Category.Text, _sources.Where(s => s.ShouldSaveInDraft()).ToList(),
        Yaml.IsChecked == true, Lua.IsChecked == true, Xl.IsChecked == true)
    {
        Localization = Localize.IsChecked == true,
        LocalizationPath = LocPath.Text,
        PoseNames = PoseNames.IsChecked == true,
        CategoryKey = CategoryKey.Text,
        SplitCategories = SplitCategories.IsChecked == true,
        LegacyNpc = LegacyNpc.IsChecked == true
    }.Serialize();

    private bool ConfirmChanges()
    {
        if (!CommitEdits())
        {
            return false;
        }
        if (_saved == Snapshot())
        {
            return true;
        }
        return MessageBox.Show(this, new Adonis.MessageBoxModel
        {
            Caption = Title,
            Text = "Save changes to your pose pack draft?",
            Icon = MessageBoxImage.Question,
            Buttons = Adonis.MessageBoxButtons.YesNoCancel("Save", "Discard", "Cancel")
        }) switch
        {
            MessageBoxResult.Yes => WriteDraft(false),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    private void SaveDraft(object sender, RoutedEventArgs e) => WriteDraft(false);
    private void SaveDraftAs(object sender, RoutedEventArgs e) => WriteDraft(true);

    private bool WriteDraft(bool saveAs)
    {
        if (!CommitEdits())
        {
            return false;
        }
        try
        {
            var path = _draftPath;
            if (path is null || saveAs)
            {
                var picker = new SaveFileDialog
                {
                    Filter = DraftFilter, DefaultExt = ".posepack.json", OverwritePrompt = true,
                    InitialDirectory = _project.ProjectDirectory,
                    FileName = new PosePack(Author.Text, PackName.Text, Category.Text, _sources).FileStem + ".posepack.json"
                };
                if (picker.ShowDialog(this) != true)
                {
                    return false;
                }
                path = picker.FileName;
            }
            var json = Snapshot();
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, json);
                File.Move(temp, path, true);
            }
            finally
            {
                File.Delete(temp);
            }
            _saved = json;
            _draftPath = path;
            DraftName.SetCurrentValue(TextBlock.TextProperty, _draftPath);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void OpenDraft(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = DraftFilter, InitialDirectory = _project.ProjectDirectory };
        if (picker.ShowDialog(this) != true || !ConfirmChanges())
        {
            return;
        }
        try
        {
            var draft = PosePackDraft.Parse(File.ReadAllText(picker.FileName));
            Files.SetCurrentValue(ListBox.ItemsSourceProperty, null);
            _sources.Clear();
            Author.SetCurrentValue(TextBox.TextProperty, draft.Author);
            PackName.SetCurrentValue(TextBox.TextProperty, draft.Title);
            Category.SetCurrentValue(TextBox.TextProperty, draft.Category);
            Yaml.SetCurrentValue(CheckBox.IsCheckedProperty, draft.Yaml);
            Lua.SetCurrentValue(CheckBox.IsCheckedProperty, draft.Lua);
            Xl.SetCurrentValue(CheckBox.IsCheckedProperty, draft.ArchiveXL);
            Localize.SetCurrentValue(CheckBox.IsCheckedProperty, draft.Localization);
            LocPath.SetCurrentValue(TextBox.TextProperty, draft.LocalizationPath);
            PoseNames.SetCurrentValue(CheckBox.IsCheckedProperty, draft.PoseNames);
            CategoryKey.SetCurrentValue(TextBox.TextProperty, draft.CategoryKey ?? PosePack.LegacyCategoryKey(draft.Author, draft.Title));
            SplitCategories.SetCurrentValue(CheckBox.IsCheckedProperty, draft.SplitCategories);
            LegacyNpc.SetCurrentValue(CheckBox.IsCheckedProperty, draft.LegacyNpc);
            foreach (var source in draft.Sources)
            {
                _sources.Add(source);
            }
            Filter.SetCurrentValue(TextBox.TextProperty, "");
            RefreshProjectAnimations();
            _draftPath = picker.FileName;
            DraftName.SetCurrentValue(TextBlock.TextProperty, _draftPath);
            _saved = Snapshot();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private sealed class AnimationRow(string path, PoseSource source, bool missing) : System.ComponentModel.INotifyPropertyChanged
    {
        public string Path { get; } = path;
        public PoseSource Source { get; private set; } = source;
        public bool Excluded => Source is { Included: false };
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

        public void Update(PoseSource value, bool include)
        {
            value.Included = include;
            if (Source != value)
            {
                Source = value;
                PropertyChanged?.Invoke(this, new(nameof(Source)));
            }
            PropertyChanged?.Invoke(this, new(nameof(Included)));
            PropertyChanged?.Invoke(this, new(nameof(Excluded)));
        }
        public bool Included => Source?.Included == true;
        public bool Missing { get; } = missing;
        public string Label => Missing ? $"[Missing] {Path}" : Path;
    }

    private void FilterChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (Files != null)
        {
            Files.Items.Filter = item => item is AnimationRow row &&
                row.Label.Contains(Filter.Text.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    private void RefreshFiles(object sender, RoutedEventArgs e) => RefreshProjectAnimations();

    private void RefreshProjectAnimations()
    {
        try
        {
            var current = (Files.SelectedItem as AnimationRow)?.Source;
            var archive = _project.ModDirectory;
            var paths = Directory.EnumerateFiles(archive, "*.anims", SearchOption.AllDirectories)
                .Select(file => PoseSource.ArchiveAnimationPath(archive, file))
                .Where(path => path.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rows = new List<AnimationRow>();
            foreach (var source in _sources)
            {
                var path = source.DepotPath.Replace('/', '\\');
                var missing = !paths.Remove(path);
                rows.Add(new AnimationRow(path.Length == 0 ? source.FileName : path, source, missing));
            }
            rows.AddRange(paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => new AnimationRow(path, null, false)));
            Files.SetCurrentValue(ListBox.ItemsSourceProperty, rows);
            ApplyFilter();
            var visible = Files.Items.OfType<AnimationRow>();
            Files.SetCurrentValue(ListBox.SelectedItemProperty,
                visible.FirstOrDefault(row => current != null && row.Source == current) ??
                visible.FirstOrDefault(row => row.Included));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void SelectSet(object sender, SelectionChangedEventArgs e)
    {
        if (Files.SelectedItem is AnimationRow { Source: null } row)
        {
            await LoadSet(row, false);
        }
    }

    private async void ToggleSet(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: AnimationRow row } box)
        {
            await LoadSet(row, box.IsChecked == true);
            box.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
        }
    }

    private async Task LoadSet(AnimationRow row, bool include)
    {
        try
        {
            if (!CommitEdits())
            {
                return;
            }

            var source = row.Source;
            if (source == null)
            {
                var parser = Locator.Current.GetService<Red4ParserService>();
                var archive = _project.ModDirectory;
                SetCurrentValue(IsEnabledProperty, false);
                var raw = _project.RawDirectory;
                source = await Task.Run(() =>
                {
                    var file = Path.Combine(archive, row.Path);
                    var loaded = PoseSource.Read(file, archive, parser);
                    WolvenKit.App.Helpers.CaptureItems.Apply(
                        WolvenKit.App.Helpers.CaptureItems.MetadataPath(raw, loaded.DepotPath), file, loaded);
                    return loaded;
                });
                if (!IsVisible)
                {
                    return;
                }
                source.BeginPreview();
                _sources.Add(source);
            }
            row.Update(source, include);
            UpdateSuggestedPath();
        }
        catch (Exception ex)
        {
            if (Files.SelectedItem == row)
            {
                Files.SetCurrentValue(ListBox.SelectedItemProperty, null);
            }
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SetCurrentValue(IsEnabledProperty, true);
        }
    }

    private void SelectAllClips(object sender, RoutedEventArgs e) => SetSelection(true);
    private void SelectNone(object sender, RoutedEventArgs e) => SetSelection(false);

    private void ApplyPropToAll(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItem is not AnimationRow { Source: PoseSource source } || !CommitEdits()) return;
        var value = BulkProp.Text.Trim();
        if (!PoseClip.IsValidProp(value))
        {
            MessageBox.Show(this, "Choose or enter a POSE_* configuration or Items.* ID.", Title);
            BulkProp.Focus();
            return;
        }

        if (MessageBox.Show(this,
                $"Set Prop / config to {value} for all {source.Clips.Count} poses in {source.FileName}?\n" +
                "This includes unchecked rows. Item slots will stay unchanged.",
                "Apply to all", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        source.ApplyPropToAll(value);
    }

    private void FormatLabels(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItem is AnimationRow { Source: PoseSource source } && CommitEdits())
        {
            foreach (var clip in source.Clips)
            {
                clip.FormatOriginalLabel();
            }
            Rows.Items.Refresh();
        }
    }

    private void SetSelection(bool include)
    {
        if (Files.SelectedItem is AnimationRow { Source: PoseSource source } && CommitEdits())
        {
            foreach (var clip in source.Clips)
            {
                clip.Include = include;
            }
            Rows.Items.Refresh();
            UpdateSuggestedPath();
        }
    }

    private bool CommitEdits() => Rows.CommitEdit(DataGridEditingUnit.Cell, true) &&
                                  Rows.CommitEdit(DataGridEditingUnit.Row, true);

    private void Save(object sender, RoutedEventArgs e)
    {
        if (!CommitEdits())
        {
            return;
        }
        try
        {
            if (Files.ItemsSource is not IEnumerable<AnimationRow> rows ||
                rows.Any(row => row.Included && (row.Missing || !File.Exists(Path.Combine(_project.ModDirectory, row.Path)))))
            {
                throw new InvalidDataException("Restore missing .anims files and refresh the list, or uncheck them before generating.");
            }
            var pack = new PosePack(Author.Text.Trim(), PackName.Text.Trim(), Category.Text.Trim(), _sources);
            var output = new Dictionary<string, byte[]>();
            var localization = Localize.IsChecked == true ? new PoseLocalization(PoseNames.IsChecked == true) : null;
            if (localization != null && (Yaml.IsChecked != true || Xl.IsChecked != true))
            {
                throw new InvalidDataException("Select Photo Mode YAML and ArchiveXL to generate localization.");
            }
            if (LegacyNpc.IsChecked == true && (Xl.IsChecked != true ||
                !_sources.Any(s => s.Included && (s.ManAverage || s.WomanAverage) && s.Clips.Any(c => c.Include))))
            {
                throw new InvalidDataException("Legacy NPC compatibility requires ArchiveXL and a selected Man Average or Woman Average set.");
            }
            var locPath = localization == null ? null : pack.LocalizationPath(LocPath.Text);
            var changed = new List<string>();
            if (Yaml.IsChecked == true)
            {
                output.Add(Path.Combine(_project.GetResourceTweakDirectory(), pack.FileStem + ".yaml"), Encoding.UTF8.GetBytes(pack.PhotoMode(
                    localization, SplitCategories.IsChecked == true,
                    string.IsNullOrWhiteSpace(CategoryKey.Text) ? SuggestedKey.Text : CategoryKey.Text)));
            }
            if (Xl.IsChecked == true)
            {
                output.Add(Path.Combine(_project.ResourcesDirectory, pack.FileStem + ".xl"), Encoding.UTF8.GetBytes(
                    pack.ArchiveXL(locPath, LegacyNpc.IsChecked == true)));
            }
            if (localization != null)
            {
                var target = Path.Combine(_project.ModDirectory, locPath);
                output.Add(target, localization.Merge(File.Exists(target) ? File.ReadAllBytes(target) : null, out changed));
            }
            if (Lua.IsChecked == true)
            {
                var lua = pack.WorldBuilder();
                output.Add(Path.Combine(_project.ResourcesDirectory, "bin", "x64", "plugins", "cyber_engine_tweaks", "mods", "entSpawner", "data", "poses", pack.FileStem + ".lua"), Encoding.UTF8.GetBytes(lua));
            }
            if (output.Count == 0)
            {
                throw new InvalidDataException("Select at least one output format.");
            }

            var existing = output.Keys.Where(File.Exists).ToList();
            var changes = changed.Count == 0 ? "" :
                $"\n\nUpdate {changed.Count} existing localization key(s):\n" + string.Join("\n", changed.Take(6)) +
                (changed.Count > 6 ? "\n…" : "");
            if (sender == PreviewFiles)
            {
                var paths = output.Keys.Select(path =>
                    $"{(existing.Contains(path) ? "Update" : "Create")}  {Path.GetRelativePath(_project.ProjectDirectory, path)}");
                MessageBox.Show(this, string.Join("\n", paths) + changes, "Output preview");
                return;
            }
            if (existing.Count > 0 && MessageBox.Show(this,
                    "Replace these files?\n" + string.Join("\n", existing) + changes, Title, MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                return;
            }
            foreach (var (path, content) in output)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temp, content);
                    File.Move(temp, path, true);
                }
                finally
                {
                    File.Delete(temp);
                }
            }
            MessageBox.Show(this, "Generated files\n" + string.Join("\n", output.Keys), Title);

        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}

public sealed class PoseIdConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is not [string author, string pack, string group, string animation, bool split, bool npcs,
            bool woman, bool man, bool big, bool massive, bool cat])
        {
            return "";
        }
        var id = PosePack.PoseId(author.Trim(), pack.Trim(), group, animation);
        if (!split)
        {
            return id;
        }
        var rigs = new[] { ("Female", woman), ("Male", man), ("Man Big", big && npcs),
            ("Massive", massive && npcs), ("Cat", cat && npcs) };
        return string.Join(", ", rigs.Where(r => r.Item2).Select(r => id + PosePack.RigSuffix(r.Item1)));
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
