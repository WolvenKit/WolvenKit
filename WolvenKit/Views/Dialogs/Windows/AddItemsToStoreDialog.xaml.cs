using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Windows;
using System.Windows.Input;
using ReactiveUI;
using WolvenKit.App.Models.ProjectManagement.Project;
using WolvenKit.App.Services;
using WolvenKit.App.ViewModels.Dialogs;
using WolvenKit.Core;
using Window = System.Windows.Window;

namespace WolvenKit.Views.Dialogs.Windows
{
    public partial class AddItemsToStoreDialog : IViewFor<AddItemsToStoreDialogViewModel>
    {
        private static string s_lastYamlFile = string.Empty;
        private static string s_lastRedsFile = string.Empty;
        private static readonly List<string> s_lastItemCodes = [];
        private static bool s_rememberValues = false;
        private static bool s_selfUpdating = true;


        public AddItemsToStoreDialog(Cp77Project project, ISettingsManager settings,
            Func<List<string>> generateItemCodes)
        {
            InitializeComponent();

            // s_lastItemCodes is empty unless the user ticked "Remember values"
            ViewModel = new AddItemsToStoreDialogViewModel(project, settings, [.. s_lastItemCodes], generateItemCodes,
                s_rememberValues, s_lastYamlFile, s_lastRedsFile, s_selfUpdating);

            DataContext = ViewModel;

            Owner = Application.Current.MainWindow;

            this.WhenActivated(disposables =>
            {
                this.Bind(ViewModel,
                        x => x.YamlFiles,
                        x => x.YamlDropdownMenu.Options)
                    .DisposeWith(disposables);
                this.Bind(ViewModel,
                        x => x.YamlPath,
                        x => x.YamlDropdownMenu.SelectedOption)
                    .DisposeWith(disposables);
                this.OneWayBind(ViewModel,
                        x => x.YamlDropdownLabel,
                        x => x.YamlDropdownMenu.Label)
                    .DisposeWith(disposables);

                // The .reds dropdown isn't necessary for the self-updating approach
                this.WhenAnyValue(x => x.ViewModel.UseSelfUpdatingAtelierStore)
                    .Select(selfUpdate => selfUpdate ? Visibility.Collapsed : Visibility.Visible)
                    .BindTo(this, x => x.RedsDropdownMenu.Visibility)
                    .DisposeWith(disposables);

                this.Bind(ViewModel,
                        x => x.RedsFiles,
                        x => x.RedsDropdownMenu.Options)
                    .DisposeWith(disposables);
                this.Bind(ViewModel,
                        x => x.RedsPath,
                        x => x.RedsDropdownMenu.SelectedOption)
                    .DisposeWith(disposables);

                this.Bind(ViewModel,
                        x => x.RememberValues,
                        x => x.RememberValuesCheckbox.IsChecked)
                    .DisposeWith(disposables);

                this.Bind(ViewModel,
                        x => x.UseSelfUpdatingAtelierStore,
                        x => x.UseSelfUpdatingAtelierStoreCheckbox.IsChecked)
                    .DisposeWith(disposables);

                #region validation

                this.WhenAnyValue(x => x.ItemCodesTextBox.Text)
                    .Select(_ => ViewModel?.CanSave())
                    .BindTo(this, x => x.ViewModel.IsFinishEnabled);

                this.WhenAnyValue(x => x.RedsDropdownMenu.SelectedOption)
                    .Select(_ => ViewModel?.CanSave())
                    .BindTo(this, x => x.ViewModel.IsFinishEnabled);

                this.WhenAnyValue(x => x.YamlDropdownMenu.SelectedOption)
                    .Select(_ => ViewModel?.CanSave())
                    .BindTo(this, x => x.ViewModel.IsFinishEnabled);

                #endregion
            });
        }

        public AddItemsToStoreDialogViewModel ViewModel { get; set; }
        object IViewFor.ViewModel { get => ViewModel; set => ViewModel = (AddItemsToStoreDialogViewModel)value; }

        public bool? ShowDialog(Window owner)
        {
            Owner = owner;
            return ShowDialog();
        }

        private void CloseDialogue(bool result)
        {
            SaveDefaultValues();
            DialogResult = result;
            Close();
        }

        private void WizardControl_OnFinish(object _, RoutedEventArgs e) => SaveDefaultValues();

        private void WizardControl_OnHelp(object _, RoutedEventArgs e)
        {
            var ps = new ProcessStartInfo(WikiLinks.AtelierStore) { UseShellExecute = true, Verb = "open" };
            Process.Start(ps);
        }

        private void SaveDefaultValues()
        {
            if (ViewModel is not AddItemsToStoreDialogViewModel vm)
            {
                return;
            }

            s_rememberValues = vm.RememberValues;
            s_lastItemCodes.Clear();

            if (!vm.RememberValues)
            {
                s_lastRedsFile = null;
                s_lastYamlFile = null;
                s_selfUpdating = true;
                return;
            }

            s_lastRedsFile = vm.RedsPath;
            s_lastYamlFile = vm.YamlPath;
            s_selfUpdating = vm.UseSelfUpdatingAtelierStore;
            s_lastItemCodes.AddRange(vm.ItemCodes);
        }

        private void OnWizardKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape)
            {
                return;
            }

            if (ViewModel is { } vm)
            {
                vm.ItemCodes.Clear();
            }

            CloseDialogue(false);
        }

        private void GenerateFromModButton_Click(object sender, RoutedEventArgs e) =>
            ViewModel?.AddGeneratedItemCodes();
    }
}
