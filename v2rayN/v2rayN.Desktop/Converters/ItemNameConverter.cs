using System.Collections.Concurrent;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace v2rayN.Desktop.Converters;

/// <summary>
///     Automation names a data-bound item with item.ToString(), so screen readers hear things like
///     "ServiceLib.Models.Entities.SubItem". GlobalStyles.axaml applies this converter to the item containers
///     (ListBoxItem, ComboBoxItem, DataGridRow), naming them after the first usable text property of the data item.
/// </summary>
public class ItemNameConverter : IValueConverter
{
    private static readonly string[] _candidateMembers = ["Remarks", "Text", "Name", "Display", "Address"];
    private static readonly ConcurrentDictionary<Type, PropertyInfo?[]> _memberCache = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not Control container || container.DataContext is not { } item)
            return null;

        // Items declared in XAML are their own container and carry their content (text or elements), which names them.
        if (container is ContentControl { Content: { } content } && (content is string || content is Visual))
            return null;

        if (item is string text)
            return text;

        var members = _memberCache.GetOrAdd(item.GetType(), type => _candidateMembers
            .Select(name => type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance))
            .ToArray());

        foreach (var member in members)
        {
            if (member?.GetValue(item) is not { } memberValue)
                continue;
            if (memberValue is string memberText && memberText.Length == 0)
                continue;
            return memberValue;
        }

        return null;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
