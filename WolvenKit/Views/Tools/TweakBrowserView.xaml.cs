using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ReactiveUI;
using WolvenKit.App.ViewModels.Tools;

namespace WolvenKit.Views.Tools
{
    /// <summary>
    /// Interaction logic for TweakBrowserView.xaml
    /// </summary>
    public partial class TweakBrowserView : ReactiveUserControl<TweakBrowserViewModel>
    {
        public TweakBrowserViewModel Context => (TweakBrowserViewModel)DataContext;

        public TweakBrowserView()
        {
            InitializeComponent();

            this.WhenActivated(disposables =>
            {
                Context.LoadTweakDB();
            });
        }

        // the records selected, for the context menu actions on several at once
        private void RecordsList_OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
            Context.SelectedRecordEntries = RecordsList.SelectedItems.OfType<TweakBrowserViewModel.TweakEntry>().ToList();

        private void TextBox_KeyEnterUpdate(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                var tBox = (TextBox)sender;
                var prop = TextBox.TextProperty;

                BindingOperations.GetBindingExpression(tBox, prop)?.UpdateSource();
            }
        }
    }
}
