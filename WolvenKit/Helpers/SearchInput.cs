using System;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SearchBar = HandyControl.Controls.SearchBar;
using Splat;
using WolvenKit.App.Services;

namespace WolvenKit.Helpers;

internal static class SearchInput
{
    // Explicit bindings keep an unfinished query out of the view model, even on focus loss.
    public static void Bind(SearchBar bar) =>
        Connect(bar, () => bar.GetBindingExpression(TextBox.TextProperty)?.UpdateSource());

    public static void Bind(ComboBox box)
    {
        var settings = Locator.Current.GetService<ISettingsManager>();
        void Submit() => box.GetBindingExpression(ComboBox.TextProperty)?.UpdateSource();

        // The editable text box and the selection can change before ComboBox.Text is updated.
        box.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, e) =>
        {
            if (settings?.LiveSearch != false || e.OriginalSource is TextBox { Text.Length: 0 })
            {
                box.Dispatcher.InvokeAsync(Submit);
            }
        }), true);
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem != null)
            {
                box.Dispatcher.InvokeAsync(Submit);
            }
        };
        box.KeyUp += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Submit();
            }
        };
    }

    public static void Connect(SearchBar bar, Action submit, Action typing = null)
    {
        var settings = Locator.Current.GetService<ISettingsManager>();
        bar.SetCurrentValue(SearchBar.IsRealTimeProperty, false);
        bar.SearchStarted += (_, _) =>
        {
            if (!CyberSearchBehavior.IsCommand(bar))
            {
                submit();
            }
        };
        bar.TextChanged += (_, _) =>
        {
            if (bar.Text.Length == 0)
            {
                submit();
            }
            else if (settings?.LiveSearch != false && !CyberSearchBehavior.IsCommand(bar, includePrefixes: true))
            {
                (typing ?? submit)();
            }
        };
    }
}
