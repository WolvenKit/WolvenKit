using System.Reactive.Disposables;
using ReactiveUI;
using Splat;
using WolvenKit.App.ViewModels.HomePage.Pages;


namespace WolvenKit.Views.HomePage.Pages
{
    /// <summary>
    /// Interaction logic for PluginsToolView.xaml
    /// </summary>
    public partial class PluginsToolView : ReactiveUserControl<PluginsToolViewModel>
    {
        public PluginsToolView() : this(Locator.Current.GetService<PluginsToolViewModel>()) { }

        internal PluginsToolView(PluginsToolViewModel viewModel)
        {
            InitializeComponent();

            ViewModel = viewModel;
            DataContext = ViewModel;

            this.WhenActivated(disposables => this.BindCommand(ViewModel,
                    viewModel => viewModel.SyncCommand,
                    view => view.CheckButton).DisposeWith(disposables));
        }
    }
}
