using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Runtime.Intrinsics.Arm;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml;
using ReactiveUI;
using Splat;
using Syncfusion.Windows.Tools.Controls;
using WolvenKit.App.Helpers;
using WolvenKit.App.Models.Docking;
using WolvenKit.App.Services;
using WolvenKit.App.ViewModels;
using WolvenKit.App.ViewModels.Documents;
using WolvenKit.App.ViewModels.Shell;
using WolvenKit.App.ViewModels.Tools;
using WolvenKit.Core.Interfaces;
using WolvenKit.Functionality.Layout;
using WolvenKit.Views.GraphEditor;
using DockState = WolvenKit.App.Models.Docking.DockState;

namespace WolvenKit.Views.Shell
{
    //https://github.com/SyncfusionExamples/working-with-wpf-docking-manager-and-mvvm

    /// <summary>
    /// Interaction logic for DockingAdapter.xaml
    /// </summary>
    public partial class DockingAdapter : UserControl, WolvenKit.App.Services.Themes.IThemeAware
    {
        private readonly ILoggerService _logger;

        private AppViewModel _viewModel;
        private Window _mainWindow;
        private bool _stateChanged;
        private bool _isLayoutLoaded;

        /// <summary>
        /// True while a layout is being restored. Suppresses any save so the transient state Syncfusion builds
        /// mid-LoadDockState cannot overwrite the user's real layout.
        /// </summary>
        private bool _suppressSaveLayout;

        private readonly bool _debuggingLayouts = false;

