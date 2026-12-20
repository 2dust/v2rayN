using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using MaterialDesignThemes.Wpf;

namespace v2rayN.Common;

/// <summary>
///     Keeps the Tab key on controls that a screen reader can announce.
///     Some controls hand the keyboard focus to a part of their template: the text box of an editable ComboBox,
///     the toggle button of a PopupBox. That part has no automation name of its own, so a screen reader announces
///     nothing when it gets the focus; the control's AutomationProperties.Name is mirrored onto it.
///     A PopupBox takes the focus itself as well, without having anything to announce: only its toggle button
///     stays in the tab order. (Plain ContentControls and UserControls are taken out of it by App.xaml.)
/// </summary>
public static class AutomationFocusTargets
{
    // control -> the part of its template that receives the keyboard focus
    private static readonly Dictionary<Type, string> _focusParts = new()
    {
        [typeof(ComboBox)] = "PART_EditableTextBox",
        [typeof(PopupBox)] = "PART_Toggle",
    };

    public static void Register()
    {
        foreach (var (type, part) in _focusParts)
        {
            EventManager.RegisterClassHandler(
                type,
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) => MirrorName((Control)sender, part)));
        }

        // The template parts only exist once the control is loaded.
        EventManager.RegisterClassHandler(typeof(PopupBox), FrameworkElement.LoadedEvent, new RoutedEventHandler(LeaveTabOrder));
    }

    private static void MirrorName(Control owner, string partName)
    {
        if (owner.Template?.FindName(partName, owner) is not FrameworkElement part)
            return;

        BindingOperations.SetBinding(
            part,
            AutomationProperties.NameProperty,
            new Binding { Path = new PropertyPath(AutomationProperties.NameProperty), Source = owner });
    }

    private static void LeaveTabOrder(object sender, RoutedEventArgs e) => ((PopupBox)sender).SetCurrentValue(UIElement.FocusableProperty, false);
}
