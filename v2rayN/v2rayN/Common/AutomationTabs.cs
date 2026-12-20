using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace v2rayN.Common;

/// <summary>
///     Tab keys for the tab controls, the way plain WPF (and screen reader users) expect them:
///     Tab reaches the selected tab only, the next Tab goes into its page; Left/Right switch the tabs.
///     The MaterialDesign default is different: every tab header is a tab stop that selects itself, so Tab walks
///     through all headers, switches to the last one, and the page that was open is never reached by Tab.
///     The page content also comes before the headers in the MaterialDesign template, so the selected header
///     gets the lowest tab index of the dialog and the page controls the one just after it.
/// </summary>
public static class AutomationTabs
{
    private const int HeaderTabIndex = int.MaxValue - 2;
    private const int PageTabIndex = int.MaxValue - 1;

    public static void Register()
    {
        // Based on the theme's implicit style, which carries the look. A tab control with its own item container
        // style (the navigation rail) is not affected.
        var themeStyle = (Style)Application.Current.FindResource(typeof(TabItem));
        var style = new Style(typeof(TabItem), themeStyle);
        style.Setters.Add(new Setter(KeyboardNavigation.IsTabStopProperty, false));
        style.Setters.Add(new Setter(KeyboardNavigation.TabIndexProperty, HeaderTabIndex));
        style.Triggers.Add(new Trigger
        {
            Property = TabItem.IsSelectedProperty,
            Value = true,
            Setters = { new Setter(KeyboardNavigation.IsTabStopProperty, true) },
        });
        Application.Current.Resources[typeof(TabItem)] = style;

        EventManager.RegisterClassHandler(typeof(TabControl), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
        EventManager.RegisterClassHandler(typeof(TabControl), Selector.SelectionChangedEvent, new SelectionChangedEventHandler(OnSelectionChanged));
        // the theme already handles (marks handled) some keys in the preview phase, so ask for those as well
        EventManager.RegisterClassHandler(typeof(TabControl), Keyboard.PreviewKeyDownEvent, new KeyEventHandler(OnPreviewKeyDown), true);
    }

    private static void OnLoaded(object sender, RoutedEventArgs e) => OrderPage((TabControl)sender);

    private static void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // fires for the items controls on the page as well
        if (e.OriginalSource == sender)
            OrderPage((TabControl)sender);
    }

    // Only the selected page is in the visual tree, so this is the page the Tab key continues into.
    private static void OrderPage(TabControl tabs)
    {
        foreach (var element in Descendants(tabs).OfType<FrameworkElement>())
        {
            if (element is TabItem || !KeyboardNavigation.GetIsTabStop(element) || KeyboardNavigation.GetTabIndex(element) != int.MaxValue)
                continue;
            element.SetCurrentValue(KeyboardNavigation.TabIndexProperty, PageTabIndex);
        }
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is not TabItem header || ItemsControl.ItemsControlFromItemContainer(header) is not TabControl tabs)
            return;

        // Left/Right for a horizontal tab strip, Up/Down for a vertical one; WPF's own handling would move the
        // focus to the next header, which is not a tab stop unless it is selected.
        var horizontal = tabs.TabStripPlacement != Dock.Left && tabs.TabStripPlacement != Dock.Right;
        var forward = horizontal ? Key.Right : Key.Down;
        var backward = horizontal ? Key.Left : Key.Up;
        if (e.Key != forward && e.Key != backward)
            return;

        var count = tabs.Items.Count;
        if (count < 2)
            return;

        var index = tabs.ItemContainerGenerator.IndexFromContainer(header);
        if (index < 0)
            return;

        var next = (index + (e.Key == forward ? 1 : count - 1)) % count;
        tabs.SetCurrentValue(Selector.SelectedIndexProperty, next);
        e.Handled = true;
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
}
