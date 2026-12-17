using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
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
        Files.ItemsSource = _sources;
        ReloadConfigs(this, new RoutedEventArgs());
        _saved = Snapshot();
        Closing += (_, args) => args.Cancel = !ConfirmChanges();
    }

    private string _draftPath;
    private string _saved;
    private const string DraftFilter = "Pose pack draft (*.posepack.json)|*.posepack.json";

    private string Snapshot() => new PosePackDraft(Author.Text, PackName.Text, Category.Text, _sources.ToList(),
        Yaml.IsChecked == true, Lua.IsChecked == true, Xl.IsChecked == true).Serialize();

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
        return MessageBox.Show(this, "Save your pose pack draft before continuing?", Title,
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes) switch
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
            _sources.Clear();
            Author.SetCurrentValue(TextBox.TextProperty, draft.Author);
            PackName.SetCurrentValue(TextBox.TextProperty, draft.Title);
            Category.SetCurrentValue(TextBox.TextProperty, draft.Category);
            Yaml.SetCurrentValue(CheckBox.IsCheckedProperty, draft.Yaml);
            Lua.SetCurrentValue(CheckBox.IsCheckedProperty, draft.Lua);
            Xl.SetCurrentValue(CheckBox.IsCheckedProperty, draft.ArchiveXL);
            foreach (var source in draft.Sources)
            {
                _sources.Add(source);
            }
            Files.SetCurrentValue(ComboBox.SelectedIndexProperty, _sources.Count > 0 ? 0 : -1);
            _draftPath = picker.FileName;
            DraftName.SetCurrentValue(TextBlock.TextProperty, _draftPath);
            _saved = Snapshot();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void AddFiles(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            InitialDirectory = _project.ModDirectory,
            Filter = "Animation sets (*.anims, *.glb)|*.anims;*.glb",
            Multiselect = true
        };
        if (picker.ShowDialog(this) != true)
        {
            return;
        }

        var parser = Locator.Current.GetService<Red4ParserService>();
        var archive = _project.ModDirectory;
        var errors = new List<string>();
        SetCurrentValue(IsEnabledProperty, false);
        try
        {
            foreach (var file in picker.FileNames)
            {
                try
                {
                    var source = await Task.Run(() => PoseSource.Read(file, archive, parser));
                    if (!IsVisible)
                    {
                        return;
                    }
                    _sources.Add(source);
                    Files.SetCurrentValue(ComboBox.SelectedItemProperty, source);
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(file)} — {ex.Message}");
                }
            }
        }
        finally
        {
            SetCurrentValue(IsEnabledProperty, true);
        }
        if (errors.Count > 0 && IsVisible)
        {
            MessageBox.Show(this, string.Join(Environment.NewLine, errors), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RemoveFile(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItem is PoseSource source)
        {
            _sources.Remove(source);
            Files.SetCurrentValue(ComboBox.SelectedIndexProperty, _sources.Count - 1);
        }
    }

    private void SelectAllClips(object sender, RoutedEventArgs e) => SetSelection(true);
    private void SelectNone(object sender, RoutedEventArgs e) => SetSelection(false);

    private void SetSelection(bool include)
    {
        if (Files.SelectedItem is PoseSource source && CommitEdits())
        {
            foreach (var clip in source.Clips)
            {
                clip.Include = include;
            }
            Rows.Items.Refresh();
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
            var pack = new PosePack(Author.Text.Trim(), PackName.Text.Trim(), Category.Text.Trim(), _sources);
            var output = new Dictionary<string, string>();
            if (Yaml.IsChecked == true)
            {
                output.Add(Path.Combine(_project.GetResourceTweakDirectory(), pack.FileStem + ".yaml"), pack.PhotoMode());
            }
            if (Xl.IsChecked == true)
            {
                output.Add(Path.Combine(_project.ResourcesDirectory, pack.FileStem + ".xl"), pack.ArchiveXL());
            }
            if (Lua.IsChecked == true)
            {
                var lua = pack.WorldBuilder();
                output.Add(Path.Combine(_project.GetResourceCETDirectory(), "entSpawner", "data", "poses", pack.FileStem + ".lua"), lua);
            }
            if (output.Count == 0)
            {
                throw new InvalidDataException("Select at least one output format.");
            }

            var existing = output.Keys.Where(File.Exists).ToList();
            if (existing.Count > 0 && MessageBox.Show(this,
                    "Replace these files?\n" + string.Join("\n", existing), Title, MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                return;
            }
            foreach (var (path, content) in output)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, content);
            }
            MessageBox.Show(this, "Generated files\n" + string.Join("\n", output.Keys), Title);

        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
