using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using HandyControl.Controls;
using Splat;
using WolvenKit.App.Helpers;
using WolvenKit.App.Services;
using WolvenKit.Core;
using WolvenKit.Core.Interfaces;

namespace WolvenKit.Helpers;

public enum CyberSearchMode { Disabled, LiveSetting, Manual }

public static class CyberSearchBehavior
{
    public static readonly DependencyProperty ModeProperty = DependencyProperty.RegisterAttached(
        "Mode", typeof(CyberSearchMode), typeof(CyberSearchBehavior),
        new PropertyMetadata(CyberSearchMode.Disabled, OnModeChanged));

    public static CyberSearchMode GetMode(SearchBar bar) => (CyberSearchMode)bar.GetValue(ModeProperty);
    public static void SetMode(SearchBar bar, CyberSearchMode value) => bar.SetValue(ModeProperty, value);

    private static void OnModeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not SearchBar bar)
        {
            return;
        }

        bar.PreviewKeyDown -= OnPreviewKeyDown;
        if (GetMode(bar) == CyberSearchMode.Disabled)
        {
            BindingOperations.ClearBinding(bar, FrameworkElement.ToolTipProperty);
            return;
        }

        bar.PreviewKeyDown += OnPreviewKeyDown;
        bar.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(ISettingsManager.LiveSearch))
        {
            Source = Locator.Current.GetService<ISettingsManager>(),
            Mode = BindingMode.OneWay,
            Converter = new HintConverter(),
            ConverterParameter = GetMode(bar)
        });
    }

    internal static bool IsCommand(SearchBar bar, bool includePrefixes = false)
    {
        if (GetMode(bar) == CyberSearchMode.Disabled)
        {
            return false;
        }

        return CyberSearchCommands.Parse(bar.Text) switch
        {
            CyberSearchCommand.None => false,
            CyberSearchCommand.Incomplete => includePrefixes,
            _ => true
        };
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not SearchBar bar)
        {
            return;
        }

        var command = CyberSearchCommands.Parse(bar.Text);
        if (command is CyberSearchCommand.None or CyberSearchCommand.Incomplete)
        {
            return;
        }

        e.Handled = true;
        if (command == CyberSearchCommand.Help)
        {
            try
            {
                Process.Start(new ProcessStartInfo(WikiLinks.CyberSearch) { UseShellExecute = true });
            }
            catch (Win32Exception exception)
            {
                Locator.Current.GetService<ILoggerService>()?.Error(exception);
                return;
            }
        }
        else if (Locator.Current.GetService<ISettingsManager>() is { } settings)
        {
            // SettingsManager persists changes to LiveSearch.
            settings.LiveSearch = command == CyberSearchCommand.LiveOn;
        }

        bar.SetCurrentValue(System.Windows.Controls.TextBox.TextProperty, string.Empty);
    }

    private sealed class HintConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var status = parameter is CyberSearchMode.Manual
                ? (value is true ? "Press Enter to search. Global Live Search: ON ('/live off')" :
                    "Press Enter to search. Global Live Search: OFF ('/live on')")
                : (value is true ? "Live Search: ON ('/live off' to wait for Enter)" :
                    "Live Search: OFF ('/live on' to search as you type)");
            return status + "\nNot in the NCPD database? Type /help to search like the major leagues.";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
