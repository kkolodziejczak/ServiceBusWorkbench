using System.Windows;
using System.Windows.Controls;

namespace ServiceBusWorkbench.App.Investigation.Resources;

/// <summary>
/// The raised surface of a popup (Filter editor 1b v2): a layered shadow so it sits clearly above the list and the dark
/// viewer, and a caret on its top edge when the popup hangs off a button. Its look is the implicit style in SharedStyles,
/// whose margin leaves the shadow room inside the popup; host it in a Popup with the ElevatedPopup style (DEC-087).
/// </summary>
public sealed class PopupSurface : ContentControl
{
    public static readonly DependencyProperty ShowsCaretProperty =
        DependencyProperty.Register(nameof(ShowsCaret), typeof(bool), typeof(PopupSurface), new FrameworkPropertyMetadata(false));

    /// <summary>Shows a caret over the popup's anchor; for popups opened by a button, not by a text field.</summary>
    public bool ShowsCaret
    {
        get => (bool)GetValue(ShowsCaretProperty);
        set => SetValue(ShowsCaretProperty, value);
    }
}
