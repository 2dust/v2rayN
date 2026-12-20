using System.Collections.Concurrent;
using System.Reflection;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace v2rayN.Common;

/// <summary>
///     UI Automation names a data-bound item with item.ToString(), so screen readers hear things like
///     "ServiceLib.Models.Entities.SubItem". Set the attached property in an item container style to give every
///     item container an AutomationProperties.Name binding instead:
///     &lt;Setter Property="common:AutomationItemName.Member" Value="Remarks" /&gt; (or Auto="True" to guess the member)
///
///     Set on a DataGrid (the DefDataGrid style does) it also names the rows and the cells: a cell with nothing to
///     show is named after its column instead of "Item: ..., Column Display Index: ...". A read-only grid becomes a
///     single tab stop as well: Tab lands on the selected row, the arrow keys move inside the grid and the next Tab
///     leaves it. Otherwise every cell is a tab stop of its own, so a long list cannot be tabbed through.
/// </summary>
public static class AutomationItemName
{
    private static readonly string[] _candidateMembers = ["Remarks", "Text", "Name", "Display", "Address"];
    private static readonly ConcurrentDictionary<Type, PropertyInfo?[]> _memberCache = new();
    private static readonly ItemTextConverter _itemTextConverter = new();
    private static readonly CellTextConverter _cellTextConverter = new();

    public static readonly DependencyProperty AutoProperty = DependencyProperty.RegisterAttached(
        "Auto",
        typeof(bool),
        typeof(AutomationItemName),
        new PropertyMetadata(false, OnChanged));

    public static readonly DependencyProperty MemberProperty = DependencyProperty.RegisterAttached(
        "Member",
        typeof(string),
        typeof(AutomationItemName),
        new PropertyMetadata(null, OnChanged));

    public static bool GetAuto(DependencyObject obj) => (bool)obj.GetValue(AutoProperty);

    public static void SetAuto(DependencyObject obj, bool value) => obj.SetValue(AutoProperty, value);

    public static string? GetMember(DependencyObject obj) => (string?)obj.GetValue(MemberProperty);

    public static void SetMember(DependencyObject obj, string? value) => obj.SetValue(MemberProperty, value);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        switch (d)
        {
            case DataGrid grid:
                // Rows keep the style they get from DataGrid.Resources (the views put their event handlers there),
                // so they are named from the grid instead of with a RowStyle.
                grid.LoadingRow -= OnLoadingRow;
                grid.LoadingRow += OnLoadingRow;

                // A read-only grid is one tab stop: the grid takes the focus and hands it to the current cell.
                if (grid.IsReadOnly)
                {
                    grid.SetCurrentValue(KeyboardNavigation.IsTabStopProperty, true);
                    grid.GotKeyboardFocus -= OnGridGotKeyboardFocus;
                    grid.GotKeyboardFocus += OnGridGotKeyboardFocus;
                }

                return;
            case FrameworkElement container:
                break;
            default:
                return;
        }

        // The property arrives through a style setter, before the container is given its data item,
        // so the name is always a binding and resolves once the item is known.
        var element = (FrameworkElement)d;
        SetNameBinding(element, GetMember(element));