        public DockingAdapter()
        {
            _logger = Locator.Current.GetService<ILoggerService>();

            InitializeComponent();
            G_Dock = this;

            _viewModel = DataContext as AppViewModel ?? Locator.Current.GetService<AppViewModel>();

            if (_viewModel is not null)
            {
                _viewModel.OnAppLoaded += (_, _) => LoadLayoutFromProject();
            }

            if (Locator.Current.GetService<WolvenKit.App.Services.Themes.IThemeService>() is { } themeService)
            {
                themeService.Register(this);
            }

            if (!s_headerHandlerRegistered)
            {
                s_headerHandlerRegistered = true;
                EventManager.RegisterClassHandler(typeof(DockHeaderPresenter), LoadedEvent,
                    new RoutedEventHandler((sender, _) => G_Dock?.UseOwnCloseButtonTemplate(sender as DependencyObject)));
                // a panel that is closed and opened again keeps its header, but its close button is loaded again
                // with the Syncfusion template
                EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Primitives.ToggleButton), LoadedEvent,
                    new RoutedEventHandler((sender, _) => G_Dock?.OnToggleButtonLoaded(sender as System.Windows.Controls.Primitives.ToggleButton)));
                // the same tab brushes as after a switch, from the start (Syncfusion's own values otherwise)
                EventManager.RegisterClassHandler(typeof(TabControlExt), LoadedEvent,
                    new RoutedEventHandler((sender, _) => UseThemeTabBrushes(sender as TabControlExt)));
                EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ContextMenu), System.Windows.Controls.ContextMenu.OpenedEvent,
                    new RoutedEventHandler((sender, _) => G_Dock?.OnContextMenuOpened(sender as System.Windows.Controls.ContextMenu)));
                EventManager.RegisterClassHandler(typeof(TabItemExt), ContextMenuService.ContextMenuOpeningEvent,
                    new ContextMenuEventHandler(OnTabContextMenuOpening));
            }
        }

        /// <summary>
        /// The document tab styles are based on Syncfusion styles that were resolved when this view was loaded.
        /// Their templates hold the colors of that time (StaticResource), e.g. the background of a selected tab
        /// whose document is not active. After a theme switch, rebase ours on freshly loaded Syncfusion styles.
        /// </summary>
        void WolvenKit.App.Services.Themes.IThemeAware.OnThemeChanged()
        {
            var fresh = WolvenKit.Helpers.SyncfusionFreshStyles.Load(WolvenKit.Helpers.SyncfusionFreshStyles.DockingManagerStyles, _logger);
            PART_DockingManager.SetCurrentValue(DockingManager.DocumentTabItemStyleProperty,
                Rebase((Style)PART_DockingManager.GetValue(DockingManager.DocumentTabItemStyleProperty), fresh, "SyncfusionDocumentTabItemExtStyle"));
            PART_DockingManager.SetCurrentValue(DockingManager.DocumentTabControlStyleProperty,
                Rebase((Style)PART_DockingManager.GetValue(DockingManager.DocumentTabControlStyleProperty), fresh, "SyncfusionDocumentTabControlExtStyle"));

            // after the skin was re-applied (it runs synchronously on the same switch)
            Dispatcher.BeginInvoke(RenewHeaderButtonTemplates, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        private static bool s_headerHandlerRegistered;
        private bool _headerButtonsLogged;

        /// <summary>
        /// The close button in a panel header doesn't use CloseButtonTemplate: the Syncfusion header template gives
        /// it its own template (accent square on hover, its own colors, the active panel's one differs from the
        /// buttons next to it). Give it ours, like the menu and pin buttons. A local value, so the header's
        /// triggers don't swap it back.
        /// </summary>
        private void UseOwnCloseButtonTemplate(DependencyObject header)
        {
            if (header is null || PART_DockingManager.TryFindResource("WolvenKitButtonsTemplate") is not ControlTemplate template)
            {
                return;
            }

            var buttons = new List<System.Windows.Controls.Primitives.ToggleButton>();
            CollectToggleButtons(header, buttons);

            if (!_headerButtonsLogged && buttons.Count > 0)
            {
                _headerButtonsLogged = true;
                _logger.Debug($"Themes: panel header buttons: {string.Join(", ", buttons.Select(b => string.IsNullOrEmpty(b.Name) ? "(unnamed)" : b.Name))}");
            }

            foreach (var button in buttons)
            {
                if (!button.Name.Contains("Close", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                SetOwnTemplate(button, template);

                // Syncfusion sets the template again when the panel is shown again (closed and opened, docked
                // back): put ours back whenever it changes
                if (!s_watchedCloseButtons.TryGetValue(button, out _))
                {
                    s_watchedCloseButtons.Add(button, new object());
                    s_templateDescriptor?.AddValueChanged(button, OnCloseButtonTemplateChanged);
                }
            }
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Windows.Controls.Primitives.ToggleButton, object> s_watchedCloseButtons = new();

        private static readonly DependencyPropertyDescriptor s_templateDescriptor =
            DependencyPropertyDescriptor.FromProperty(System.Windows.Controls.Control.TemplateProperty, typeof(System.Windows.Controls.Primitives.ToggleButton));

        private static void OnCloseButtonTemplateChanged(object sender, EventArgs e)
        {
            if (sender is System.Windows.Controls.Primitives.ToggleButton button
                && G_Dock?.PART_DockingManager.TryFindResource("WolvenKitButtonsTemplate") is ControlTemplate template
                && !ReferenceEquals(button.Template, template))
            {
                // after the current change is done
                button.Dispatcher.BeginInvoke(() => SetOwnTemplate(button, template), System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        private static void SetOwnTemplate(System.Windows.Controls.Primitives.ToggleButton button, ControlTemplate template)
        {
            if (!ReferenceEquals(button.Template, template))
            {
#pragma warning disable WPF0041 // a local value on purpose: the header template's own setters must not win
                button.SetValue(System.Windows.Controls.Control.TemplateProperty, template);
#pragma warning restore WPF0041
            }
        }

        private void OnToggleButtonLoaded(System.Windows.Controls.Primitives.ToggleButton button)
        {
            if (button is null || !button.Name.Contains("Close", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // only the close buttons of panel headers
            DependencyObject parent = button;
            for (var depth = 0; depth < 12 && parent is not null; depth++)
            {
                parent = VisualTreeHelper.GetParent(parent);
                if (parent is DockHeaderPresenter header)
                {
                    UseOwnCloseButtonTemplate(header);
                    return;
                }
            }
        }

        private bool _tabListMenuLogged;

        /// <summary>
        /// The items of a tab list menu (arrow next to the Project Explorer tabs) get a style from Syncfusion that
        /// keeps the colors of the theme the menu was created with. Put ours on them whenever the menu opens.
        /// </summary>
        private void OnContextMenuOpened(System.Windows.Controls.ContextMenu menu)
        {
            AddDocumentTabMenuItems(menu);

            if (menu?.PlacementTarget is not DependencyObject target
                || !IsInsideTabControlExt(target)
                || Application.Current?.TryFindResource("WolvenKitTabListMenuItemStyle") is not Style style)
            {
                return;
            }

            var count = 0;
            for (var i = 0; i < menu.Items.Count; i++)
            {
                if ((menu.Items[i] as System.Windows.Controls.MenuItem ?? menu.ItemContainerGenerator.ContainerFromIndex(i) as System.Windows.Controls.MenuItem) is { } item
                    && !ReferenceEquals(item.Style, style))
                {
                    item.Style = style;
                    count++;
                }
            }

            if (!_tabListMenuLogged)
            {
                _tabListMenuLogged = true;
                _logger.Debug($"Themes: tab list menu restyled ({count} of {menu.Items.Count} items).");
            }
        }

        private const string OpenInAssetBrowserTag = "WolvenKitOpenInAssetBrowser";

        /// <summary>
        /// Right click on the tab of an open file: "Open in Asset Browser", as in the Project Explorer.
        /// </summary>
        private void AddDocumentTabMenuItems(System.Windows.Controls.ContextMenu menu)
        {
            if (menu is null || _viewModel is null)
            {
                return;
            }

            var target = menu.PlacementTarget as DependencyObject;
            var tab = target is null ? null : FindTabItem(target);

            // a menu of something inside the tab (property tree, ...) is not the tab's menu
            if (tab is not null && !IsOnTabItself(tab, target))
            {
                return;
            }

            // Only the menu of an open file's tab. Tabs inside a document (the tabs of a file's editor, Properties,
            // ...) belong to tab controls with Syncfusion's tab menu turned off.
            if (tab is not null ? !ShowsTabMenu(tab) && !HasOtherItems(menu) : !HasDocumentTabItems(menu))
            {
                return;
            }

            // the right-clicked tab's document; a tool panel's tab (Asset Browser, ...) gets nothing; the active
            // document if the menu doesn't say which tab it is for
            var pane = tab is null ? null : FindDockElement(tab);
            if (pane is not null and not IDocumentViewModel)
            {
                return;
            }
            var document = pane as IDocumentViewModel ?? ActiveDocument;

            if (menu.ItemsSource is not null)
            {
                return;
            }

            var existing = menu.Items.OfType<System.Windows.Controls.MenuItem>()
                .FirstOrDefault(i => Equals(i.Tag, OpenInAssetBrowserTag));
            var separator = menu.Items.OfType<System.Windows.Controls.Separator>()
                .FirstOrDefault(i => Equals(i.Tag, OpenInAssetBrowserTag));

            if (document is null || !_viewModel.CanShowInAssetBrowser(document))
            {
                // the same menu can open for another tab later
                existing?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
                separator?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
                return;
            }

            if (existing is null)
            {
                existing = new System.Windows.Controls.MenuItem
                {
                    Header = "Open in Asset Browser",
                    Tag = OpenInAssetBrowserTag
                };
                existing.Click += (sender, _) =>
                {
                    if ((sender as FrameworkElement)?.DataContext is IDocumentViewModel clicked)
                    {
                        _viewModel?.ShowInAssetBrowser(clicked);
                    }
                };
                separator = new System.Windows.Controls.Separator { Tag = OpenInAssetBrowserTag };
                menu.Items.Add(separator);
                menu.Items.Add(existing);
            }

            existing.DataContext = document;
            existing.SetCurrentValue(VisibilityProperty, Visibility.Visible);
            separator?.SetCurrentValue(VisibilityProperty, Visibility.Visible);
        }

        /// <summary>
        /// The menu of an open file's tab: it holds Syncfusion's "Close All But This".
        /// </summary>
        private static bool HasDocumentTabItems(System.Windows.Controls.ContextMenu menu)
        {
            foreach (var item in menu.Items)
            {
                var header = (item as HeaderedItemsControl)?.Header ?? item;
                if (header is string text && text.Replace("_", "").Equals("Close All But This", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// The tab control of this tab shows Syncfusion's tab menu (Close, Close All But This, ...).
        /// </summary>
        private static bool ShowsTabMenu(TabItemExt tab) => FindTabControl(tab) is { ShowTabItemContextMenu: true };

        private static TabControlExt FindTabControl(TabItemExt tab)
        {
            if (ItemsControl.ItemsControlFromItemContainer(tab) is TabControlExt owner)
            {
                return owner;
            }

            DependencyObject element = tab;
            for (var depth = 0; depth < 12 && element is not null; depth++)
            {
                if (element is TabControlExt tabControl)
                {
                    return tabControl;
                }
                element = element is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(element)
                    : LogicalTreeHelper.GetParent(element);
            }
            return null;
        }

        /// <summary>
        /// Tabs of tab controls with Syncfusion's tab menu turned off (inside a file's editor, Properties, ...)
        /// still opened an empty menu on right click: don't open it.
        /// </summary>
        private static void OnTabContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (sender is TabItemExt tab
                && IsOnTabItself(tab, e.OriginalSource as DependencyObject)
                && FindTabControl(tab) is not null
                && !ShowsTabMenu(tab)
                && (tab.ContextMenu is null || !HasOtherItems(tab.ContextMenu)))
            {
                e.Handled = true;
            }
        }

        /// <summary>
        /// The right click is on the tab itself (its header). A tab control shows the selected tab's content outside
        /// of the tab item, so an element inside the item is part of the header; the walk stops at a nested tab or menu.
        /// </summary>
        private static bool IsOnTabItself(TabItemExt tab, DependencyObject source)
        {
            for (var depth = 0; depth < 32 && source is not null; depth++)
            {
                if (ReferenceEquals(source, tab))
                {
                    return true;
                }
                if (source is TabItemExt or System.Windows.Controls.Primitives.MenuBase)
                {
                    return false;
                }
                source = source is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(source)
                    : LogicalTreeHelper.GetParent(source);
            }
            return false;
        }

        /// <summary>
        /// The menu shows something besides "Open in Asset Browser".
        /// </summary>
        private static bool HasOtherItems(System.Windows.Controls.ContextMenu menu) =>
            menu.ItemsSource is not null
            || menu.Items.Cast<object>().Any(i =>
                !(i is FrameworkElement element && Equals(element.Tag, OpenInAssetBrowserTag))
                && (i is not UIElement ui || ui.Visibility == Visibility.Visible));

        private static TabItemExt FindTabItem(DependencyObject element)
        {
            for (var depth = 0; depth < 8 && element is not null; depth++)
            {
                if (element is TabItemExt tab)
                {
                    return tab;
                }
                element = element is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(element)
                    : LogicalTreeHelper.GetParent(element);
            }
            return null;
        }

        /// <summary>
        /// The pane (document or tool) of a DockingManager tab: the tab holds the ContentControl this adapter
        /// created for it.
        /// </summary>
        private static IDockElement FindDockElement(TabItemExt tab)
        {
            object content = tab;
            for (var depth = 0; depth < 4 && content is not null; depth++)
            {
                if (content is IDockElement pane)
                {
                    return pane;
                }
                content = (content as ContentControl)?.Content;
            }

            // the tab's header shows the pane: its DataContext (see HeaderTemplate, RedDocumentHeader)
            return FindHeaderPane(tab, 0);
        }

        private static IDockElement FindHeaderPane(DependencyObject element, int depth)
        {
            if (depth > 12)
            {
                return null;
            }

            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            {
                var child = VisualTreeHelper.GetChild(element, i);
                if (child is FrameworkElement { Name: "RedDocumentHeader", DataContext: IDockElement pane })
                {
                    return pane;
                }
                if (child is TabItemExt)
                {
                    continue;
                }
                if (FindHeaderPane(child, depth + 1) is { } found)
                {
                    return found;
                }
            }
            return null;
        }

        private static bool IsInsideTabControlExt(DependencyObject element)
        {
            for (var depth = 0; depth < 12 && element is not null; depth++)
            {
                if (element is TabControlExt)
                {
                    return true;
                }
                element = element is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(element)
                    : LogicalTreeHelper.GetParent(element);
            }
            return false;
        }

        private static readonly (DependencyProperty Property, string Key)[] s_tabControlBrushes =
        [
            (TabControlExt.TabItemHoverBackgroundProperty, "WolvenKitAccentShadow"),
            (TabControlExt.TabItemHoverBorderBrushProperty, "WolvenKitAccentShadow"),
            (TabControlExt.TabItemHoverForegroundProperty, "WolvenKitAccentShadowForeground"),
            (TabControlExt.TabItemSelectedBackgroundProperty, "WolvenKitAccent"),
            (TabControlExt.TabItemSelectedBorderBrushProperty, "WolvenKitAccentShadow"),
            (TabControlExt.TabItemSelectedForegroundProperty, "WolvenKitAccentForeground"),
        ];

        /// <summary>
        /// Syncfusion sets some tab brushes itself and keeps the value of the theme WolvenKit started with (seen:
        /// TabItemSelectedBorderBrush, which also colors the hovered tab list button). References to the theme keys
        /// replace them and follow every switch.
        /// </summary>
        private static void UseThemeTabBrushes(TabControlExt tabControl)
        {
            if (tabControl is null || tabControl is DocumentTabControl || !HasWolvenKitTabStyle(tabControl))
            {
                return;
            }

            foreach (var (property, key) in s_tabControlBrushes)
            {
                tabControl.SetResourceReference(property, key);
            }
        }

        /// <summary>Uses WolvenKitTabControl (or a style based on it): the only one setting a tab list menu template.</summary>
        private static bool HasWolvenKitTabStyle(TabControlExt tabControl)
        {
            for (var style = tabControl.Style; style is not null; style = style.BasedOn)
            {
                if (style.Setters.OfType<Setter>().Any(s => s.Property == TabControlExt.TabListContextMenuTemplateProperty))
                {
                    return true;
                }
            }
            return false;
        }

        private static void ForEachDockHeader(DependencyObject element, Action<DependencyObject> action)
        {
            var count = VisualTreeHelper.GetChildrenCount(element);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(element, i);
                if (child is DockHeaderPresenter)
                {
                    action(child);
                }
                else
                {
                    ForEachDockHeader(child, action);
                }
            }
        }

        private static void CollectToggleButtons(DependencyObject element, List<System.Windows.Controls.Primitives.ToggleButton> buttons)
        {
            var count = VisualTreeHelper.GetChildrenCount(element);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(element, i);
                if (child is System.Windows.Controls.Primitives.ToggleButton button)
                {
                    buttons.Add(button);
                }
                else
                {
                    CollectToggleButtons(child, buttons);
                }
            }
        }

        private static readonly string[] s_headerButtonTemplates =
        [
            "AwlButtonTemplate", "CloseButtonTemplate", "MenuButtonTemplate",
            "MaximizeButtonTemplate", "MinimizeButtonTemplate", "RestoreButtonTemplate"
        ];

        /// <summary>
        /// The panel header buttons (menu, pin, close) kept the icon color of the theme they were built with: the
        /// theme colors in their template triggers were not re-read after a switch. Handing the DockingManager
        /// its button templates again makes it rebuild the buttons with the current colors.
        /// </summary>
        private void RenewHeaderButtonTemplates()
        {
            var renewed = 0;
            foreach (var name in s_headerButtonTemplates)
            {
                if (DependencyPropertyDescriptor.FromName(name, typeof(DockingManager), typeof(DockingManager)) is not { } descriptor
                    || PART_DockingManager.GetValue(descriptor.DependencyProperty) is not ControlTemplate template)
                {
                    continue;
                }

                PART_DockingManager.SetCurrentValue(descriptor.DependencyProperty, null);
                PART_DockingManager.SetCurrentValue(descriptor.DependencyProperty, template);
                renewed++;
            }

            // headers that were not rebuilt keep the close button template set on them
            ForEachDockHeader(PART_DockingManager, UseOwnCloseButtonTemplate);
            _logger.Debug($"Themes: {renewed} panel header button templates renewed.");
        }

        /// <summary>A copy of <paramref name="style"/> based on <paramref name="baseKey"/> from <paramref name="fresh"/>.</summary>
        private Style Rebase(Style style, ResourceDictionary fresh, string baseKey)
        {
            if (style is null || fresh?[baseKey] is not Style basedOn)
            {
                _logger.Debug($"Themes: {baseKey} not available, document tab style not rebased.");
                return style;
            }

            try
            {
                var copy = new Style(style.TargetType, basedOn);
                foreach (var setterBase in style.Setters)
                {
                    if (setterBase is Setter setter)
                    {
                        copy.Setters.Add(new Setter(setter.Property, CopyValue(setter.Value), setter.TargetName));
                    }
                }
                _logger.Debug($"Themes: {style.TargetType.Name} style rebased on {baseKey} (new base: {!ReferenceEquals(basedOn, style.BasedOn)}).");
                return copy;
            }
            catch (Exception e)
            {
                _logger.Warning($"Themes: could not rebase the {style.TargetType.Name} style: {e.Message}");
                return style;
            }

            // {DynamicResource} setter values: keep them dynamic in the copy
            static object CopyValue(object value)
            {
                if (value is null || value is DynamicResourceExtension)
                {
                    return value;
                }
                var keyField = value.GetType().GetField("_resourceKey",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                return keyField?.GetValue(value) is { } key ? new DynamicResourceExtension(key) : value;
            }
        }

        public static DockingAdapter G_Dock;

        public IDocumentViewModel ActiveDocument
        {
            get => (IDocumentViewModel)GetValue(ActiveDocumentProperty);
            set => SetValue(ActiveDocumentProperty, value);
        }

        // Using a DependencyProperty as the backing store for ActiveDocument.  This enables animation, styling, binding, etc...
        public static readonly DependencyProperty ActiveDocumentProperty = DependencyProperty.Register(
            nameof(ActiveDocument),
            typeof(IDocumentViewModel),
            typeof(DockingAdapter),
            new PropertyMetadata(null, OnActiveDocumentChanged)
        );

        public object ItemsSource
        {
            get => GetValue(ItemsSourceProperty);
            set => SetValue(ItemsSourceProperty, value);
        }

        // Using a DependencyProperty as the backing store for ItemsSource.  This enables animation, styling, binding, etc...
        public static readonly DependencyProperty ItemsSourceProperty =
            DependencyProperty.Register(nameof(ItemsSource), typeof(object), typeof(DockingAdapter), new PropertyMetadata(null));


        #region methods

        public void SaveLayout(bool saveAsDefault = false)
        {
            if (ItemsSource == null)
            {
                return;
            }

            if (!saveAsDefault && DataContext is AppViewModel { ActiveProject: { } project })
            {
                SaveLayout(Path.Combine(project.ProjectDirectory, "layout.xml"));
            }
            else
            {
                SaveLayout(Path.Combine(ISettingsManager.GetAppData(), "DockStates.xml"));
            }
        }

        private void SaveLayout(string filePath)
        {
            if (_suppressSaveLayout)
            {
                return;
            }

            var tmpPath = Path.ChangeExtension(filePath, ".tmp");
            if (File.Exists(tmpPath))
            {
                File.Delete(tmpPath);
            }

            var writer = XmlWriter.Create(tmpPath);
            PART_DockingManager.SaveDockState(writer);
            writer.Close();

            var size = (new FileInfo(tmpPath)).Length;
            if (size < 1000)
            {
                File.Delete(tmpPath);
                _logger.Info($"Failed to save layout to {filePath}");
            }
            else
            {
                File.Move(tmpPath, filePath, true);
                _logger.Info($"Saved current layout to {filePath}");
            }
        }

        private void LoadLayoutFromProject()
        {
            if (_viewModel?.ActiveProject is null)
            {
                return;
            }

            var projectLayout = Path.Combine(_viewModel.ActiveProject.ProjectDirectory, "layout.xml");
            if (!File.Exists(projectLayout))
            {
                LoadDefaultLayout();
                return;
            }

            try
            {
                if (!LoadLayout(projectLayout, "project"))
                {
                    _logger.Error("Error while loading the project layout. Restoring default layout");
                    LoadDefaultLayout();
                }
            }
            catch
            {
                _logger.Error("Project layout seems to have gotten corrupted. Wolvenkit will now try to delete it...");
                _logger.Error("If that does not work, close Wolvenkit and delete or rename the following files:");
                _logger.Error("(This will reset your settings)");
                _logger.Error(projectLayout);
                _logger.Error(Path.Combine(ISettingsManager.GetAppData(), "DockStates.xml"));
                _logger.Error(Path.Combine(ISettingsManager.GetAppData(), "config.json"));


                File.Delete(projectLayout);
            }
        }

        public void ResetDefaultLayout()
        {
            var appDataLayoutPath = Path.Combine(ISettingsManager.GetAppData(), "DockStates.xml");
            if (!File.Exists(appDataLayoutPath))
            {
                _logger.Info("You don't have a custom default layout");
                return;
            }

            File.Delete(appDataLayoutPath);
            _logger.Success("Your custom default layout was reset");
        }

        public void LoadDefaultLayout()
        {
            if (DataContext is AppViewModel { ActiveProject: { } project })
            {
                File.Delete(Path.Combine(project.ProjectDirectory, "layout.xml"));
            }

            var appDataLayoutPath = Path.Combine(ISettingsManager.GetAppData(), "DockStates.xml");

            if (LoadLayout(appDataLayoutPath, "default"))
            {
                return;
            }

            var systemLayoutPath = Path.GetFullPath("DockStatesDefault.xml");

            File.Copy(systemLayoutPath, appDataLayoutPath, true);

            if (!LoadLayout(appDataLayoutPath, "default"))
            {
                _logger.Error("Can't load system layout. Please re-download WolvenKit");
            }
        }

        private bool LoadLayout(string filePath, string layoutSource = "")
        {
            _logger.Info($"Trying to load {layoutSource} layout from {filePath}...");

            if (DataContext is not AppViewModel appViewModel)
            {
                throw new Exception();
            }

            if (!File.Exists(filePath))
            {
                _logger.Debug($"No {layoutSource} layout found");
                return false;
            }

            try
            {
                PART_DockingManager.BeginInit(); // Begin batch updates

                using (var reader = XmlReader.Create(filePath))
                {

                    var defaultXmlSerializer = DockingManager.CreateDefaultXmlSerializer(typeof(List<DockingParams>));
                    if (!defaultXmlSerializer.CanDeserialize(reader))
                    {
                        _logger.Error($"{layoutSource} layout can't be deserialized");
                        return false;
                    }

                    var dockingParamsList = defaultXmlSerializer.Deserialize(reader) as List<DockingParams>;
                    if (dockingParamsList == null)
                    {
                        _logger.Error($"{layoutSource} layout can't be deserialized");
                        return false;
                    }

                    var newDockedWindows = dockingParamsList.Select(dockingParam => dockingParam.Name).ToList();
                    for (var i = PART_DockingManager.Children.Count - 1; i >= 0; i--)
                    {
                        if (PART_DockingManager.Children[i] is not ContentControl contentControl ||
                            contentControl.Content is not IDockElement dockElement)
                        {
                            throw new Exception($"Can't unload {PART_DockingManager.Children[i].Name}");
                        }

                        if (newDockedWindows.Contains(contentControl.Name))
                        {
                            continue;
                        }

                        appViewModel.DockedViews.Remove(dockElement);
                        PART_DockingManager.Children.Remove(contentControl);
                    }

                    // Check if the panel already exists. If not, try creating it via AddDockedPane.
                    foreach (var dockingParam in dockingParamsList
                                 .Where(dockingParam =>
                                     PART_DockingManager.Children.OfType<FrameworkElement>()
                                         .All(child => child.Name != dockingParam.Name))
                                 .Where(dockingParam => !appViewModel.AddDockedPane(dockingParam.Name)))
                    {
                        _logger.Warning($"ViewModel for \"{dockingParam.Name}\" could not be found!");
                    }
                }

                // Now load layout
                var isSuccess = false;

                _suppressSaveLayout = true;
                try
                {
                    using (var reader = XmlReader.Create(filePath))
                    {
                        isSuccess = PART_DockingManager.LoadDockState(reader);
                    }
                }
                finally
                {
                    ResumeSaveLayoutWhenIdle();
                }

                return isSuccess;
            }
            catch (Exception e)
            {
                _logger.Error(e);
            }
            finally
            {
                PART_DockingManager.EndInit(); // End batch updates
            }


            return false;
        }

        /// <summary>The current dock state as XML, e.g. to keep the layout while the color theme is re-applied.</summary>
        public string CaptureDockState()
        {
            // a layout being loaded: its state is not the user's yet
            if (_suppressSaveLayout)
            {
                return null;
            }

            using var stringWriter = new StringWriter();
            using (var writer = XmlWriter.Create(stringWriter))
            {
                PART_DockingManager.SaveDockState(writer);
            }
            return stringWriter.ToString();
        }

        /// <summary>Restores a state from <see cref="CaptureDockState"/>. The same panels must still be open.</summary>
        public void RestoreDockState(string dockState)
        {
            if (string.IsNullOrEmpty(dockState))
            {
                return;
            }

            _suppressSaveLayout = true;
            try
            {
                PART_DockingManager.BeginInit();
                using var reader = XmlReader.Create(new StringReader(dockState));
                PART_DockingManager.LoadDockState(reader);
            }
            catch (Exception e)
            {
                _logger.Error($"Could not restore the layout: {e.Message}");
            }
            finally
            {
                PART_DockingManager.EndInit();
                ResumeSaveLayoutWhenIdle();
            }
        }

        // once Syncfusion has finished arranging the loaded layout
        private void ResumeSaveLayoutWhenIdle() =>
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(() => _suppressSaveLayout = false));

        public DataTemplate FindDataTemplate(Type type, FrameworkElement element)
        {
            if (element.TryFindResource(type) is DataTemplate dataTemplate)
            {
                return dataTemplate;
            }

            if (type.BaseType != null && type.BaseType != typeof(object))
            {
                dataTemplate = FindDataTemplate(type.BaseType, element);
                if (dataTemplate != null)
                {
                    return dataTemplate;
                }
            }

            foreach (var interfaceType in type.GetInterfaces())
            {
                dataTemplate = FindDataTemplate(interfaceType, element);
                if (dataTemplate != null)
                {
                    return dataTemplate;
                }
            }

            return null;
        }

        private async Task<bool> TryCloseDocumentAsync(DocumentViewModel vm)
        {
            if (!await AppViewModel.CanCloseDocumentAsync(vm))
            {
                return false;
            }

            if (ItemsSource is IList list)
            {
                list.Remove(vm);
            }
            _viewModel.UpdateTitle();

            await _viewModel.CloseDocumentAsync(vm, true);

            return true;
        }

        private bool TryCloseDocument(DocumentViewModel vm)
        {
            if (!AppViewModel.CanCloseDocument(vm))
            {
                return false;
            }

            if (ItemsSource is IList list)
            {
                list.Remove(vm);
            }
            _viewModel.UpdateTitle();

            _viewModel.CloseDocument(vm, true);

            return true;
        }

        #endregion

        #region events

        /// <summary>
        /// fires when a document (but no tool window) gets closed through clicking the close button
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private async void PART_DockingManagerOnCloseButtonClick(object sender, CloseButtonEventArgs e)
        {
            if (e.TargetItem is ContentControl { Content: DocumentViewModel vm })
            {
                e.Cancel = !await TryCloseDocumentAsync(vm);
            }
        }

        /// <summary>
        /// fires when a document (but no tool window) gets closed through clicking the close button
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="keyEventArgs"></param>
        private void PART_DockingManagerOnKeyDown(object sender, KeyEventArgs keyEventArgs)
        {
            if (keyEventArgs.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control)
            {
                _viewModel.CloseLastActiveDocument();
            }
        }

        /// <summary>
        /// For windows in Float, Dock and AutoHidden state
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void PART_DockingManager_WindowClosing(object sender, WindowClosingEventArgs e)
        {
            if (e.TargetItem is ContentControl { Content: DocumentViewModel vm })
            {
                e.Cancel = !TryCloseDocument(vm);
            }
        }

        private void PART_DockingManager_Loaded(object sender, RoutedEventArgs e)
        {
            ((DocumentContainer)PART_DockingManager.DocContainer).SetCurrentValue(DocumentContainer.AddTabDocumentAtLastProperty, true);

            // Loaded is raised again when the color theme is re-applied. The layout is already in place then,
            // and loading the default one would replace the project layout.
            if (!_isLayoutLoaded)
            {
                LoadDefaultLayout();
                _isLayoutLoaded = true;
            }

            if (_debuggingLayouts)
            {
                SaveLayout();
            }

            // update the vms
            foreach (FrameworkElement frameworkElement in PART_DockingManager.Children)
            {
                if (frameworkElement is not ContentControl { Content: PaneViewModel vm } contentControl)
                {
                    continue;
                }

                vm.State = DockingManager.GetState(contentControl).ToDockState();

            }

            _viewModel ??= DataContext as AppViewModel;
        }

        private void PART_DockingManagerOnDockStateChanging(FrameworkElement sender, DockStateChangingEventArgs e)
        {
            if (e.SourceElement is ContentControl { Content: PaneViewModel vm })
            {
                vm.State = e.TargetState.ToDockState();
            }
        }

        private void PART_DockingManagerOnDockStateChanged(FrameworkElement sender, DockStateEventArgs e)
        {
            if (e.NewState == Syncfusion.Windows.Tools.Controls.DockState.Float)
            {
                _stateChanged = true;
            }

            // a panel shown again (opened from the menu, docked back) can get new header buttons
            Dispatcher.BeginInvoke(() => ForEachDockHeader(PART_DockingManager, UseOwnCloseButtonTemplate),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void PART_DockingManager_ActiveWindowChanged_1(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            // set active property
            if (e.OldValue is ContentControl oldValue)
            {
                if (oldValue.Content is IDockElement { IsActive: true } dockElement)
                {
                    dockElement.IsActive = false;
                }
            }

            var projectName = _viewModel?.ActiveProject?.ModName ?? string.Empty;


            if (e.NewValue is ContentControl content)
            {
                if (content.Content is IDockElement { IsActive: false } dockElement)
                {
                    dockElement.IsActive = true;
                }

                var propertiesViewModel = Locator.Current.GetService<PropertiesViewModel>();
                switch (content.Content)
                {
                    case ProjectExplorerViewModel { SelectedItem: not null } pevm:
                        //propertiesViewModel.SetToNullAndResetVisibility();
                        propertiesViewModel.PE_FileInfoVisible = true;
                        propertiesViewModel.AB_FileInfoVisible = false;
                        propertiesViewModel.ExecuteSelectFile(pevm.SelectedItem);
                        break;
                    case AssetBrowserViewModel { RightSelectedItem: not null } abvm:
                        //propertiesViewModel.SetToNullAndResetVisibility();
                        propertiesViewModel.AB_FileInfoVisible = true;
                        propertiesViewModel.PE_FileInfoVisible = false;
                        propertiesViewModel.ExecuteSelectFile(abvm.RightSelectedItem);
                        break;
                }

                // DO NOT MERGE THESE SWITCH CASES
                // Both of them have to run
                switch (content.Content)
                {
                    case string s:
                        DiscordHelper.SetDiscordRPCStatus(s, projectName);
                        break;
                    case RedDocumentViewModel rdvm:
                        DiscordHelper.SetDiscordRPCStatus("Working on " + rdvm.Header, projectName);
                        break;
                }

                //if (((IDockElement)content.Content).State == DockState.Document)
                try
                {
                    if (content.Content is IDocumentViewModel document)
                    {
                        SetCurrentValue(ActiveDocumentProperty, document);
                    }
                }
                catch (Exception)
                {
                    // Don't activate it
                }

            }

            if (e is { OldValue: ContentControl, NewValue: null })
            {
                DiscordHelper.SetDiscordRPCStatus("-", projectName);
            }

            _viewModel?.UpdateTitle();
        }

        private async void PART_DockingManager_OnCloseAllTabs(object sender, CloseTabEventArgs e)
        {
            var closeTasks = e.ClosingTabItems.OfType<TabItemExt>()
                .Select(item => item.Content).OfType<ContentPresenter>()
                .Select(contentPresenter => contentPresenter.Content).OfType<ContentControl>()
                .Select(contentControl => contentControl.Content).OfType<DocumentViewModel>()
                .Select(TryCloseDocumentAsync);

            var results = await Task.WhenAll(closeTasks);

            e.Cancel = results.Any(x => !x);
        }

        public bool CloseAll()
        {
            if (_viewModel == null)
            {
                return true;
            }

            var allClosed = true;

            for (var i = _viewModel.DockedViews.Count - 1; i >= 0; i--)
            {
                if (_viewModel.DockedViews[i] is DocumentViewModel doc && !TryCloseDocument(doc))
                {
                    allClosed = false;
                }
            }

            return allClosed;
        }

        private async void PART_DockingManager_OnCloseOtherTabs(object sender, CloseTabEventArgs e)
        {
            var closeTasks = e.ClosingTabItems.OfType<TabItemExt>()
                .Select(item => item.Content).OfType<ContentPresenter>()
                .Select(contentPresenter => contentPresenter.Content).OfType<ContentControl>()
                .Select(contentControl => contentControl.Content).OfType<DocumentViewModel>()
                .Select(TryCloseDocumentAsync);

            var results = await Task.WhenAll(closeTasks);

            e.Cancel = results.Any(x => !x);
        }


        private void DockingAdapterOnLoaded(object sender, RoutedEventArgs e)
        {
            _mainWindow = Window.GetWindow(this);
            if (_mainWindow == null)
            {
                return;
            }

            _mainWindow.Deactivated += OnMainWindowDeactivated;
            _mainWindow.Closing += OnMainWindowClosing;

        }

        private void OnMainWindowDeactivated(object sender, EventArgs e)
        {
            if (_stateChanged)
            {
                foreach (Window win in Application.Current.Windows)
                {
                    if (win is NativeFloatWindow && win.Owner != null)
                    {
                        win.Owner = null;
                    }
                }
            }

            _stateChanged = false;
        }

        private static void OnMainWindowClosing(object sender, CancelEventArgs e) => Application.Current.Windows.OfType<NativeFloatWindow>()
            .ToList().ForEach(win => win.Close());

        private static void OnActiveDocumentChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        {
            if (sender is not DockingAdapter adapter)
            {
                return;
            }

            foreach (FrameworkElement element in adapter.PART_DockingManager.Children)
            {
                if (element is not ContentControl control || control.Content != args.NewValue)
                {
                    continue;
                }

                adapter.PART_DockingManager.SetCurrentValue(DockingManager.ActiveWindowProperty, control);

                adapter._viewModel?.UpdateTitle();

                break;
            }
        }

        public void OnActiveProjectChanged() => LoadLayoutFromProject();

        /// <summary>
        /// This happens on the very first tool window assignments
        /// </summary>
        /// <param name="e"></param>
        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            if (e.Property.Name != "ItemsSource")
            {
                base.OnPropertyChanged(e);
                return;
            }

            if (e.OldValue is INotifyCollectionChanged oldCollection)
            {
                oldCollection.CollectionChanged -= CollectionChanged;

                //unsubscribe?
            }

            if (e.NewValue is not INotifyCollectionChanged newCollection)
            {
                base.OnPropertyChanged(e);
                return;
            }

            ((DocumentContainer)PART_DockingManager.DocContainer).SetCurrentValue(DocumentContainer.AddTabDocumentAtLastProperty, true);

            foreach (var item in (IList)newCollection)
            {
                if (item is not IDockElement dockElement)
                {
                    continue;
                }

                // use normal events here?
                dockElement.ObservableForProperty(x => x.State)
                    .ObserveOn(RxApp.MainThreadScheduler)
                    .Subscribe(OnStateUpdated);

                // add control
                var control = new ContentControl() { Content = item };
                DockingManager.SetHeader(control, dockElement.Header);
                // auto-hidden (side) tab text: theme color, so it follows a theme switch
                control.SetResourceReference(DockingManager.SideTabItemForegroundProperty, "ContentForeground");
                DockingManager.SetSideInDockedMode(control,
                    (Syncfusion.Windows.Tools.Controls.DockSide)(int)dockElement.SideInDockedMode);
                DockingManager.SetState(control, dockElement.State.ToSfDockState());
                if (dockElement.State != DockState.Document)
                {
                    control.Name = dockElement.GetType().Name;
                }

                DockingManager.SetCanSerialize(control, dockElement.CanSerialize);

                PART_DockingManager.Children.Add(control);
            }

            newCollection.CollectionChanged += CollectionChanged;

            base.OnPropertyChanged(e);
        }

        /// <summary>
        /// For all programmatically added windows
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            // Adding or removing a document makes the DockingManager arrange its panels again, which broke
            // layouts with panels docked as tabs of each other (they moved, the documents went elsewhere).
            // The panels are put back where they were.
            var documentsChange = (e.NewItems?.OfType<IDocumentViewModel>().Any() ?? false) ||
                                  (e.OldItems?.OfType<IDocumentViewModel>().Any() ?? false);
            var layoutBefore = documentsChange ? TryCaptureDockState() : null;
            try
            {
                ApplyCollectionChange(e);
            }
            finally
            {
                if (layoutBefore is not null)
                {
                    Dispatcher.BeginInvoke(() => KeepPanelLayout(layoutBefore),
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
            }
        }

        private string TryCaptureDockState()
        {
            try
            {
                return CaptureDockState();
            }
            catch (Exception ex)
            {
                _logger.Debug($"Layout: could not save the panel layout before a document change: {ex.Message}");
                return null;
            }
        }

        private void KeepPanelLayout(string layoutBefore)
        {
            var before = PanelPlacement(layoutBefore);
            var after = PanelPlacement(TryCaptureDockState());
            if (before is null || after is null)
            {
                return;
            }

            var moved = before.Where(p => !after.TryGetValue(p.Key, out var now) || now != p.Value)
                .Select(p => $"{p.Key}: '{p.Value}' -> '{(after.TryGetValue(p.Key, out var now) ? now : "gone")}'")
                .ToList();
            if (moved.Count == 0)
            {
                return;
            }

            _logger.Debug($"Layout: a document change moved {moved.Count} panel(s), putting them back. {string.Join("; ", moved)}");
            RestoreDockState(layoutBefore);
        }

        // where each panel is docked (not its size): state, side, target and tab group
        private static Dictionary<string, string> PanelPlacement(string dockState)
        {
            if (string.IsNullOrEmpty(dockState))
            {
                return null;
            }

            try
            {
                var placement = new Dictionary<string, string>();
                foreach (var param in System.Xml.Linq.XDocument.Parse(dockState).Descendants("DockingParams"))
                {
                    // trimmed: the same placement can be saved with or without whitespace around a value
                    string Value(string name) => param.Element(name)?.Value.Trim() ?? "";
                    var name = Value("Name");
                    if (name.Length == 0)
                    {
                        continue;
                    }

                    var group = Value("TabGroupName").Length > 0 ? " tabbed" : "";
                    // empty parts left out, so that "Dock Top" never differs from "Dock  Top"
                    placement[name] = string.Join(" ",
                        new[] { Value("State"), Value("SideDocked"), Value("TargetDocked") }.Where(v => v.Length > 0)) + group;
                }
                return placement;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void ApplyCollectionChange(NotifyCollectionChangedEventArgs e)
        {
            // remove windows
            if (e.OldItems != null)
            {
                foreach (var item in e.OldItems)
                {
                    // add control
                    var control = (from ContentControl element in PART_DockingManager.Children
                                   where element.Content == item
                                   select element).FirstOrDefault();

                    if (control is not null)
                    {
                        DetachGraphEditorsForClose(control);
                    }

                    PART_DockingManager.Children.Remove(control);

                    // set active document to null
                    if (control?.Content is IDocumentViewModel document && ActiveDocument == document)
                    {
                        SetCurrentValue(ActiveDocumentProperty, null);
                    }

                    // unsubscribe ?
                }
            }

            if (e.NewItems == null)
            {
                return;
            }

            // add windows

            foreach (var item in e.NewItems)
            {
                if (item is not IDockElement element)
                {
                    continue;
                }

                // use normal events here?
                element.ObservableForProperty(x => x.Header)
                    .ObserveOn(RxApp.MainThreadScheduler)
                    .Subscribe(OnHeaderChanged);
                element.ObservableForProperty(x => x.State)
                    .ObserveOn(RxApp.MainThreadScheduler)
                    .Subscribe(OnStateUpdated);

                // add control
                var control = new ContentControl() { Content = element };

                // floating windows need size and positioning
                if (item is FloatingPaneViewModel vm)
                {
                    DockingManager.SetDesiredHeightInFloatingMode(control, vm.Height);
                    DockingManager.SetDesiredWidthInFloatingMode(control, vm.Width);
                    DockingManager.SetFloatingWindowRect(control, new Rect(400, 400, vm.Width, vm.Height));
                }

                DockingManager.SetHeader(control, element.Header);
                // auto-hidden (side) tab text: theme color, so it follows a theme switch
                control.SetResourceReference(DockingManager.SideTabItemForegroundProperty, "ContentForeground");
                DockingManager.SetState(control, element.State.ToSfDockState());
                if (element.State != DockState.Document)
                {
                    control.Name = element.GetType().Name;
                }

                DockingManager.SetCanSerialize(control, element.CanSerialize);

                PART_DockingManager.Children.Add(control);
            }
        }

        private static void DetachGraphEditorsForClose(DependencyObject root)
        {
            foreach (var graphEditor in FindVisualChildren<GraphEditorView>(root))
            {
                graphEditor.PrepareForClose();
            }
        }

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
        {
            int childCount;
            try
            {
                childCount = VisualTreeHelper.GetChildrenCount(root);
            }
            catch (InvalidOperationException)
            {
                yield break;
            }

            for (var i = 0; i < childCount; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T typedChild)
                {
                    yield return typedChild;
                    continue;
                }

                foreach (var descendant in FindVisualChildren<T>(child))
                {
                    yield return descendant;
                }
            }
        }

        private void OnHeaderChanged(IObservedChange<IDockElement, string> headerChange)
        {
            var item = headerChange.Sender;
            var newHeader = headerChange.Value;

            var control = (from ContentControl element in PART_DockingManager.Children
                           where element.Content == item
                           select element).FirstOrDefault();

            if (control is null)
            {
                return;
            }

            var header = DockingManager.GetHeader(control) as string;

            if (header is string headerStr && !headerStr.Equals(newHeader))
            {
                DockingManager.SetHeader(control, newHeader);
            }
        }

        private void OnStateUpdated(IObservedChange<IDockElement, DockState> dockStateChange)
        {
            var item = dockStateChange.Sender;
            var control = (from ContentControl element in PART_DockingManager.Children
                           where element.Content == item
                           select element).FirstOrDefault();

            var newstate = dockStateChange.Value;
            // actually remove and not hide FloatingPaneViewModels
            if (control is { Content: FloatingPaneViewModel vm } && newstate == DockState.Hidden)
            {
                _viewModel.DockedViews.Remove(vm);
                return;
            }

            var dockstate = DockingManager.GetState(control).ToDockState();
            if (dockstate != newstate)
            {
                DockingManager.SetState(control, newstate.ToSfDockState());
            }
        }

        #endregion
    }
}
