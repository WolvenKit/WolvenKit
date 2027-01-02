using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using CommunityToolkit.Mvvm.ComponentModel;

namespace WolvenKit.App.Models;
public class LaunchProfile
{
    [Category("Build and Install")]
    [Display(Name = "Create Backup of previous build")]
    public bool CreateBackup { get; set; }

    [Category("Build and Install")]
    [Display(Name = "Create zip file")]
    public bool CreateZipFile { get; set; }

    [Category("Build and Install")]
    [Display(Name = "Install to Game directory")]
    public bool Install { get; set; }

    // installsound files
    // install tweak files
    // install script files

    [Category("Build and Install")]
    [Display(Name = "Clean before build to prevent errors?")]
    public bool CleanAll { get; set; } = true;

    [Category("Build and Install")]
    [Display(Name = "Clean after build to save disk space?")]
    public bool CleanAllPostBuild { get; set; } = false;

    /// <summary>
    /// Pack as REDMod
    /// </summary>
    [Category("Bundle: REDmod")]
    [Display(Name = "Pack as REDmod")]
    public bool IsRedmod { get; set; }

    /// <summary>
    /// Install as REDMod
    /// </summary>
    [Category("Install: REDmod")]
    [Display(Name = "Install as REDmod")]
    public bool DeployWithRedmod { get; set; }

    [Category("Game Launch")]
    [Display(Name = "Close running game?")]
    public bool CloseGame { get; set; } = false;

    [Category("Game Launch")]
    [Display(Name = "Launch Game")]
    public bool LaunchGame { get; set; }

    private bool _loadLastSave;
    [Category("Game Launch")]
    [Display(Name = "Load last savegame")]
    public bool LoadLastSave
    {
        get => _loadLastSave;
        set
        {
            if (value)
            {
                LoadSaveName = null;
            }

            _loadLastSave = value;
        }
    }

    private string? _loadSaveName;
    [Category("Game Launch")]
    [Display(Name = "Load specific savegame")]
    public string? LoadSaveName
    {
        get => _loadSaveName;
        set
        {
            if (value is not null)
            {
                LoadLastSave = false;
            }

            _loadSaveName = value;
        }
    }

    [Category("Game Launch")]
    [Display(Name = "Game Commandline Arguments")]
    public string? GameArguments { get; set; }

    /// <summary>
    /// Install as REDMod
    /// </summary>
    [Category("Publish")]
    [Display(Name = "Publish on mod.io")]
    public bool PublishOnModIo { get; set; }

    [property: Browsable(false)] public int? Order { get; set; }

    internal LaunchProfile Copy() => (LaunchProfile)MemberwiseClone();

    public void SwitchPosition(LaunchProfile otherProfile) => (Order, otherProfile.Order) = (otherProfile.Order, Order);

    public event PropertyChangedEventHandler? PropertyChanged;

    protected virtual void OnPropertyChanged(string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
