using System.Linq;
using System.Windows.Controls;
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
            WolvenKit.Helpers.SearchInput.Bind(QueryBar);
            WolvenKit.Helpers.SearchInput.Bind(RecordTypeFilter);

            this.WhenActivated(disposables =>
            {
                Context.LoadTweakDB();
            });
        }

        // the records selected, for the context menu actions on several at once
        private void RecordsList_OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
            Context.SelectedRecordEntries = RecordsList.SelectedItems.OfType<TweakBrowserViewModel.TweakEntry>().ToList();
    }
}