        // Parts of the container template that display the same item (e.g. the radio button of a chip)
        // only exist once the container is loaded.
        element.Loaded -= OnContainerLoaded;
        element.Loaded += OnContainerLoaded;
    }

    private static void OnLoadingRow(object? sender, DataGridRowEventArgs e)
    {
        var row = e.Row;
        SetNameBinding(row, sender is DependencyObject grid ? GetMember(grid) : null);
        if (PrepareCells(row))
            return;

        // The cells are created when the row is measured, i.e. after this event when the row is first realized.
        // (WPF only raises Loaded on elements that have a handler of their own, hence an instance handler.)
        row.Loaded -= OnRowLoaded;
        row.Loaded += OnRowLoaded;
    }

    private static void OnRowLoaded(object sender, RoutedEventArgs e)
    {
        var row = (DataGridRow)sender;
        row.Loaded -= OnRowLoaded;
        PrepareCells(row);
    }

    // WPF makes every DataGridCell a tab stop, so a grid with N columns and M rows takes N*M Tab presses to cross.
    // The grid is the tab stop instead (its TabNavigation=Once makes it enter at the selected row); when it gets
    // the focus it passes it on to the current cell, so the arrow keys work as usual and the next Tab leaves it.
    private static void OnGridGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var grid = (DataGrid)sender;
        if (e.NewFocus != grid)
            return;

        // Not while the focus change itself is still being processed.
        grid.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (Keyboard.FocusedElement != grid || grid.SelectedItem is not { } item)
                return;

            grid.ScrollIntoView(item);
            if (grid.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row)
                return;

            var cells = Descendants(row).OfType<DataGridCell>().Where(cell => cell.IsVisible).ToList();
            var current = cells.FirstOrDefault(cell => cell.Column == grid.CurrentColumn) ?? cells.FirstOrDefault();
            current?.Focus();
        }));
    }

    // Returns false while the row has no cells yet.
    private static bool PrepareCells(DataGridRow row)
    {
        var grid = ItemsControl.ItemsControlFromItemContainer(row) as DataGrid;
        var found = false;
        foreach (var cell in Descendants(row).OfType<DataGridCell>())
        {
            found = true;
            if (grid is not null)
                PrepareCell(cell, grid);
        }

        return found;
    }

    private static void PrepareCell(DataGridCell cell, DataGrid grid)
    {
        var header = cell.Column?.Header as string;

        // A cell with nothing to show would be announced as "Item: <row item>, Column Display Index: <n>";
        // name it after its column while, and only while, it is empty.
        Binding binding = cell.Column is DataGridBoundColumn { Binding: Binding { Path: { Path: { Length: > 0 } path } } }
            ? new Binding(path) { Converter = _cellTextConverter, ConverterParameter = header }
            : new Binding("Content.Text") { Source = cell, Converter = _cellTextConverter, ConverterParameter = header };
        BindingOperations.SetBinding(cell, AutomationProperties.NameProperty, binding);

        // The grid is the tab stop (see OnGridGotKeyboardFocus), the cells are not.
        if (grid.IsReadOnly)
            cell.SetCurrentValue(KeyboardNavigation.IsTabStopProperty, false);
    }

    private static void OnContainerLoaded(object sender, RoutedEventArgs e)
    {
        var container = (FrameworkElement)sender;
        container.Loaded -= OnContainerLoaded;
        if (container.DataContext is not { } item)
            return;

        var member = GetMember(container);
        if (string.IsNullOrEmpty(member) && ItemsControl.ItemsControlFromItemContainer(container) is { DisplayMemberPath: { Length: > 0 } path })
            member = path;

        SetNameBinding(container, member);

        foreach (var element in Descendants(container))
        {
            if (element is not ContentControl { Content: var content } || !ReferenceEquals(content, item))
                continue;

            SetNameBinding(element, member);

            // A chip is one control: its radio button only shows the selection, it is not a tab stop of its own.
            if (element is RadioButton radio)
                radio.SetCurrentValue(KeyboardNavigation.IsTabStopProperty, false);
        }
    }

    private static void SetNameBinding(DependencyObject target, string? member)
    {
        Binding binding = string.IsNullOrEmpty(member) ? new Binding(".") { Converter = _itemTextConverter } : new Binding(member);
        BindingOperations.SetBinding(target, AutomationProperties.NameProperty, binding);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }

    private sealed class ItemTextConverter : IValueConverter
    {
        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is null)
                return null;

            var members = _memberCache.GetOrAdd(value.GetType(), type => _candidateMembers
                .Select(name => type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance))
                .ToArray());

            foreach (var member in members)
            {
                if (member?.GetValue(value) is not { } text)
                    continue;
                if (text is string s && s.Length == 0)
                    continue;
                return text;
            }

            return null;
        }

        public object? ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private sealed class CellTextConverter : IValueConverter
    {
        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            // UnsetValue keeps the cell's default name, its text. Check boxes have no text, so they take the header.
            var empty = value is null || value is bool || value is string text && string.IsNullOrWhiteSpace(text);
            return empty ? parameter : DependencyProperty.UnsetValue;
        }

        public object? ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }
}
