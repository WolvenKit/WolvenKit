using System.Windows.Threading;
using System.Windows.Media;
using WolvenKit.App.Services.Themes;
using System.Reactive.Disposables;
using System.Windows;
using System.Windows.Controls;
using ReactiveUI;
using Splat;
using WolvenKit.App.Extensions;
using WolvenKit.App.Services;
using WolvenKit.App.ViewModels.HomePage;
using WolvenKit.App.ViewModels.HomePage.Pages;
using WolvenKit.App.ViewModels.Shell;
using WolvenKit.Views.Shell;

namespace WolvenKit.Views.HomePage
{
    public partial class HomePageView : IThemeAware
    {
        public HomePageView()
        {
            InitializeComponent();
            Locator.Current.GetService<IThemeService>()?.Register(this);
            IsVisibleChanged += (_, _) => QueueThemeRefresh();

            this.WhenActivated(disposables =>
            {
                this.Bind(ViewModel,
                        viewmodel => viewmodel.SelectedIndex,
                        view => view.HomeTabs.SelectedIndex)
                    .DisposeWith(disposables);

                this.BindCommand(ViewModel,
                        viewModel => viewModel.CloseHomePageCommand,
                        view => view.ToEditorButton)
                    .DisposeWith(disposables);
                this.BindCommand(ViewModel,
                        viewModel => viewModel.CheckForUpdatesCommand,
                        view => view.CheckForUpdateButton)
                    .DisposeWith(disposables);
            });

        }

        private bool _themePending;
        private bool _themeQueued;

        void IThemeAware.OnThemeChanged()
        {
            _themePending = true;
            QueueThemeRefresh();
        }

        // Inactive tab content is detached from the selected content presenter.
        // Measure it once it is attached again, including the skinned child controls.
        private static void RefreshWhenLoaded(FrameworkElement page)
        {
            page.Loaded -= OnPageLoaded;
            if (page.IsLoaded)
            {
                InvalidatePage(page);
            }
            else
            {
                page.Loaded += OnPageLoaded;
            }
        }

        private static void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            var page = (FrameworkElement)sender;
            page.Loaded -= OnPageLoaded;
            InvalidatePage(page);
        }

        private static void InvalidatePage(DependencyObject node)
        {
            if (node is UIElement element)
            {
                element.InvalidateMeasure();
                element.InvalidateVisual();
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                InvalidatePage(VisualTreeHelper.GetChild(node, i));
            }
        }

        private void QueueThemeRefresh()
        {
            if (!_themePending || _themeQueued || !IsVisible) return;
            _themeQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new System.Action(() =>
            {
                _themeQueued = false;
                if (!IsVisible) return;
                _themePending = false;

                // Keep TabControl.SelectedContent stable while rebuilding the skinned controls.
                // Reuse the transient view models so filters and service subscriptions survive.
                if (WelcomeHost.Child is Pages.WelcomePageView welcome)
                    WelcomeHost.Child = new Pages.WelcomePageView(welcome.ViewModel);
                if (PluginsHost.Child is Pages.PluginsToolView plugins)
                    PluginsHost.Child = new Pages.PluginsToolView(plugins.ViewModel);

                foreach (TabItem tab in HomeTabs.Items)
                {
                    if (tab.Content is FrameworkElement page) RefreshWhenLoaded(page);
                }
            }));
        }

        private void Grid_MouseLeftButtonDown_1(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);

            if (!e.Handled)
            {
                var mainWindow = (MainView)Locator.Current.GetService<IViewFor<AppViewModel>>();
                mainWindow?.DragMove();
            }
        }

        private void Grid_MouseLeftButtonDown_2(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2)
            {
                base.OnMouseLeftButtonDown(e);
                var mainWindow = (MainView)Locator.Current.GetService<IViewFor<AppViewModel>>();
                mainWindow?.DragMove();
            }
        }

        //private void PluginsPageTab_Selected(object sender, RoutedEventArgs e)
        //{
        //    if (sender is TabItem tab && tab.Content is Pages.PluginsToolView view && view.DataContext is PluginsToolViewModel vm)
        //    {
        //        //vm.ReloadCommand.SafeExecute();
        //    }
        //}
    }
}
