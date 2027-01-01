#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace WolvenKit.Views.Controls;

/// <summary>
/// A styled text box that maps its content to a list of strings (<see cref="Items"/>).
/// The text is split into entries on every newline and on every occurrence of <see cref="Separator"/>
/// (default: <c>,</c>). Entries are trimmed, empty entries are discarded.
/// </summary>
/// <remarks>
/// The control looks like a text box: <c>BorderThickness</c>,
/// <c>Padding</c>, <c>Foreground</c>, <c>FontSize</c> etc. can be set inline and are forwarded to the
/// underlying <c>SfTextBoxExt</c>.
/// </remarks>
/// <example>
/// <code>
/// &lt;controls:TextboxAsList Items="{Binding ItemCodes}" Separator=";" AcceptsReturn="True" /&gt;
/// </code>
/// </example>
public partial class TextboxAsList : UserControl
{
    /// <summary>Default value for <see cref="Separator"/>.</summary>
    public const string DefaultSeparator = ",";

    /// <summary>
    /// Text is always split on newlines, in addition to <see cref="Separator"/>.
    /// </summary>
    private static readonly string[] s_newLineSeparators = ["\r\n", "\n", "\r"];

    /// <summary>
    /// Set while <see cref="Items"/> is derived from <see cref="Text"/> or vice versa,
    /// to avoid endless update loops.
    /// </summary>
    private bool _isSynchronizing;

    public TextboxAsList()
    {
        InitializeComponent();

        // Behaves like a text box: a triple click selects the whole content
        InnerTextBox.PreviewMouseLeftButtonDown += OnInnerTextBoxPreviewMouseLeftButtonDown;
    }

    #region Items

    /// <summary>
    /// The text box content as a list of strings. Setting this property updates the text box
    /// content, editing the text box updates this property.
    /// </summary>
    [DefaultValue(null)]
    public IList<string>? Items
    {
        get => (IList<string>?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    /// <summary>Identifies the <see cref="Items"/> dependency property.</summary>
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(
        nameof(Items),
        typeof(IList<string>),
        typeof(TextboxAsList),
        new FrameworkPropertyMetadata(
            null,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnItemsChanged));

    private static void OnItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextboxAsList control || control._isSynchronizing ||
            e.NewValue is not IEnumerable<string> items)
        {
            return;
        }

        control.SetTextFromItems(items);
    }

    #endregion

    #region Text

