using System.Windows;
using ReactiveUI;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.App.ViewModels.Dialogs;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using WolvenKit.Common.Services;

namespace WolvenKit.Views.Dialogs.Windows;

public partial class AddArchiveXlWeaponDialog : IViewFor<AddArchiveXlWeaponDialogViewModel>
{
    public AddArchiveXlWeaponDialog(Cp77Project currentProject, ITweakDBService argsTweakDBService)
    {
        InitializeComponent();

        ViewModel = new AddArchiveXlWeaponDialogViewModel(currentProject, argsTweakDBService);
        DataContext = ViewModel;

        Owner = Application.Current.MainWindow;

        this.WhenActivated(disposables =>
        {
            // this.Bind(ViewModel,
            //         x => x.ItemName,
            //         x => x.ItemNameTextBox.Text)
            //     .DisposeWith(disposables);
            //
            // ItemSubtypeControl.SetCurrentValue(IsEnabledProperty, false);
            // EquipmentExControl.SetCurrentValue(IsEnabledProperty, false);
        });
    }

    public bool? ShowDialog(Window owner)
    {
        Owner = owner;
        return ShowDialog();
    }

    private async void OnContentRendered(object sender, System.EventArgs e)
    {
        ContentRendered -= OnContentRendered;
        await ViewModel.LoadAllPresetsCommand.ExecuteAsync(null);
    }


    public AddArchiveXlWeaponDialogViewModel ViewModel { get; set; }
    object IViewFor.ViewModel { get => ViewModel; set => ViewModel = (AddArchiveXlWeaponDialogViewModel)value; }


    // Custom filter implementation as klepped from https://stackoverflow.com/a/48211059, thanks Oceans
    private void ComboBox_KeyUp(object sender, KeyEventArgs e)
    {
        var combobox = (ComboBox)sender;
        if (combobox.Template.FindName("PART_EditableTextBox", combobox) is not TextBox ctb
            || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
            || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
            || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            return;
        }

        var caretPos = ctb.CaretIndex;
        combobox.IsDropDownOpen = true;

        var itemsViewOriginal = (CollectionView)CollectionViewSource.GetDefaultView(combobox.Items);

        itemsViewOriginal.Filter = o =>
            string.IsNullOrEmpty(combobox.Text) || o.ToString()?.StartsWith(combobox.Text, true, null) == true;

        itemsViewOriginal.Refresh();
        ctb.CaretIndex = caretPos;
    }

    private void Appearances_OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        ViewModel?.ClearDefaultAppearance();

    private void Appearances_OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        ViewModel?.RestoreDefaultAppearance();

    private void Combobox_FocusGained(object sender, RoutedEventArgs e) =>
        ((ComboBox)sender).SetCurrentValue(ComboBox.IsDropDownOpenProperty, true);

    private void Combobox_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ComboBox combobox || combobox.IsDropDownOpen)
        {
            return;
        }

        combobox.SetCurrentValue(ComboBox.IsDropDownOpenProperty, !combobox.IsDropDownOpen);
    }
}