    /// <summary>The text box content. Entries are separated by newlines and <see cref="Separator"/>.</summary>
    [DefaultValue("")]
    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>Identifies the <see cref="Text"/> dependency property.</summary>
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(TextboxAsList),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnTextChanged));

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TextboxAsList { _isSynchronizing: false } control)
        {
            control.UpdateItemsFromText();
        }
    }

    #endregion

    #region Separator

    /// <summary>
    /// Character sequence that separates entries, in addition to newlines. Defaults to <c>,</c>.
    /// </summary>
    [DefaultValue(DefaultSeparator)]
    public string Separator
    {
        get => (string)GetValue(SeparatorProperty);
        set => SetValue(SeparatorProperty, value);
    }

    /// <summary>Identifies the <see cref="Separator"/> dependency property.</summary>
    public static readonly DependencyProperty SeparatorProperty = DependencyProperty.Register(
        nameof(Separator),
        typeof(string),
        typeof(TextboxAsList),
        new FrameworkPropertyMetadata(DefaultSeparator, OnSeparatorChanged));

    private static void OnSeparatorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Different separator => current text needs to be split again
        if (d is TextboxAsList { _isSynchronizing: false } control)
        {
            control.UpdateItemsFromText();
        }
    }

    #endregion

    #region Forwarded text box properties

    /// <summary>Placeholder text shown while the text box is empty.</summary>
    [DefaultValue(null)]
    public string? Watermark
    {
        get => (string?)GetValue(WatermarkProperty);
        set => SetValue(WatermarkProperty, value);
    }

    /// <summary>Identifies the <see cref="Watermark"/> dependency property.</summary>
    public static readonly DependencyProperty WatermarkProperty = DependencyProperty.Register(
        nameof(Watermark),
        typeof(string),
        typeof(TextboxAsList),
        new PropertyMetadata(null));

    /// <summary>Whether the user can insert newlines, which separate entries.</summary>
    [DefaultValue(true)]
    public bool AcceptsReturn
    {
        get => (bool)GetValue(AcceptsReturnProperty);
        set => SetValue(AcceptsReturnProperty, value);
    }

    /// <summary>Identifies the <see cref="AcceptsReturn"/> dependency property.</summary>
    public static readonly DependencyProperty AcceptsReturnProperty = DependencyProperty.Register(
        nameof(AcceptsReturn),
        typeof(bool),
        typeof(TextboxAsList),
        new FrameworkPropertyMetadata(true));

    /// <summary>How the text box wraps long entries.</summary>
    [DefaultValue(TextWrapping.Wrap)]
    public TextWrapping TextWrapping
    {
        get => (TextWrapping)GetValue(TextWrappingProperty);
        set => SetValue(TextWrappingProperty, value);
    }

    /// <summary>Identifies the <see cref="TextWrapping"/> dependency property.</summary>
    public static readonly DependencyProperty TextWrappingProperty = DependencyProperty.Register(
        nameof(TextWrapping),
        typeof(TextWrapping),
        typeof(TextboxAsList),
        new FrameworkPropertyMetadata(TextWrapping.Wrap));

    /// <summary>Whether the text box content can be edited.</summary>
    [DefaultValue(false)]
    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    /// <summary>Identifies the <see cref="IsReadOnly"/> dependency property.</summary>
    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly),
        typeof(bool),
        typeof(TextboxAsList),
        new FrameworkPropertyMetadata(false));

    #endregion

    /// <summary>The text box that does the actual editing (the content of this control).</summary>
    private TextBox InnerTextBox => (TextBox)Content;

    private static void OnInnerTextBoxPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 3 && sender is TextBox textBox)
        {
            textBox.SelectAll();
        }
    }

    /// <summary>
    /// Splits <paramref name="text"/> into entries, using <paramref name="separator"/> and newlines as separators.
    /// </summary>
    public static List<string> SplitText(string? text, string? separator)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var separators = string.IsNullOrEmpty(separator)
            ? s_newLineSeparators
            : [.. s_newLineSeparators, separator];

        return text
            .Split(separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
    }

    /// <summary>
    /// Joins <paramref name="items"/> with newlines, so that <see cref="SplitText"/> produces the same list.
    /// </summary>
    public static string JoinItems(IEnumerable<string>? items) =>
        items is null ? string.Empty : string.Join(Environment.NewLine, items);

    private void UpdateItemsFromText()
    {
        var items = SplitText(Text, Separator);

        // Nothing changed - don't annoy the view model with property changes
        if (Items is not null && Items.SequenceEqual(items))
        {
            return;
        }

        _isSynchronizing = true;
        try
        {
            SetCurrentValue(ItemsProperty, items);
        }
        finally
        {
            _isSynchronizing = false;
        }
    }

    private void SetTextFromItems(IEnumerable<string> items)
    {
        var itemList = items as IList<string> ?? items.ToList();

        // An empty list (e.g. an uninitialized view model property) shouldn't wipe user input
        if (itemList.Count == 0 && !string.IsNullOrWhiteSpace(Text))
        {
            return;
        }

        // Content already matches - don't reformat the text under the user's cursor
        if (SplitText(Text, Separator).SequenceEqual(itemList))
        {
            return;
        }

        _isSynchronizing = true;
        try
        {
            SetCurrentValue(TextProperty, JoinItems(itemList));
        }
        finally
        {
            _isSynchronizing = false;
        }
    }
}
